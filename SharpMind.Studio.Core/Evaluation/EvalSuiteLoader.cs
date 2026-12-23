using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SharpMind.Studio.Core.Storage;

namespace SharpMind.Studio.Core.Evaluation;

/// <summary>
/// Loads and validates <c>sharpmind-eval-suite/1</c> documents and their JSONL
/// data. Every problem is reported with the suite/task/item and the field that
/// needs fixing so a bad data row never becomes a mid-run exception.
/// </summary>
public static class EvalSuiteLoader
{
    public const string Generation = "generation";
    public const string Choice = "choice";
    public const string Perplexity = "perplexity";

    private static readonly HashSet<string> TaskTypes =
        new([Generation, Choice, Perplexity], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Formats =
        new(["chat", "completion"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Scorers =
        new(["contains", "exact", "regex", "numeric"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Normalizations =
        new(["loose", "strict"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ChoiceNormalizations =
        new(["length", "sum"], StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads only the suite header for pickers/listings.</summary>
    public static EvalSuiteInfo LoadInfo(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        EvalSuiteManifest manifest = ReadManifest(full);
        string id = string.IsNullOrWhiteSpace(manifest.Id)
            ? System.IO.Path.GetFileNameWithoutExtension(full)
            : manifest.Id.Trim();
        string name = string.IsNullOrWhiteSpace(manifest.Name) ? id : manifest.Name.Trim();
        return new EvalSuiteInfo(full, id, name, manifest.Description, manifest.Tasks.Count);
    }

    /// <summary>Loads, validates and parses a suite and all of its data files.</summary>
    public static LoadedEvalSuite Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("An eval suite path is required.");

        string full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException($"Eval suite not found: {full}", full);

        EvalSuiteManifest manifest = ReadManifest(full);
        string suiteDirectory = System.IO.Path.GetDirectoryName(full)
            ?? throw new InvalidDataException($"Could not resolve the suite folder for '{full}'.");

        ValidateHeader(manifest, full);

        var tasks = new List<LoadedEvalTask>(manifest.Tasks.Count);
        var taskIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (EvalTaskDefinition task in manifest.Tasks)
        {
            string taskId = task.Id?.Trim() ?? "";
            if (taskId.Length == 0)
                throw new InvalidDataException($"{full}: every task needs an id.");
            if (!taskIds.Add(taskId))
                throw new InvalidDataException($"{full}: duplicate task id '{taskId}'.");

            ValidateTask(manifest, task, full);

            string dataPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(
                suiteDirectory, task.Data.Trim()));
            if (!File.Exists(dataPath))
                throw new FileNotFoundException(
                    $"{full}: task '{taskId}' data file not found: {dataPath}", dataPath);

            List<EvalDataItem> items = ReadItems(task, dataPath);
            tasks.Add(new LoadedEvalTask
            {
                Definition = task,
                DataPath = dataPath,
                Items = items,
                TotalItems = items.Count,
            });
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant();
        return new LoadedEvalSuite
        {
            Manifest = manifest,
            SourcePath = full,
            Sha256 = sha256,
            Tasks = tasks,
        };
    }

    private static EvalSuiteManifest ReadManifest(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            EvalSuiteManifest? manifest = JsonSerializer.Deserialize<EvalSuiteManifest>(json, ReadOptions);
            return manifest ?? throw new InvalidDataException($"{path}: the suite file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path}: invalid eval suite JSON: {ex.Message}", ex);
        }
    }

    private static void ValidateHeader(EvalSuiteManifest manifest, string path)
    {
        if (!string.Equals(manifest.Schema, EvalSuiteSchema.Suite, StringComparison.Ordinal))
            throw new InvalidDataException(
                $"{path}: schema must be '{EvalSuiteSchema.Suite}', not '{manifest.Schema}'.");
        if (string.IsNullOrWhiteSpace(manifest.Id))
            throw new InvalidDataException($"{path}: suite id is required.");
        if (string.IsNullOrWhiteSpace(manifest.Name))
            throw new InvalidDataException($"{path}: suite name is required.");
        if (manifest.Tasks.Count == 0)
            throw new InvalidDataException($"{path}: the suite has no tasks.");

        manifest.Defaults ??= new EvalSuiteDefaults();
        ValidateCommonOptions(
            path, "defaults",
            manifest.Defaults.Format, manifest.Defaults.Normalization,
            manifest.Defaults.ChoiceNormalization,
            manifest.Defaults.MaxNewTokens, manifest.Defaults.MaxTokensPerDocument,
            manifest.Defaults.MaxDocuments, manifest.Defaults.BootstrapSamples,
            manifest.Defaults.NumericTolerance);

        foreach (string stop in manifest.Defaults.Stop ?? [])
        {
            if (string.IsNullOrEmpty(stop))
                throw new InvalidDataException($"{path}: defaults.stop contains an empty string.");
        }
    }

    private static void ValidateTask(EvalSuiteManifest manifest, EvalTaskDefinition task, string path)
    {
        string where = $"{path}: task '{task.Id}'";
        if (!TaskTypes.Contains(task.Type ?? ""))
            throw new InvalidDataException(
                $"{where}: type must be generation, choice, or perplexity (got '{task.Type}').");
        if (string.IsNullOrWhiteSpace(task.Data))
            throw new InvalidDataException($"{where}: data file is required.");

        string format = task.Format ?? manifest.Defaults.Format;
        if (!Formats.Contains(format))
            throw new InvalidDataException($"{where}: format must be chat or completion (got '{format}').");

        string normalization = task.Normalization ?? manifest.Defaults.Normalization;
        if (!Normalizations.Contains(normalization))
            throw new InvalidDataException($"{where}: normalization must be loose or strict (got '{normalization}').");

        string choiceNormalization = task.ChoiceNormalization ?? manifest.Defaults.ChoiceNormalization;
        if (!ChoiceNormalizations.Contains(choiceNormalization))
            throw new InvalidDataException(
                $"{where}: choiceNormalization must be length or sum (got '{choiceNormalization}').");

        ValidateCommonOptions(
            path, $"task '{task.Id}'",
            format, normalization, choiceNormalization,
            task.MaxNewTokens ?? manifest.Defaults.MaxNewTokens,
            task.MaxTokensPerDocument ?? manifest.Defaults.MaxTokensPerDocument,
            task.MaxDocuments ?? manifest.Defaults.MaxDocuments,
            manifest.Defaults.BootstrapSamples,
            task.NumericTolerance ?? manifest.Defaults.NumericTolerance);

        if (string.Equals(task.Type, Generation, StringComparison.OrdinalIgnoreCase) &&
            task.Scorer is { Length: > 0 } scorer && !Scorers.Contains(scorer))
        {
            throw new InvalidDataException(
                $"{where}: scorer must be contains, exact, regex, or numeric (got '{scorer}').");
        }
    }

    private static void ValidateCommonOptions(
        string path, string where, string? format, string? normalization,
        string? choiceNormalization, int maxNewTokens, int maxTokensPerDocument,
        int maxDocuments, int bootstrapSamples, double numericTolerance)
    {
        if (!Formats.Contains(format ?? ""))
            throw new InvalidDataException($"{path}: {where} format must be chat or completion.");
        if (!Normalizations.Contains(normalization ?? ""))
            throw new InvalidDataException($"{path}: {where} normalization must be loose or strict.");
        if (!ChoiceNormalizations.Contains(choiceNormalization ?? ""))
            throw new InvalidDataException($"{path}: {where} choiceNormalization must be length or sum.");
        if (maxNewTokens < 1)
            throw new InvalidDataException($"{path}: {where} maxNewTokens must be positive.");
        if (maxTokensPerDocument < 2)
            throw new InvalidDataException($"{path}: {where} maxTokensPerDocument must be at least 2.");
        if (maxDocuments < 1)
            throw new InvalidDataException($"{path}: {where} maxDocuments must be positive.");
        if (bootstrapSamples < 1)
            throw new InvalidDataException($"{path}: {where} bootstrapSamples must be positive.");
        if (!double.IsFinite(numericTolerance) || numericTolerance < 0)
            throw new InvalidDataException($"{path}: {where} numericTolerance must be a finite non-negative number.");
    }

    private static List<EvalDataItem> ReadItems(EvalTaskDefinition task, string dataPath)
    {
        var items = new List<EvalDataItem>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] lines = File.ReadAllLines(dataPath, Encoding.UTF8);
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            string line = lines[lineIndex];
            if (string.IsNullOrWhiteSpace(line)) continue;

            EvalDataItem? item;
            try
            {
                item = JsonSerializer.Deserialize<EvalDataItem>(line, ReadOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException(
                    $"{dataPath}:{lineIndex + 1}: invalid JSONL row: {ex.Message}", ex);
            }
            if (item is null)
                throw new InvalidDataException($"{dataPath}:{lineIndex + 1}: row is null.");

            string where = $"{dataPath}:{lineIndex + 1}";
            item.Id = string.IsNullOrWhiteSpace(item.Id)
                ? $"{task.Id.Trim()}-{items.Count + 1:D3}"
                : item.Id.Trim();
            if (!ids.Add(item.Id))
                throw new InvalidDataException($"{where}: duplicate item id '{item.Id}' in task '{task.Id}'.");

            item.ResolvedId = item.Id;
            item.ResolvedCategory = !string.IsNullOrWhiteSpace(item.Category)
                ? item.Category.Trim()
                : !string.IsNullOrWhiteSpace(task.Category)
                    ? task.Category.Trim()
                    : task.Name?.Trim() is { Length: > 0 } name ? name : task.Id.Trim();

            ValidateItem(task, item, where);
            items.Add(item);
        }

        if (items.Count == 0)
            throw new InvalidDataException($"{dataPath}: task '{task.Id}' has no data rows.");
        return items;
    }

    private static void ValidateItem(EvalTaskDefinition task, EvalDataItem item, string where)
    {
        string type = task.Type.Trim().ToLowerInvariant();
        if (string.Equals(type, Perplexity, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(item.Text))
                throw new InvalidDataException($"{where}: perplexity item needs non-empty 'text'.");
            if (item.Prompt is not null || item.Messages is { Count: > 0 } || item.Choices is { Count: > 0 })
                throw new InvalidDataException($"{where}: perplexity item uses 'text', not prompt/messages/choices.");
            return;
        }

        bool hasPrompt = !string.IsNullOrWhiteSpace(item.Prompt);
        bool hasMessages = item.Messages is { Count: > 0 };
        if (hasPrompt == hasMessages)
            throw new InvalidDataException(
                $"{where}: item needs exactly one of 'prompt' or 'messages'.");
        if (hasMessages)
        {
            foreach (EvalChatMessage message in item.Messages!)
            {
                if (string.IsNullOrWhiteSpace(message.Content))
                    throw new InvalidDataException($"{where}: every message needs content.");
                if (!EvalPromptBuilder.IsKnownRole(message.Role))
                    throw new InvalidDataException(
                        $"{where}: unknown message role '{message.Role}' (use system, user, assistant/agent, or tool).");
            }
            if (!string.Equals(item.Messages![^1].Role, "user", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{where}: the last message must be a user turn.");
        }

        string format = task.Format ?? "chat";
        if (string.Equals(format, "completion", StringComparison.OrdinalIgnoreCase) && !hasPrompt)
            throw new InvalidDataException($"{where}: completion format needs a plain 'prompt'.");

        if (string.Equals(type, Choice, StringComparison.Ordinal))
        {
            if (item.Choices is not { Count: >= 2 })
                throw new InvalidDataException($"{where}: choice item needs at least two 'choices'.");
            foreach (string choice in item.Choices)
            {
                if (string.IsNullOrWhiteSpace(choice))
                    throw new InvalidDataException($"{where}: choice text cannot be empty.");
            }
            if (item.Answer is not { } answer || answer < 0 || answer >= item.Choices.Count)
                throw new InvalidDataException(
                    $"{where}: answer must be a zero-based index from 0 to {item.Choices.Count - 1}.");
            return;
        }

        // generation
        if (item.Expected is null && item.RequireAll is null && item.Forbidden is null)
            throw new InvalidDataException(
                $"{where}: generation item needs expected, requireAll, or forbidden.");

        string scorer = item.Scorer ?? task.Scorer ?? "contains";
        if (!Scorers.Contains(scorer))
            throw new InvalidDataException(
                $"{where}: scorer must be contains, exact, regex, or numeric (got '{scorer}').");

        if (item.Scorer is { Length: > 0 } && !Scorers.Contains(item.Scorer))
            throw new InvalidDataException(
                $"{where}: scorer must be contains, exact, regex, or numeric (got '{item.Scorer}').");

        if (item.Normalization is { Length: > 0 } normalization && !Normalizations.Contains(normalization))
            throw new InvalidDataException(
                $"{where}: normalization must be loose or strict (got '{normalization}').");

        if (string.Equals(scorer, "numeric", StringComparison.OrdinalIgnoreCase))
        {
            if (item.Expected is not { Count: > 0 })
                throw new InvalidDataException($"{where}: numeric scorer needs 'expected' numbers.");
            foreach (string expected in item.Expected)
            {
                if (!EvalScoring.TryParseNumber(expected, out _))
                    throw new InvalidDataException(
                        $"{where}: numeric scorer expected value '{expected}' is not a number.");
            }
        }

        if (string.Equals(scorer, "regex", StringComparison.OrdinalIgnoreCase))
        {
            if (item.Expected is not { Count: > 0 })
                throw new InvalidDataException($"{where}: regex scorer needs one or more expected patterns.");
            RegexOptions options = RegexOptions.CultureInvariant;
            if (!(item.CaseSensitive ?? task.CaseSensitive ?? false))
                options |= RegexOptions.IgnoreCase;
            foreach (string pattern in item.Expected)
            {
                try { _ = new Regex(pattern, options); }
                catch (ArgumentException ex)
                {
                    throw new InvalidDataException(
                        $"{where}: invalid regex '{pattern}': {ex.Message}", ex);
                }
            }
        }

        if (item.MaxNewTokens is { } max && max < 1)
            throw new InvalidDataException($"{where}: maxNewTokens must be positive.");
    }
}

/// <summary>Finds, lists, and seeds generic eval suites in the workspace.</summary>
public static class EvalSuiteCatalog
{
    public static IReadOnlyList<string> ListSuiteFiles(string? folder = null)
    {
        folder ??= StudioPaths.EvalSuites;
        if (!Directory.Exists(folder)) return [];
        try
        {
            return [.. Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    public static IReadOnlyList<EvalSuiteInfo> List(string? folder = null)
    {
        var infos = new List<EvalSuiteInfo>();
        foreach (string path in ListSuiteFiles(folder))
        {
            try { infos.Add(EvalSuiteLoader.LoadInfo(path)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            {
                // Keep the picker usable even when one hand-edited suite is invalid.
            }
        }
        return infos;
    }

    /// <summary>
    /// Writes the built-in starter suite under <paramref name="folder"/> when its
    /// <c>starter-core</c> folder does not already have a suite file. Existing
    /// files are overwritten only when <paramref name="force"/> is true.
    /// </summary>
    public static string? EnsureStarterSuite(string? folder = null, bool force = false)
    {
        folder ??= StudioPaths.EvalSuites;
        string target = Path.Combine(folder, "starter-core");
        string suitePath = Path.Combine(target, "suite.json");
        if (!force && File.Exists(suitePath)) return null;

        Directory.CreateDirectory(target);
        const string prefix = "SharpMind.Studio.Core.Evaluation.StarterSuite.";
        var assembly = typeof(EvalSuiteCatalog).Assembly;
        string[] resources = [.. assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))];
        if (resources.Length == 0)
            throw new InvalidOperationException("The starter eval suite resources are missing from this build.");

        foreach (string resource in resources)
        {
            string fileName = resource[prefix.Length..];
            if (fileName.Length == 0 || fileName.Contains('/') || fileName.Contains('\\')) continue;
            using Stream stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Could not read resource '{resource}'.");
            using var destination = File.Create(Path.Combine(target, fileName));
            stream.CopyTo(destination);
        }
        return suitePath;
    }
}
