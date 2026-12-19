using System.Collections.Concurrent;
using SharpMind.Model.Config;
using SharpMind.Model.Format;
using SharpMind.Tokenization;

namespace SharpMind.Studio.Core.Inference;

public sealed record ModelFamily(string Id, string DisplayName);

public sealed record ModelScanError(string Path, string FileName, string Message);

public sealed record ModelDescriptor
{
    public required string Path { get; init; }
    public required string FileName { get; init; }
    public required long SizeBytes { get; init; }
    public required DateTimeOffset LastWriteUtc { get; init; }
    public required string DisplayName { get; init; }
    public required ModelFamily Family { get; init; }
    public string? Architecture { get; init; }
    public int ContextLength { get; init; }
    public int NumLayers { get; init; }
    public int NumLoops { get; init; } = 1;
    public int NumLogicalLayers { get; init; }
    public int LoopStart { get; init; }
    public int ResolvedLoopEnd { get; init; }
    public bool HasPartialLoop { get; init; }
    public bool SkipLoopFinalNorm { get; init; }
    public bool HasMhc { get; init; }
    public int MhcStart { get; init; } = -1;
    public int MhcEnd { get; init; } = -1;
    public int MhcStreams { get; init; }
    public bool IsLooped => NumLoops > 1;
    /// <summary>Logical execution slots whose cache is a full-attention KV cache. 0 = all execution slots (non-hybrid).</summary>
    public int KvSlotCount { get; init; }
    /// <summary>Logical execution slots whose cache is a fixed Gated DeltaNet state (Qwen3.5 hybrid / SenseNova-Loop).</summary>
    public int RecurrentSlotCount { get; init; }
    /// <summary>Bytes of Gated DeltaNet state (conv window + delta memory) for one recurrent slot.</summary>
    public long RecurrentStateBytesPerSlot { get; init; }
    public IReadOnlyList<string> Quantizations { get; init; } = [];
    public string QuantizationTooltip { get; init; } = "";
    public int NumKvHeads { get; init; }
    public int HiddenDim { get; init; }
    public int NumHeads { get; init; }
    public int FfnDim { get; init; }
    public int KeyLength { get; init; }
    public int ValueLength { get; init; }
    public int SlidingWindowSize { get; init; }
    public int? SlidingWindowPattern { get; init; }
    public bool IsHybridSlidingWindow { get; init; }
    public bool[]? SwaLayers { get; init; }
    public int[]? LayerKvHeads { get; init; }
    public bool HasDeltaNet { get; init; }
    public int? FullAttentionInterval { get; init; }

    public string QuantizationSummary => Quantizations.Count switch
    {
        0 => "Unknown quantization",
        1 => Quantizations[0],
        _ => "Mixed: " + string.Join(", ", Quantizations),
    };

    public string LoopedSummary => LoopedModelPolicy.Badge(this);

    /// <summary>
    /// One-line layer description for the details panel: physical count for a
    /// plain model, layers x loops for whole-stack loops (Ouro / Nanbeige), or
    /// stored layers + loop interval + mHC for partial loops (SenseNova-Loop).
    /// </summary>
    public string LayerSummary
    {
        get
        {
            if (!IsLooped) return $"{NumLayers} layers";
            if (!HasPartialLoop)
            {
                return $"{NumLayers} physical layers x {NumLoops} loops = {NumLogicalLayers} logical layers" +
                    (SkipLoopFinalNorm ? " (intermediate loop norm skipped)" : "");
            }
            string mhc = HasMhc ? $", {MhcStreams}-stream mHC" : "";
            string norm = SkipLoopFinalNorm ? " (final norm once, after the last loop)" : "";
            return $"{NumLayers} stored layers, interval [{LoopStart},{ResolvedLoopEnd}) x{NumLoops} = {NumLogicalLayers} logical executions{mhc}{norm}";
        }
    }
}

public sealed class ModelCatalog
{
    private readonly object _gate = new();
    private readonly string _folder;
    private IReadOnlyList<ModelDescriptor>? _models;

    public ModelCatalog(string folder)
    {
        _folder = System.IO.Path.GetFullPath(folder);
    }

    /// <summary>Files skipped during the last scan, with a friendly reason.</summary>
    public IReadOnlyList<ModelScanError> Errors { get; private set; } = [];

    public async Task<IReadOnlyList<ModelDescriptor>> GetAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!forceRefresh && _models is not null) return _models;
        }

        (IReadOnlyList<ModelDescriptor> models, IReadOnlyList<ModelScanError> errors) =
            await ScanAsync(_folder, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _models = models;
            Errors = errors;
        }
        return models;
    }

    private static async Task<(List<ModelDescriptor> Models, List<ModelScanError> Errors)> ScanAsync(
        string folder,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder)) return ([], []);

        string[] paths = [.. Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".smm", StringComparison.OrdinalIgnoreCase))];
        var models = new ConcurrentBag<ModelDescriptor>();
        var errors = new ConcurrentBag<ModelScanError>();
        await Parallel.ForEachAsync(paths, new ParallelOptions
        {
            MaxDegreeOfParallelism = 6,
            CancellationToken = cancellationToken,
        }, (path, _) =>
        {
            try { models.Add(Describe(path)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add(new ModelScanError(path, System.IO.Path.GetFileName(path), FriendlyError(ex)));
            }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        return (
            [.. models.OrderBy(model => model.FileName, StringComparer.OrdinalIgnoreCase)],
            [.. errors.OrderBy(error => error.FileName, StringComparer.OrdinalIgnoreCase)]);
    }

    private static string FriendlyError(Exception ex)
    {
        Exception error = ex.GetBaseException();
        if (error is NotSupportedException or InvalidDataException) return error.Message;
        if (error is IOException or UnauthorizedAccessException)
            return $"Could not read the model file: {error.Message}";
        return error.Message;
    }
    public static ModelDescriptor Describe(string path)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        ModelFormat format = fullPath.EndsWith(".smm", StringComparison.OrdinalIgnoreCase)
            ? ModelFormat.Smm
            : ModelFormat.Gguf;
        var helper = ModelFormatHelpers.GetModelMetaHelperFor(format);
        ModelMetaData meta = helper.LoadMeta(fullPath);
        ModelConfig config = helper.LoadConfig(meta)
            ?? throw new InvalidDataException($"Could not read model config from {fullPath}.");

        string architecture = config.Architecture
            ?? meta.GetString("general.architecture")
            ?? "";
        string basename = meta.GetString("general.basename");
        string name = meta.GetString("general.name");
        string finetune = meta.GetString("general.finetune");
        string fileName = System.IO.Path.GetFileName(fullPath);
        string display = ResolveDisplayName(basename, name, finetune, fileName);
        ModelFamily family = FamilyDetector.Detect(architecture, $"{basename} {name} {finetune} {fileName}");
        SharpMind.Core.Quantization.QuantDType[] usedQuantizations = meta.GetUsedQuantizations();

        // Cache slot split for hybrid Gated DeltaNet models: full-attention
        // logical slots hold a per-token KV cache, DeltaNet slots hold a fixed
        // conv + delta-memory state that does not grow with the context.
        int kvSlots = 0, recurrentSlots = 0;
        long recurrentBytesPerSlot = 0;
        if (config.HasDeltaNet)
        {
            for (int slot = 0; slot < config.NumLogicalLayers; slot++)
            {
                int physical = config.PhysicalLayerIndex(slot);
                if (config.IsRecurrentLayer(physical)) recurrentSlots++;
                else kvSlots++;
            }
            long floats = (long)(config.SsmConvKernel - 1) * config.SsmConvDim
                        + (long)config.SsmTimeStepRank * config.SsmStateSize * config.SsmValueHeadDim;
            recurrentBytesPerSlot = floats * sizeof(float);
        }

        return new ModelDescriptor
        {
            Path = fullPath,
            FileName = fileName,
            SizeBytes = info.Length,
            LastWriteUtc = info.LastWriteTimeUtc,
            DisplayName = display,
            Family = family,
            Architecture = string.IsNullOrWhiteSpace(architecture) ? null : architecture,
            ContextLength = config.MaxSeqLen,
            NumLayers = config.NumLayers,
            NumLoops = config.NumLoops,
            NumLogicalLayers = config.NumLogicalLayers,
            LoopStart = config.LoopStart,
            ResolvedLoopEnd = config.ResolvedLoopEnd,
            HasPartialLoop = config.HasPartialLoop,
            SkipLoopFinalNorm = config.SkipLoopFinalNorm,
            HasMhc = config.HasMhc,
            MhcStart = config.MhcStart,
            MhcEnd = config.MhcEnd,
            MhcStreams = config.MhcStreams,
            KvSlotCount = kvSlots,
            RecurrentSlotCount = recurrentSlots,
            RecurrentStateBytesPerSlot = recurrentBytesPerSlot,
            Quantizations = [.. usedQuantizations.Select(QuantizationFormats.Label)],
            QuantizationTooltip = QuantizationFormats.Tooltip(usedQuantizations),
            NumKvHeads = config.NumKvHeads,
            HiddenDim = config.HiddenDim,
            NumHeads = config.NumHeads,
            FfnDim = config.FfnDim,
            SlidingWindowSize = config.SlidingWindowSize,
            SlidingWindowPattern = config.SlidingWindowPattern,
            IsHybridSlidingWindow = config.IsHybridSlidingWindow,
            SwaLayers = config.SwaLayers,
            LayerKvHeads = config.LayerKvHeads,
            HasDeltaNet = config.HasDeltaNet,
            FullAttentionInterval = config.FullAttentionInterval,
            KeyLength = config.KeyLength ?? config.HeadDimOverride ?? (config.NumHeads > 0 ? config.HiddenDim / config.NumHeads : 0),
            ValueLength = config.ValueLength ?? config.KeyLength ?? config.HeadDimOverride ?? (config.NumHeads > 0 ? config.HiddenDim / config.NumHeads : 0),
        };
    }

    private static readonly System.Text.RegularExpressions.Regex QuantSuffix = new(
        @"(?i)(?:[._\-\s]+(?:q\d+(?:[._\-\s]\d+)?(?:[._\-\s][a-z0-9]+)?|q\d+[._\-\s]k(?:[._\-\s][sml])?|iq\d+(?:[._\-\s][a-z0-9]+)*|tq\d+[._\-\s]\d+|ptq1_0|mxfp4|f16|f32|bf16|fp16|fp32))+$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool IsUnhelpfulName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        string text = value.Trim();
        if (text.Length <= 3) return true;
        if (Guid.TryParse(text, out _)) return true;
        string compact = new(text.Where(char.IsLetterOrDigit).ToArray());
        if (compact.Length >= 16 && compact.All(Uri.IsHexDigit)) return true;
        return text.ToLowerInvariant() is "models" or "model" or "unknown" or "gguf" or "smm"
            or "weights" or "file";
    }

    public static string ResolveDisplayName(
        string? basename,
        string? name,
        string? finetune,
        string fileName)
    {
        foreach (string? candidate in new[] { basename, name, finetune })
        {
            if (!IsUnhelpfulName(candidate)) return candidate!.Trim();
        }

        string stem = System.IO.Path.GetFileNameWithoutExtension(fileName);
        string cleaned = stem;
        while (true)
        {
            string next = QuantSuffix.Replace(cleaned, "");
            if (next.Length == 0 || next.Equals(cleaned, StringComparison.Ordinal)) break;
            cleaned = next;
        }
        cleaned = cleaned.TrimEnd('.', '-', '_', ' ');
        if (cleaned.Length == 0) cleaned = stem;
        return cleaned;
    }
}

public static class FamilyDetector
{
    public static ModelFamily Detect(string? architecture, string? hints)
    {
        string arch = (architecture ?? "").Trim().ToLowerInvariant();
        string text = $"{arch} {hints}".ToLowerInvariant();
        string compact = new(text.Where(char.IsLetterOrDigit).ToArray());
        string id = Normalize(arch);

        if (id.Length == 0)
        {
            string[] known = ["ouro", "nanbeige", "sensenovaloop", "sensenova", "qwen3", "qwen2", "qwen", "llama", "gemma3", "gemma", "mistral", "phi3", "phi", "deepseek", "bert", "gpt2"];
            id = Normalize(known.FirstOrDefault(compact.Contains) ?? "unknown");
        }

        return new ModelFamily(id, DisplayName(id));
    }

    private static string Normalize(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray();
        string result = new string(chars);
        while (result.Contains("--", StringComparison.Ordinal))
            result = result.Replace("--", "-", StringComparison.Ordinal);
        return result.Trim('-');
    }

    private static string DisplayName(string id) => id switch
    {
        "ouro" => "Ouro",
        "nanbeige" => "Nanbeige",
        "sensenova-loop" => "SenseNova Loop",
        "sensenovaloop" => "SenseNova Loop",
        "sensenova" => "SenseNova Loop",
        "qwen3" => "Qwen3",
        "qwen2" => "Qwen2",
        "qwen" => "Qwen",
        "llama" => "Llama",
        "gemma3" => "Gemma 3",
        "gemma" => "Gemma",
        "mistral" => "Mistral",
        "phi3" => "Phi-3",
        "phi" => "Phi",
        "deepseek2" => "DeepSeek 2",
        "deepseek" => "DeepSeek",
        "bert" => "BERT",
        "gpt2" => "GPT-2",
        "unknown" => "Unknown",
        _ => id.Replace('-', ' '),
    };
}





