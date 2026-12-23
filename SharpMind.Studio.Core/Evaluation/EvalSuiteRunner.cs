using System.Diagnostics;
using System.Text;
using SharpMind.Core.Quantization;
using SharpMind.Core.Tensors;
using SharpMind.Inference;
using SharpMind.Inference.Chat.PromptFormatters;
using SharpMind.Model;
using SharpMind.Model.Config;
using SharpMind.Model.Format;
using SharpMind.Studio.Core.Jobs;
using SharpMind.Studio.Core.Training;
using SharpMind.Tokenization;
using SharpMind.Training.Loss;

namespace SharpMind.Studio.Core.Evaluation;

/// <summary>Options for an eval-suite run. Null overrides leave suite defaults in place.</summary>
public sealed class EvalRunOptions
{
    /// <summary>Run only this task id (case-insensitive).</summary>
    public string? TaskFilter { get; init; }

    /// <summary>Run at most this many items per task (useful for quick probes).</summary>
    public int? LimitPerTask { get; init; }

    public int? MaxNewTokensOverride { get; init; }
    public float? TemperatureOverride { get; init; }

    /// <summary>Save JSON + Markdown reports; defaults to true.</summary>
    public bool SaveReport { get; init; } = true;
    public string? ResultFolder { get; init; }
    public string? JsonPath { get; init; }
    public string? MarkdownPath { get; init; }

    /// <summary>Progress/progress log lines; silent by default.</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// Generic, model-agnostic evaluation runner. Loads any packaged <c>.smm</c> or
/// <c>.gguf</c> model once and executes the configured suite tasks:
///
///  - <b>generation</b>: deterministic or sampled generation scored by
///    contains / exact / regex / numeric matching plus optional forbidden phrases;
///  - <b>choice</b>: multiple-choice accuracy from continuation log-likelihoods;
///  - <b>perplexity</b>: token-weighted loss, perplexity and bits-per-byte over
///    held-out documents.
///
/// Results include per-item detail, per-task and per-category roll-ups, bootstrap
/// confidence intervals for pooled classification accuracy, and optional JSON and
/// Markdown reports. Fatal data/model errors abort the run instead of silently
/// dropping an item.
/// </summary>
public static class EvalSuiteRunner
{
    public static async Task<EvalSuiteResult> RunAsync(
        string suitePath,
        string modelPath,
        EvalRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new EvalRunOptions();
        void Log(string message) => options.Log?.Invoke(message);

        if (options.LimitPerTask is <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "LimitPerTask must be positive.");
        if (options.MaxNewTokensOverride is <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxNewTokensOverride must be positive.");
        if (string.IsNullOrWhiteSpace(modelPath))
            throw new ArgumentException("A model path is required.", nameof(modelPath));
        modelPath = Path.GetFullPath(modelPath);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Eval model not found: {modelPath}", modelPath);

        LoadedEvalSuite suite = EvalSuiteLoader.Load(suitePath);
        List<LoadedEvalTask> tasks = SelectTasks(suite, options.TaskFilter);

        var started = DateTime.UtcNow;
        var clock = Stopwatch.StartNew();
        ModelFormat format = modelPath.EndsWith(".smm", StringComparison.OrdinalIgnoreCase)
            ? ModelFormat.Smm
            : ModelFormat.Gguf;
        Log($"Eval: {suite.Manifest.Name} on {Path.GetFileName(modelPath)} ({tasks.Count} task(s))...");

        var metaHelper = ModelFormatHelpers.GetModelMetaHelperFor(format);
        metaHelper.Load(modelPath, null, out ModelMetaData meta, out ModelConfig config, out Tokenizer? tokenizer);
        if (tokenizer is null)
            throw new NotSupportedException("The model has no embedded tokenizer; an eval suite needs one.");

        Log($"Eval: tokenizer {tokenizer.VocabSize}, context {config.MaxSeqLen}.");
        var sharpConfig = config.ForModel();
        var mapping = sharpConfig.ToJigSawMapping(null, null);
        using TransformerWeights weights = ModelFactory.CreateWeights(
            config, sharpConfig, QuantizationFactory.Create(mapping), modelPath,
            LoadMode.Full, quantizedResident: true, maxParallelLoadDegree: 1);
        weights.InitializeWeights(null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using Transformer model = ModelFactory.CreateTransformer(weights, sharpConfig, mapping);

        bool addBos = ModelMetaData.ResolveAddBos(meta, tokenizer.UseSentencePieceMerge);
        var taskResults = new List<EvalTaskResult>(tasks.Count);
        var defaults = suite.Manifest.Defaults;
        int seed = defaults.Seed;

        for (int taskIndex = 0; taskIndex < tasks.Count; taskIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadedEvalTask task = tasks[taskIndex];
            EvalTaskDefinition definition = task.Definition;
            IReadOnlyList<EvalDataItem> items = options.LimitPerTask is { } limit
                ? [.. task.Items.Take(limit)]
                : task.Items;
            Log($"Eval: task {taskIndex + 1}/{tasks.Count} {definition.Name} ({definition.Type}, {items.Count}/{task.Items.Count} item(s))...");
            var taskClock = Stopwatch.StartNew();
            EvalTaskResult result = await RunTaskAsync(
                model, tokenizer, meta, config, addBos, suite, task, items,
                options, Log, cancellationToken).ConfigureAwait(false);
            taskClock.Stop();
            taskResults.Add(result);

            string summary = result.Accuracy is { } accuracy
                ? $"{accuracy:P1} ({result.Correct}/{result.Samples})"
                : result.BitsPerByte is { } bpb
                    ? $"{bpb:0.0000} bits/byte, loss {result.Loss:0.0000}"
                    : "no scorable items";
            Log($"Eval: {definition.Id} -> {summary} in {taskClock.Elapsed.TotalSeconds:0.0}s.");
        }

        clock.Stop();
        var completed = DateTime.UtcNow;
        EvalSuiteResult suiteResult = BuildSuiteResult(
            suite, modelPath, format, model, taskResults, started, completed, clock.Elapsed, defaults, options);

        if (options.SaveReport)
        {
            string reportPath = EvalResultStore.Save(
                suiteResult, options.ResultFolder, options.JsonPath, options.MarkdownPath);
            Log($"Eval: report {reportPath}");
            if (suiteResult.MarkdownPath is { } markdown) Log($"Eval: markdown {markdown}");
        }

        return suiteResult;
    }

    private static List<LoadedEvalTask> SelectTasks(LoadedEvalSuite suite, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return [.. suite.Tasks];
        string wanted = filter.Trim();
        var selected = suite.Tasks.Where(task =>
            task.Definition.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
            task.Definition.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0)
            throw new InvalidDataException(
                $"Task '{wanted}' not found. Available: {string.Join(", ", suite.Tasks.Select(t => t.Definition.Id))}.");
        return selected;
    }

    private static async Task<EvalTaskResult> RunTaskAsync(
        Transformer model,
        Tokenizer tokenizer,
        ModelMetaData meta,
        ModelConfig config,
        bool addBos,
        LoadedEvalSuite suite,
        LoadedEvalTask task,
        IReadOnlyList<EvalDataItem> items,
        EvalRunOptions options,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        EvalTaskDefinition definition = task.Definition;
        EvalSuiteDefaults defaults = suite.Manifest.Defaults;
        string type = definition.Type.Trim().ToLowerInvariant();
        var itemResults = new List<EvalItemResult>(items.Count);
        using IGenerator<KVCacherBuilder>? generator = type == EvalSuiteLoader.Generation
            ? new StandardGeneratorBuilder<KVCacherBuilder>().CreateGenerator(
                model, tokenizer, addBos: false, addEos: false, caches: null, seed: null, maxCacheLen: null)
            : null;

        for (int index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EvalDataItem item = items[index];
            var itemClock = Stopwatch.StartNew();
            EvalItemResult result = type switch
            {
                EvalSuiteLoader.Generation => await RunGenerationItemAsync(
                    model, tokenizer, meta, config, addBos, generator!, defaults, suite, task, item,
                    options, cancellationToken).ConfigureAwait(false),
                EvalSuiteLoader.Choice => RunChoiceItem(
                    model, tokenizer, meta, config, addBos, defaults, task, item),
                EvalSuiteLoader.Perplexity => RunPerplexityItem(
                    model, tokenizer, config, defaults, task, item),
                _ => throw new InvalidDataException($"Unknown task type '{definition.Type}'."),
            };
            itemClock.Stop();
            result = new EvalItemResult
            {
                Id = result.Id,
                Category = result.Category,
                Passed = result.Passed,
                SelectedChoice = result.SelectedChoice,
                Answer = result.Answer,
                Choices = result.Choices,
                Generated = result.Generated,
                Expected = result.Expected,
                Note = result.Note,
                CompletionTokens = result.CompletionTokens,
                TruncatedPrompt = result.TruncatedPrompt,
                TruncatedDocument = result.TruncatedDocument,
                Loss = result.Loss,
                BitsPerByte = result.BitsPerByte,
                Tokens = result.Tokens,
                Bytes = result.Bytes,
                DurationSeconds = itemClock.Elapsed.TotalSeconds,
            };
            itemResults.Add(result);

            string outcome = result.Passed is { } passed
                ? passed ? "PASS" : "FAIL"
                : result.Tokens is { } tokens
                    ? $"loss {result.Loss:0.0000}, bpb {result.BitsPerByte:0.0000}, {tokens} tok"
                    : "no score";
            log($"Eval: {definition.Id} {index + 1}/{items.Count} {item.ResolvedId} -> {outcome} ({result.DurationSeconds:0.0}s)");
        }

        int samples = itemResults.Count;
        int totalSamples = task.TotalItems;
        int errors = 0;
        double duration = itemResults.Sum(item => item.DurationSeconds);

        if (type == EvalSuiteLoader.Perplexity)
        {
            long tokens = 0;
            long bytes = 0;
            double weightedLoss = 0;
            int truncatedDocuments = 0;
            foreach (EvalItemResult item in itemResults)
            {
                if (item.Tokens is > 0 && item.Loss is { } loss && double.IsFinite(loss))
                {
                    tokens += item.Tokens.Value;
                    bytes += item.Bytes ?? 0;
                    weightedLoss += loss * item.Tokens.Value;
                }
                if (item.TruncatedDocument) truncatedDocuments++;
            }
            double averageLoss = tokens > 0 ? weightedLoss / tokens : double.NaN;
            double perplexity = double.IsFinite(averageLoss) ? Math.Exp(averageLoss) : double.NaN;
            double bpb = EvalScoring.BitsPerByte(averageLoss, tokens, bytes);
            return new EvalTaskResult
            {
                Id = definition.Id,
                Name = definition.Name,
                Type = type,
                Category = definition.Category ?? definition.Id,
                DataFile = task.DataPath,
                Samples = samples,
                TotalSamples = totalSamples,
                Errors = errors,
                Loss = double.IsFinite(averageLoss) ? averageLoss : null,
                Perplexity = double.IsFinite(perplexity) ? perplexity : null,
                BitsPerByte = double.IsFinite(bpb) ? bpb : null,
                Tokens = tokens,
                Bytes = bytes,
                TruncatedDocuments = truncatedDocuments,
                DurationSeconds = duration,
                Items = itemResults,
            };
        }

        double[] scores = [.. itemResults.Select(item => item.Passed == true ? 1.0 : 0.0)];
        int correct = itemResults.Count(item => item.Passed == true);
        (double mean, double low, double high) = EvalStatistics.MeanConfidenceInterval(
            scores, defaults.BootstrapSamples, defaults.Seed);
        return new EvalTaskResult
        {
            Id = definition.Id,
            Name = definition.Name,
            Type = type,
            Category = definition.Category ?? definition.Id,
            DataFile = task.DataPath,
            Samples = samples,
            TotalSamples = totalSamples,
            Errors = errors,
            Correct = correct,
            Accuracy = scores.Length > 0 ? mean : null,
            AccuracyLow = scores.Length > 0 ? low : null,
            AccuracyHigh = scores.Length > 0 ? high : null,
            DurationSeconds = duration,
            Items = itemResults,
        };
    }

    private static async Task<EvalItemResult> RunGenerationItemAsync(
        Transformer model,
        Tokenizer tokenizer,
        ModelMetaData meta,
        ModelConfig config,
        bool addBos,
        IGenerator<KVCacherBuilder> generator,
        EvalSuiteDefaults defaults,
        LoadedEvalSuite suite,
        LoadedEvalTask task,
        EvalDataItem item,
        EvalRunOptions options,
        CancellationToken cancellationToken)
    {
        EvalTaskDefinition definition = task.Definition;
        string format = (definition.Format ?? defaults.Format).Trim().ToLowerInvariant();
        string promptText = EvalPromptBuilder.Build(
            item, defaults, definition, tokenizer, meta, addBos, out IChatPromptFormatter? formatter);
        int[] promptIds = EncodePrompt(tokenizer, promptText, format, addBos);

        int requestedTokens = options.MaxNewTokensOverride
            ?? item.MaxNewTokens
            ?? definition.MaxNewTokens
            ?? defaults.MaxNewTokens;
        int maxSeq = config.MaxSeqLen > 0 ? config.MaxSeqLen : Math.Max(1, promptIds.Length + requestedTokens);
        int maxNewTokens = Math.Clamp(requestedTokens, 1, Math.Max(1, maxSeq - 1));
        int promptBudget = Math.Max(1, maxSeq - maxNewTokens);
        bool truncatedPrompt = false;
        if (promptIds.Length > promptBudget)
        {
            promptIds = promptIds[^promptBudget..];
            truncatedPrompt = true;
        }
        if (promptIds.Length == 0)
            promptIds = [FallbackTokenId(tokenizer)];

        float temperature = options.TemperatureOverride ?? definition.Temperature ?? defaults.Temperature;
        var sampling = new SamplingConfig
        {
            Temperature = temperature,
            TopK = temperature <= 0 ? 1 : 0,
            TopP = 1.0f,
            Seed = temperature > 0 ? defaults.Seed : null,
        };

        var stopStrings = new List<string>();
        if (formatter is not null) stopStrings.AddRange(formatter.DefaultStopStrings);
        stopStrings.AddRange(defaults.Stop);
        stopStrings.AddRange(definition.Stop);
        var generation = new GenerationConfig
        {
            MaxNewTokens = maxNewTokens,
            StopTokenIds = tokenizer.GetEndOfGenerationIds(),
            StopStrings = [.. stopStrings.Distinct(StringComparer.Ordinal)],
            RepetitionPenalty = definition.RepetitionPenalty ?? defaults.RepetitionPenalty,
            Stream = true,
        };

        generator.ResetCache();
        var text = new StringBuilder();
        await foreach (string fragment in generator.GenerateFromTokensAsync(
            promptIds, sampling, generation, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            text.Append(fragment);
        }

        string generated = text.ToString().Trim();
        int completionTokens = generator.CurrentGeneratedIds?.Count ?? 0;
        bool passed = EvalScoring.EvaluateGeneration(item, definition, defaults, generated, out string note);
        List<string> expected = [];
        if (item.Expected is { Count: > 0 }) expected.AddRange(item.Expected);
        if (item.RequireAll is { Count: > 0 }) expected.AddRange(item.RequireAll);
        if (item.Forbidden is { Count: > 0 }) expected.AddRange(item.Forbidden.Select(value => "! " + value));

        return new EvalItemResult
        {
            Id = item.ResolvedId,
            Category = item.ResolvedCategory,
            Passed = passed,
            Generated = generated,
            Expected = expected,
            Note = note,
            CompletionTokens = completionTokens,
            TruncatedPrompt = truncatedPrompt,
        };
    }

    private static EvalItemResult RunChoiceItem(
        Transformer model,
        Tokenizer tokenizer,
        ModelMetaData meta,
        ModelConfig config,
        bool addBos,
        EvalSuiteDefaults defaults,
        LoadedEvalTask task,
        EvalDataItem item)
    {
        EvalTaskDefinition definition = task.Definition;
        string format = (definition.Format ?? defaults.Format).Trim().ToLowerInvariant();
        string promptText = EvalPromptBuilder.Build(
            item, defaults, definition, tokenizer, meta, addBos, out _);
        int[] promptIds = EncodePrompt(tokenizer, promptText, format, addBos);
        if (promptIds.Length == 0) promptIds = [FallbackTokenId(tokenizer)];

        string choiceNormalization = (definition.ChoiceNormalization ?? defaults.ChoiceNormalization)
            .Trim().ToLowerInvariant();
        bool addSpace = format == "completion" &&
                        promptText.Length > 0 &&
                        !char.IsWhiteSpace(promptText[^1]);
        List<string> choices = item.Choices ?? [];
        int[][] choiceIds = [.. choices.Select(choice =>
            tokenizer.Encode((addSpace ? " " : "") + choice, addBos: false, addEos: false))];
        if (choiceIds.All(ids => ids.Length == 0))
            throw new InvalidDataException($"Choice item '{item.ResolvedId}' tokenized to no tokens.");

        int maxSeq = config.MaxSeqLen > 0 ? config.MaxSeqLen : 8192;
        int maxChoiceTokens = Math.Max(1, choiceIds.Max(ids => ids.Length));
        int promptBudget = Math.Max(1, maxSeq - maxChoiceTokens);
        bool truncatedPrompt = false;
        if (promptIds.Length > promptBudget)
        {
            promptIds = promptIds[^promptBudget..];
            truncatedPrompt = true;
        }

        var scored = new List<EvalChoiceScore>(choices.Count);
        for (int choiceIndex = 0; choiceIndex < choices.Count; choiceIndex++)
        {
            int[] ids = choiceIds[choiceIndex];
            bool truncatedChoice = false;
            int budget = Math.Max(1, maxSeq - promptIds.Length);
            if (ids.Length > budget)
            {
                ids = ids[..budget];
                truncatedChoice = true;
            }
            if (ids.Length == 0)
            {
                scored.Add(new EvalChoiceScore
                {
                    Text = choices[choiceIndex],
                    LogLikelihood = double.NegativeInfinity,
                    Score = double.NegativeInfinity,
                    Tokens = 0,
                });
                continue;
            }

            var combined = new int[promptIds.Length + ids.Length];
            promptIds.CopyTo(combined, 0);
            ids.CopyTo(combined, promptIds.Length);
            double logLikelihood = ScoreChoiceLogLikelihood(model, tokenizer, combined, promptIds.Length);
            double normalized = choiceNormalization == "sum"
                ? logLikelihood
                : logLikelihood / ids.Length;
            _ = truncatedChoice;
            scored.Add(new EvalChoiceScore
            {
                Text = choices[choiceIndex],
                LogLikelihood = logLikelihood,
                Score = normalized,
                Tokens = ids.Length,
            });
        }

        int selected = 0;
        for (int index = 1; index < scored.Count; index++)
        {
            if (scored[index].Score > scored[selected].Score) selected = index;
        }

        var finalScores = scored
            .Select((score, index) => new EvalChoiceScore
            {
                Text = score.Text,
                LogLikelihood = score.LogLikelihood,
                Score = score.Score,
                Tokens = score.Tokens,
                Selected = index == selected,
            })
            .ToList();

        int answer = item.Answer ?? -1;
        return new EvalItemResult
        {
            Id = item.ResolvedId,
            Category = item.ResolvedCategory,
            Passed = selected == answer,
            SelectedChoice = selected,
            Answer = answer,
            Choices = finalScores,
            Generated = selected >= 0 && selected < choices.Count ? choices[selected] : null,
            Expected = answer >= 0 && answer < choices.Count ? [choices[answer]] : [],
            Note = selected == answer
                ? "ok"
                : $"selected {selected} ('{(selected < choices.Count ? choices[selected] : "?")}'), expected {answer}",
            TruncatedPrompt = truncatedPrompt,
        };
    }

    private static double ScoreChoiceLogLikelihood(
        Transformer model, Tokenizer tokenizer, int[] combined, int promptLength)
    {
        int continuationTokens = combined.Length - promptLength;
        int inputLength = combined.Length - 1;
        if (continuationTokens <= 0 || inputLength <= 0)
            return double.NegativeInfinity;

        int vocab = model.Config.VocabSize;
        var labels = new int[inputLength];
        int activeStart = promptLength - 1;
        for (int i = 0; i < inputLength; i++)
            labels[i] = i >= activeStart ? combined[i + 1] : -100;

        using var tokens = Tensor<int>.From(combined.AsSpan(0, inputLength), 1, inputLength);
        using var logits = model.Forward(tokens);
        using var flatLogits = logits.Reshape(inputLength, vocab);
        using var labelTensor = Tensor<int>.From(labels, 1, inputLength);
        float meanLoss = new CrossEntropyLoss().Compute(flatLogits, labelTensor);
        if (!float.IsFinite(meanLoss))
            return double.NegativeInfinity;
        return -(double)meanLoss * continuationTokens;
    }

    private static EvalItemResult RunPerplexityItem(
        Transformer model,
        Tokenizer tokenizer,
        ModelConfig config,
        EvalSuiteDefaults defaults,
        LoadedEvalTask task,
        EvalDataItem item)
    {
        EvalTaskDefinition definition = task.Definition;
        int[] ids = tokenizer.Encode(item.Text ?? "", addBos: false, addEos: false);
        if (ids.Length < 2)
            throw new InvalidDataException(
                $"Perplexity item '{item.ResolvedId}' tokenized to {ids.Length} token(s); at least 2 are needed.");

        int requested = definition.MaxTokensPerDocument ?? defaults.MaxTokensPerDocument;
        int contextLimit = config.MaxSeqLen > 0 ? Math.Max(2, config.MaxSeqLen) : requested + 1;
        int rowLen = Math.Min(ids.Length - 1, Math.Min(requested, contextLimit - 1));
        bool truncated = rowLen < ids.Length - 1;

        int vocab = model.Config.VocabSize;
        var labels = new int[rowLen];
        for (int i = 0; i < rowLen; i++) labels[i] = ids[i + 1];

        using var tokens = Tensor<int>.From(ids.AsSpan(0, rowLen), 1, rowLen);
        using var logits = model.Forward(tokens);
        using var flatLogits = logits.Reshape(rowLen, vocab);
        using var labelTensor = Tensor<int>.From(labels, 1, rowLen);
        float meanLoss = new CrossEntropyLoss().Compute(flatLogits, labelTensor);
        if (!float.IsFinite(meanLoss))
            throw new InvalidOperationException(
                $"Eval: non-finite loss for perplexity item '{item.ResolvedId}'.");

        long bytes = Encoding.UTF8.GetByteCount(tokenizer.Decode(ids.AsSpan(1, rowLen), skipSpecials: true));
        double bpb = EvalScoring.BitsPerByte(meanLoss, rowLen, bytes);
        return new EvalItemResult
        {
            Id = item.ResolvedId,
            Category = item.ResolvedCategory,
            Loss = meanLoss,
            BitsPerByte = double.IsFinite(bpb) ? bpb : null,
            Tokens = rowLen,
            Bytes = bytes,
            Note = truncated ? $"truncated to {rowLen} token(s)" : "ok",
            TruncatedDocument = truncated,
        };
    }

    private static int[] EncodePrompt(
        Tokenizer tokenizer, string promptText, string format, bool addBos)
    {
        // Chat formatters consume addBos themselves; completion prompts let the
        // tokenizer add BOS from model metadata.
        int[] ids = tokenizer.Encode(promptText, addBos: format == "completion" && addBos, addEos: false);
        return ids;
    }

    private static int FallbackTokenId(Tokenizer tokenizer)
    {
        if (tokenizer.BosId >= 0) return tokenizer.BosId;
        if (tokenizer.UnkId >= 0) return tokenizer.UnkId;
        return 0;
    }

    private static EvalSuiteResult BuildSuiteResult(
        LoadedEvalSuite suite,
        string modelPath,
        ModelFormat format,
        Transformer model,
        List<EvalTaskResult> tasks,
        DateTime started,
        DateTime completed,
        TimeSpan elapsed,
        EvalSuiteDefaults defaults,
        EvalRunOptions options)
    {
        var allItems = tasks.SelectMany(task => task.Items).ToList();

        // Pooled classification result across generation and choice tasks.
        double[] classification = [.. allItems
            .Where(item => item.Passed.HasValue)
            .Select(item => item.Passed == true ? 1.0 : 0.0)];
        int correct = allItems.Count(item => item.Passed == true);
        (double acc, double accLow, double accHigh) = EvalStatistics.MeanConfidenceInterval(
            classification, defaults.BootstrapSamples, defaults.Seed);

        long tokens = 0;
        long bytes = 0;
        double weightedLoss = 0;
        foreach (EvalItemResult item in allItems)
        {
            if (item.Tokens is > 0 && item.Loss is { } loss && double.IsFinite(loss))
            {
                tokens += item.Tokens.Value;
                bytes += item.Bytes ?? 0;
                weightedLoss += loss * item.Tokens.Value;
            }
        }
        double overallLoss = tokens > 0 ? weightedLoss / tokens : double.NaN;
        double overallBpb = EvalScoring.BitsPerByte(overallLoss, tokens, bytes);

        var categories = new List<EvalCategoryResult>();
        foreach (string category in allItems.Select(item => item.Category)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
        {
            var categoryItems = allItems.Where(item =>
                item.Category.Equals(category, StringComparison.OrdinalIgnoreCase)).ToList();
            double[] categoryScores = [.. categoryItems
                .Where(item => item.Passed.HasValue)
                .Select(item => item.Passed == true ? 1.0 : 0.0)];
            (double catAcc, double catLow, double catHigh) = EvalStatistics.MeanConfidenceInterval(
                categoryScores, defaults.BootstrapSamples, defaults.Seed);

            long catTokens = 0;
            long catBytes = 0;
            double catWeightedLoss = 0;
            foreach (EvalItemResult item in categoryItems)
            {
                if (item.Tokens is > 0 && item.Loss is { } loss && double.IsFinite(loss))
                {
                    catTokens += item.Tokens.Value;
                    catBytes += item.Bytes ?? 0;
                    catWeightedLoss += loss * item.Tokens.Value;
                }
            }
            double catLoss = catTokens > 0 ? catWeightedLoss / catTokens : double.NaN;
            double catBpb = EvalScoring.BitsPerByte(catLoss, catTokens, catBytes);
            categories.Add(new EvalCategoryResult
            {
                Category = category,
                ClassifiedSamples = categoryScores.Length,
                ClassifiedCorrect = categoryItems.Count(item => item.Passed == true),
                Accuracy = categoryScores.Length > 0 ? catAcc : null,
                AccuracyLow = categoryScores.Length > 0 ? catLow : null,
                AccuracyHigh = categoryScores.Length > 0 ? catHigh : null,
                PerplexityDocuments = categoryItems.Count(item => item.Tokens is > 0 && item.Loss.HasValue),
                PerplexityTokens = catTokens,
                PerplexityBytes = catBytes,
                Loss = double.IsFinite(catLoss) ? catLoss : null,
                BitsPerByte = double.IsFinite(catBpb) ? catBpb : null,
            });
        }

        return new EvalSuiteResult
        {
            SuiteId = suite.Manifest.Id,
            SuiteName = suite.Manifest.Name,
            SuitePath = suite.SourcePath,
            SuiteSha256 = suite.Sha256,
            ModelPath = modelPath,
            ModelName = Path.GetFileName(modelPath),
            ModelFormat = format.ToString(),
            ModelFingerprint = ModelBenchJob.FingerprintFor(modelPath),
            Device = ModelBenchJob.DeviceDescription(),
            StartedUtc = started,
            CompletedUtc = completed,
            DurationSeconds = elapsed.TotalSeconds,
            Seed = defaults.Seed,
            ClassifiedSamples = classification.Length,
            ClassifiedCorrect = correct,
            Accuracy = classification.Length > 0 ? acc : null,
            AccuracyLow = classification.Length > 0 ? accLow : null,
            AccuracyHigh = classification.Length > 0 ? accHigh : null,
            Loss = double.IsFinite(overallLoss) ? overallLoss : null,
            BitsPerByte = double.IsFinite(overallBpb) ? overallBpb : null,
            Tokens = tokens > 0 ? tokens : null,
            Bytes = bytes > 0 ? bytes : null,
            Tasks = tasks,
            Categories = categories,
        };
    }
}
