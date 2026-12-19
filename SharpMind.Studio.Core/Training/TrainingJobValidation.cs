using SharpMind.Model.Config;
using SharpMind.Model.Format;
using SharpMind.Studio.Core.Inference;
using SharpMind.Training;

namespace SharpMind.Studio.Core.Training;

/// <summary>
/// Shared checks and summary text for the job editor. The editor and the run
/// action use the same rules so a form that looks valid cannot fail on a
/// dimension the review did not flag.
/// </summary>
public static class TrainingJobValidation
{
    public static IReadOnlyList<string> Warnings(TrainingJobSettings job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var warnings = new List<string>();

        if (job.NumLoops < 1)
            warnings.Add("Loops must be at least 1.");

        if (job.HiddenDim <= 0 || job.NumLayers <= 0 || job.NumHeads <= 0
            || job.NumKvHeads <= 0 || job.FfnDim <= 0 || job.MaxSeqLen <= 0)
        {
            warnings.Add("Model dimensions and context length must be positive.");
        }
        else
        {
            if (job.HiddenDim % job.NumHeads != 0)
                warnings.Add($"HiddenDim ({job.HiddenDim}) must be divisible by NumHeads ({job.NumHeads}).");
            if (job.NumHeads % job.NumKvHeads != 0)
                warnings.Add($"NumHeads ({job.NumHeads}) must be divisible by NumKvHeads ({job.NumKvHeads}).");
            if (job.SeqLen > job.MaxSeqLen)
                warnings.Add($"Sequence length ({job.SeqLen}) exceeds the context ({job.MaxSeqLen}).");
        }

        if (job.ValidationPercent + job.TestPercent >= 100)
            warnings.Add("Validation and held-out exam splits together must stay below 100%.");

        if (job.Sources.Count == 0)
        {
            warnings.Add("Add at least one corpus source.");
        }
        else
        {
            if (job.Sources.Any(source => string.IsNullOrWhiteSpace(source.Component.TypeName)))
                warnings.Add("A source has no component type; remove it and add it again.");
            if (job.Sources.Any(source =>
                    source.Component.TypeName.Contains("TextFileSource", StringComparison.Ordinal)
                    && (!source.Component.Args.TryGetValue("path", out string? path)
                        || string.IsNullOrWhiteSpace(path))))
                warnings.Add("A text source has no path.");

            if (job.Sources.Any(source =>
                    source.Component.TypeName.Contains("TextFileSource", StringComparison.Ordinal)
                    && source.Component.Args.TryGetValue("path", out string? textPath)
                    && !string.IsNullOrWhiteSpace(textPath)
                    && (textPath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
                        || textPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))))
            {
                warnings.Add(
                    "A JSONL file is read as plain text. Use the JSONL source so each record's text is parsed.");
            }
        }

        if (job.SftMode && !job.IsFineTune)
            warnings.Add("Instruction tuning (SFT) needs a fine-tune base model; pick a packaged .smm first.");

        if (job.IsFineTune && LoopedBaseModelError(job.BaseModelPath) is { } loopedBase)
            warnings.Add(loopedBase);

        if (job.NumLoops > 1)
            warnings.Add(LoopedModelPolicy.TrainingMessage);

        if (job.IsSft)
        {
            foreach (JobSource source in job.Sources)
            {
                if (!source.Component.Args.TryGetValue("path", out string? path)
                    || string.IsNullOrWhiteSpace(path))
                {
                    warnings.Add("SFT reads chat JSONL; a source has no path.");
                    continue;
                }

                string trimmed = path.Trim();
                if (!trimmed.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
                    && !trimmed.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    && !trimmed.Contains("*.json", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"SFT expects chat JSONL records, but '{trimmed}' does not look like a JSONL path.");
                }
            }
        }

        if (TrainingModelOptions.ValidateQat(job.QuantAwareTraining, job.HiddenDim) is { } qatProblem)
            warnings.Add(qatProblem);

        if (job.TotalSteps <= 0)
            warnings.Add("Total steps must be positive.");

        if (job.Seed < 0)
            warnings.Add("Seed must be zero or positive.");

        return warnings;
    }

    /// <summary>
    /// Returns the training refusal message when the fine-tune base is a looped
    /// model (num_loops > 1); null for ordinary models, missing files or bad files.
    /// </summary>
    public static string? LoopedBaseModelError(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full = Path.GetFullPath(path);
        if (!File.Exists(full)) return null;
        try
        {
            ModelFormat format = full.EndsWith(".smm", StringComparison.OrdinalIgnoreCase)
                ? ModelFormat.Smm
                : ModelFormat.Gguf;
            var helper = ModelFormatHelpers.GetModelMetaHelperFor(format);
            ModelConfig? config = helper.LoadConfig(helper.LoadMeta(full));
            return config?.IsLooped == true ? LoopedModelPolicy.TrainingMessage : null;
        }
        catch
        {
            return null;
        }
    }

    public static string ParameterEstimate(TrainingJobSettings job)
    {
        long? count = ParameterCount(job);
        return count is > 0 ? FormatCount(count.Value) : "-";
    }

    /// <summary>Parameter count for the editor's model dimensions, or null when they are invalid.</summary>
    public static long? ParameterCount(TrainingJobSettings job)
    {
        ArgumentNullException.ThrowIfNull(job);
        try
        {
            int vocab = Math.Max(1, job.VocabSize > 0 ? job.VocabSize : job.TokenizerVocabSize);
            var config = TrainingModelOptions.ResolveModelConfig(job, vocab);
            return ModelSizer.CountParameters(config);
        }
        catch
        {
            return null;
        }
    }

    private static string FormatCount(long count)
        => count >= 1_000_000
            ? $"{count / 1_000_000d:0.0}M"
            : $"{count / 1_000d:0.0}k";

    public static string PrecisionLabel(TrainingJobSettings job)
        => string.IsNullOrWhiteSpace(job.QuantAwareTraining) ? "F32" : job.QuantAwareTraining;

    public static string DeviceLabel(TrainingJobSettings job)
        => string.IsNullOrWhiteSpace(job.Accelerator) ? "CPU" : job.Accelerator;

    public static string BatchLabel(TrainingJobSettings job)
        => $"batch {job.BatchSize} x {job.SeqLen}";
}
