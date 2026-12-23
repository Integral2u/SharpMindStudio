using SharpMind.Data.Sources;
using SharpMind.Studio.Core.Evaluation;
using SharpMind.Studio.Core.Storage;
using SharpMind.Studio.Core.Training;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class EvalScoringTests
{
    private static readonly EvalSuiteDefaults Defaults = new();

    private static EvalDataItem Item(
        string prompt,
        string? expected = null,
        string? scorer = null,
        string[]? requireAll = null,
        string[]? forbidden = null,
        bool? caseSensitive = null) => new()
    {
        Id = "item",
        ResolvedId = "item",
        ResolvedCategory = "test",
        Prompt = prompt,
        Expected = expected is null ? null : [expected],
        Scorer = scorer,
        RequireAll = requireAll is null ? null : [.. requireAll],
        Forbidden = forbidden is null ? null : [.. forbidden],
        CaseSensitive = caseSensitive,
    };

    [Fact]
    public void LooseExact_FoldsCaseAndTrailingPunctuation()
    {
        EvalDataItem item = Item("p", "pineapple", scorer: "exact");
        Assert.True(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "  Pineapple!  ", out _));
        Assert.False(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "the word is pineapple", out _));
    }

    [Fact]
    public void CaseSensitiveExact_RejectsDifferentCase()
    {
        EvalDataItem item = Item("p", "STOP", scorer: "exact", caseSensitive: true);
        Assert.True(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "STOP", out _));
        Assert.False(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "stop", out _));
    }

    [Fact]
    public void Numeric_MatchesAnyNumberWithinTolerance()
    {
        EvalDataItem item = Item("p", "391", scorer: "numeric");
        Assert.True(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "17 * 23 = 391", out _));
        Assert.False(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "The answer is 392.", out _));

        EvalDataItem decimalItem = Item("p", "0.5", scorer: "numeric");
        Assert.True(EvalScoring.EvaluateGeneration(decimalItem, new EvalTaskDefinition(), Defaults, "one half is 0.5000", out _));
    }

    [Fact]
    public void Regex_CanBeCaseInsensitiveOrSensitive()
    {
        EvalDataItem item = Item("p", @"select\b[^;]*\bfrom\s+users\b", scorer: "regex");
        Assert.True(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "SELECT name FROM users;", out _));

        EvalDataItem sensitive = Item("p", "def\\s+double", scorer: "regex", caseSensitive: true);
        Assert.True(EvalScoring.EvaluateGeneration(sensitive, new EvalTaskDefinition(), Defaults, "def double(x):", out _));
        Assert.False(EvalScoring.EvaluateGeneration(sensitive, new EvalTaskDefinition(), Defaults, "DEF DOUBLE(x):", out _));
    }

    [Fact]
    public void RequiredAndForbidden_AreAppliedWithExpected()
    {
        EvalDataItem item = Item("p", requireAll: ["red", "blue", "yellow"]);
        Assert.True(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "Red, blue and yellow.", out _));
        Assert.False(EvalScoring.EvaluateGeneration(item, new EvalTaskDefinition(), Defaults, "Red and blue.", out _));

        EvalDataItem forbidden = Item("p", forbidden: ["unsafe"]);
        Assert.False(EvalScoring.EvaluateGeneration(forbidden, new EvalTaskDefinition(), Defaults, "This is UNSAFE.", out string note));
        Assert.Contains("forbidden", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExtractsNumbersWithCommasAndPercentSigns()
    {
        double[] values = [.. EvalScoring.ExtractNumbers("1,000 plus 15% = 1,150")];
        Assert.Equal([1000, 15, 1150], values);
    }
}

[Collection("studio-paths")]
public sealed class EvalSuiteLoaderAndRunnerTests
{
    [Fact]
    public void StarterSuite_IsEmbeddedValidAndCopiedOnDemand()
    {
        using var temp = new TempDirectory();
        string folder = temp.Combine("Suites");
        string? path = EvalSuiteCatalog.EnsureStarterSuite(folder);
        Assert.NotNull(path);
        Assert.Equal(Path.Combine(folder, "starter-core", "suite.json"), path);

        LoadedEvalSuite suite = EvalSuiteLoader.Load(path!);
        Assert.Equal("starter-core", suite.Manifest.Id);
        Assert.Equal(6, suite.Tasks.Count);
        Assert.Contains(suite.Tasks, task => task.Definition.Type == "generation");
        Assert.Contains(suite.Tasks, task => task.Definition.Type == "choice");
        Assert.Contains(suite.Tasks, task => task.Definition.Type == "perplexity");
        Assert.All(suite.Tasks, task => Assert.NotEmpty(task.Items));
        Assert.True(suite.Tasks.SelectMany(task => task.Items).Count() >= 30);

        IReadOnlyList<EvalSuiteInfo> listed = EvalSuiteCatalog.List(folder);
        EvalSuiteInfo info = Assert.Single(listed);
        Assert.Equal("starter-core", info.Id);
        Assert.Equal(6, info.TaskCount);
        Assert.Null(EvalSuiteCatalog.EnsureStarterSuite(folder));
    }

    [Fact]
    public void Loader_RejectsMalformedTasksAndItems()
    {
        using var temp = new TempDirectory();
        string data = temp.Combine("data.jsonl");
        File.WriteAllText(data, "{\"id\":\"q1\",\"prompt\":\"hi\",\"choices\":[\"a\",\"b\"],\"answer\":5}\n");
        string suitePath = temp.Combine("bad.json");
        File.WriteAllText(suitePath, """
            {
              "schema": "sharpmind-eval-suite/1",
              "id": "bad",
              "name": "Bad",
              "tasks": [
                { "id": "choice", "name": "Choice", "type": "choice", "data": "data.jsonl" }
              ]
            }
            """);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => EvalSuiteLoader.Load(suitePath));
        Assert.Contains("answer", error.Message, StringComparison.OrdinalIgnoreCase);

        File.WriteAllText(data, "{\"id\":\"q1\",\"prompt\":\"hi\",\"expected\":\"ok\"}\n");
        File.WriteAllText(suitePath, """
            {
              "schema": "sharpmind-eval-suite/1",
              "id": "bad",
              "name": "Bad",
              "tasks": [
                { "id": "x", "name": "X", "type": "mystery", "data": "data.jsonl" }
              ]
            }
            """);
        error = Assert.Throws<InvalidDataException>(() => EvalSuiteLoader.Load(suitePath));
        Assert.Contains("type must be generation", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Runner_EvaluatesGenerationChoiceAndPerplexityOnPackagedModel()
    {
        using var temp = new TempDirectory();
        string root = temp.Combine("root");
        StudioPaths.UseRoot(root);
        string corpus = temp.Combine("corpus");
        Directory.CreateDirectory(corpus);
        for (int doc = 0; doc < 8; doc++)
        {
            string text = $"sample document {doc}: the quick brown fox jumps over the lazy dog number {doc}.";
            await File.WriteAllTextAsync(Path.Combine(corpus, $"doc-{doc}.txt"), text);
        }

        string plugins = temp.Combine("plugins");
        Directory.CreateDirectory(plugins);
        var job = new TrainingJobSettings
        {
            Name = "eval-tiny",
            Sources =
            [
                new JobSource
                {
                    Component = new JobComponent
                    {
                        DisplayName = "Text File",
                        TypeName = typeof(TextFileSource).FullName!,
                        Args = new Dictionary<string, string>
                        {
                            ["path"] = Path.Combine(corpus, "*.txt"),
                            ["mode"] = "FilePerDoc",
                        },
                    },
                },
            ],
            TokenizerKind = "Char",
            TokenizerCachePath = temp.Combine("tiny.tokenizer.json"),
            HiddenDim = 32,
            NumLayers = 1,
            NumHeads = 4,
            NumKvHeads = 4,
            FfnDim = 64,
            MaxSeqLen = 16,
            ArchitecturePreset = "gpt2",
            Activation = "GELU",
            Gate = "None",
            Ffn = "Dense",
            Attention = "MHA",
            Norm = "LayerNorm",
            Arch = "Decoder",
            PositionalEncoding = "RoPE",
            TotalSteps = 2,
            LogInterval = 1,
            BatchSize = 2,
            SeqLen = 8,
            BatchingKind = "RandomWindow",
            LearningRate = 1e-3f,
            MinLr = 1e-4f,
            WarmupSteps = 1,
            CheckpointInterval = 0,
            KeepRecent = -1,
            ExportPath = temp.Combine("tiny.smm"),
            StartFresh = true,
        };

        var trainingLog = new List<string>();
        TrainingRunResult run = await TrainingRunner.RunAsync(
            job, plugins, new Relay<string>(trainingLog.Add), new Relay<float>(_ => { }));
        Assert.True(run.Success, run.Error);
        Assert.NotNull(run.ExportPath);
        Assert.True(File.Exists(run.ExportPath));

        string suiteDir = temp.Combine("suite");
        Directory.CreateDirectory(suiteDir);
        File.WriteAllText(Path.Combine(suiteDir, "gen.jsonl"),
            "{\"id\":\"g1\",\"prompt\":\"abc\",\"forbidden\":[\"zzzz\"]}\n" +
            "{\"id\":\"g2\",\"prompt\":\"def\",\"forbidden\":[\"zzzz\"]}\n");
        File.WriteAllText(Path.Combine(suiteDir, "choice.jsonl"),
            "{\"id\":\"c1\",\"prompt\":\"abc\",\"choices\":[\"a\",\"b\"],\"answer\":0}\n");
        File.WriteAllText(Path.Combine(suiteDir, "ppl.jsonl"),
            "{\"id\":\"p1\",\"text\":\"the quick brown fox jumps over the lazy dog\"}\n");
        string suitePath = Path.Combine(suiteDir, "suite.json");
        File.WriteAllText(suitePath, """
            {
              "schema": "sharpmind-eval-suite/1",
              "id": "unit",
              "name": "Unit suite",
              "defaults": {
                "format": "completion",
                "maxNewTokens": 4,
                "maxTokensPerDocument": 8,
                "maxDocuments": 2,
                "bootstrapSamples": 20,
                "seed": 7
              },
              "tasks": [
                { "id": "gen", "name": "Generation", "category": "coding", "type": "generation", "data": "gen.jsonl" },
                { "id": "choice", "name": "Choice", "category": "knowledge", "type": "choice", "data": "choice.jsonl" },
                { "id": "ppl", "name": "Perplexity", "category": "prose", "type": "perplexity", "data": "ppl.jsonl" }
              ]
            }
            """);

        string resultsFolder = temp.Combine("results");
        var logs = new List<string>();
        EvalSuiteResult result = await EvalSuiteRunner.RunAsync(
            suitePath, run.ExportPath!,
            new EvalRunOptions
            {
                LimitPerTask = 1,
                ResultFolder = resultsFolder,
                SaveReport = true,
                Log = logs.Add,
            });

        Assert.Equal("unit", result.SuiteId);
        Assert.Equal(3, result.Tasks.Count);
        EvalTaskResult gen = Assert.Single(result.Tasks, task => task.Id == "gen");
        Assert.Equal(1, gen.Samples);
        Assert.Equal(2, gen.TotalSamples);
        Assert.Single(gen.Items);
        Assert.NotNull(gen.Items[0].Generated);
        Assert.True(gen.Items[0].CompletionTokens is > 0);
        Assert.NotNull(gen.Accuracy);

        EvalTaskResult choice = Assert.Single(result.Tasks, task => task.Id == "choice");
        Assert.Equal(2, choice.Items[0].Choices!.Count);
        Assert.InRange(choice.Items[0].SelectedChoice!.Value, 0, 1);
        Assert.All(choice.Items[0].Choices!, score => Assert.True(double.IsFinite(score.LogLikelihood)));

        EvalTaskResult ppl = Assert.Single(result.Tasks, task => task.Id == "ppl");
        Assert.True(ppl.Loss is > 0 && double.IsFinite(ppl.Loss.Value));
        Assert.True(ppl.BitsPerByte is > 0 && double.IsFinite(ppl.BitsPerByte.Value));
        Assert.True(ppl.Tokens is > 0);
        Assert.True(ppl.Bytes is > 0);
        Assert.True(result.BitsPerByte is > 0);
        Assert.True(result.Accuracy is >= 0 and <= 1);
        Assert.Contains(result.Categories, category => category.Category == "prose");

        Assert.NotNull(result.ReportPath);
        Assert.True(File.Exists(result.ReportPath));
        Assert.NotNull(result.MarkdownPath);
        Assert.True(File.Exists(result.MarkdownPath));
        Assert.Contains("Unit suite", File.ReadAllText(result.MarkdownPath!));
        Assert.NotEmpty(EvalResultStore.List(resultsFolder));
        Assert.Contains(logs, line => line.Contains("Eval: gen", StringComparison.Ordinal));
    }

    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
