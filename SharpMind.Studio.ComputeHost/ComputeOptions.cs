using SharpMind.Studio.Core.Compute;
using SharpMind.Studio.Core.Storage;

namespace SharpMind.Studio.ComputeHost;

/// <summary>Environment-driven settings for the SharpMind Compute host.</summary>
public sealed class ComputeOptions
{
    public string Token { get; init; } = "";
    public bool AllowAnonymous { get; init; }
    public string DataRoot { get; init; } = StudioPaths.Root;
    public string? ModelPath { get; set; }
    public string ModelsFolder { get; init; } = Path.Combine(StudioPaths.Root, "Models");
    public string PluginsFolder { get; init; } = Path.Combine(AppContext.BaseDirectory, "plugins");

    /// <summary>
    /// Accelerator plugin applied to training jobs that do not name one. "auto"
    /// picks the first loaded plugin; blank keeps the CPU default.
    /// </summary>
    public string? Accelerator { get; init; }

    /// <summary>
    /// Accelerator plugin used for inference. Blank tries every loaded plugin and
    /// falls back to the CPU when none can run the model; "CPU" disables the GPU path.
    /// </summary>
    public string? InferenceAccelerator { get; init; }

    /// <summary>
    /// When a training accelerator refuses a job, retry it on the CPU with a loud
    /// log line instead of failing. Set SHARPMIND_ACCELERATOR_FALLBACK=false to fail
    /// on refusal, matching the library's no-silent-fallback rule.
    /// </summary>
    public bool AcceleratorFallback { get; init; } = true;

    /// <summary>
    /// Default prompt-lookup draft length for chat completions: 0 disables it,
    /// 1..16 enables drafting. Set with SHARPMIND_PROMPT_LOOKUP=true (6) or
    /// SHARPMIND_PROMPT_LOOKUP_DRAFT=&lt;n&gt;. Per-request prompt_lookup /
    /// prompt_lookup_draft fields override this default.
    /// </summary>
    public int PromptLookupDraft { get; init; }

    public int ResolvePromptLookupDraft(bool? requestEnabled, int? requestDraft) =>
        PromptLookupPolicy.Resolve(PromptLookupDraft, requestEnabled, requestDraft);

    /// <summary>Uploaded datasets and other job inputs live here.</summary>
    public string FilesFolder => Path.Combine(DataRoot, "Files");

    /// <summary>Default folder for relative training export paths.</summary>
    public string TrainingFolder => Path.Combine(DataRoot, "Training");

    public static ComputeOptions FromEnvironment()
    {
        string dataRoot = Env("SHARPMIND_DATA")
            ?? StudioPaths.Root;

        string models = Env("SHARPMIND_MODELS_DIR")
            ?? Path.Combine(dataRoot, "Models");
        string plugins = Env("SHARPMIND_PLUGINS")
            ?? Path.Combine(AppContext.BaseDirectory, "plugins");

        string? model = Env("SHARPMIND_MODEL");
        if (string.IsNullOrWhiteSpace(model) && Directory.Exists(models))
        {
            model = Directory.EnumerateFiles(models, "*.smm", SearchOption.TopDirectoryOnly)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
                ?? Directory.EnumerateFiles(models, "*.gguf", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
        }

        int promptLookupDraft = 0;
        if (int.TryParse(Env("SHARPMIND_PROMPT_LOOKUP_DRAFT"), out int parsedLookup))
            promptLookupDraft = Math.Clamp(parsedLookup, 0, PromptLookupPolicy.MaxDraft);
        else if (string.Equals(
                     Env("SHARPMIND_PROMPT_LOOKUP"), "true", StringComparison.OrdinalIgnoreCase))
            promptLookupDraft = PromptLookupPolicy.DefaultDraftWhenEnabled;

        return new ComputeOptions
        {
            Token = Env("SHARPMIND_TOKEN") ?? "",
            AllowAnonymous = string.Equals(
                Env("SHARPMIND_ALLOW_ANONYMOUS"), "true", StringComparison.OrdinalIgnoreCase),
            DataRoot = Path.GetFullPath(dataRoot),
            ModelPath = string.IsNullOrWhiteSpace(model) ? null : Path.GetFullPath(model),
            ModelsFolder = Path.GetFullPath(models),
            PluginsFolder = Path.GetFullPath(plugins),
            Accelerator = Env("SHARPMIND_ACCELERATOR"),
            InferenceAccelerator = Env("SHARPMIND_INFERENCE_ACCELERATOR"),
            AcceleratorFallback = !string.Equals(
                Env("SHARPMIND_ACCELERATOR_FALLBACK"), "false", StringComparison.OrdinalIgnoreCase),
            PromptLookupDraft = promptLookupDraft,
        };
    }

    public string ModelId =>
        string.IsNullOrWhiteSpace(ModelPath)
            ? "default"
            : Path.GetFileNameWithoutExtension(ModelPath);

    public bool ModelConfigured =>
        !string.IsNullOrWhiteSpace(ModelPath) && File.Exists(ModelPath);

    /// <summary>Resolves a model name against <see cref="ModelsFolder"/>, rejecting path escapes.</summary>
    public string? ResolveModelFile(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string fileName = Path.GetFileName(name.Trim());
        if (!fileName.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
        string candidate = Path.Combine(ModelsFolder, fileName);
        return File.Exists(candidate) ? candidate : null;
    }

    public bool IsSupportedModelName(string name)
    {
        string extension = Path.GetExtension(name);
        return extension.Equals(".smm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gguf", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Token) || AllowAnonymous;

    private static string? Env(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
