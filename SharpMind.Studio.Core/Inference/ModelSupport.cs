using SharpMind.Core.Quantization;
using SharpMind.Model.Config;

namespace SharpMind.Studio.Core.Inference;

/// <summary>
/// Human-readable labels for every GGML quantization dtype Studio can display.
/// The names come from <see cref="QuantDType"/> (never a cast to a GGUF wire id).
/// </summary>
public static class QuantizationFormats
{
    public static readonly IReadOnlyList<string> LowBitReadFormats =
        ["Q1_0", "Q2_0", "PTQ1_0", "IQ1_S", "IQ1_M", "TQ1_0", "TQ2_0"];

    public static string Label(QuantDType dtype) => dtype.ToString();

    public static string Description(QuantDType dtype) => dtype switch
    {
        QuantDType.Q1_0 => "Q1_0 - canonical 1-bit sign quant (128 elements / 18 bytes per block)",
        QuantDType.Q2_0 => "Q2_0 - canonical 2-bit signed quant (64 elements / 18 bytes per block)",
        QuantDType.PTQ1_0 => "PTQ1_0 - ternary 1-bit quant (128 elements / 28 bytes per block)",
        QuantDType.IQ1_S => "IQ1_S - 1-bit importance quant (256 elements / 50 bytes per block)",
        QuantDType.IQ1_M => "IQ1_M - 1-bit importance medium (256 elements / 56 bytes per block)",
        QuantDType.TQ1_0 => "TQ1_0 - ternary quant (256 elements / 54 bytes per block)",
        QuantDType.TQ2_0 => "TQ2_0 - ternary quant (256 elements / 66 bytes per block)",
        QuantDType.Q4_K => "Q4_K - 4-bit K-quant",
        QuantDType.Q8_0 => "Q8_0 - 8-bit quant",
        QuantDType.F16 => "F16 - 16-bit float",
        QuantDType.F32 => "F32 - 32-bit float",
        _ => dtype.ToString(),
    };

    public static string Summary(IEnumerable<QuantDType> dtypes)
    {
        string[] labels = [.. dtypes.Select(Label).Distinct(StringComparer.OrdinalIgnoreCase)];
        return labels.Length switch
        {
            0 => "Unknown quantization",
            1 => labels[0],
            _ => "Mixed: " + string.Join(", ", labels),
        };
    }

    public static string Tooltip(IEnumerable<QuantDType> dtypes) =>
        string.Join("\n", dtypes.Select(Description).Distinct(StringComparer.Ordinal));
}

/// <summary>
/// Capability gates for looped (Ouro / Nanbeige) models. CPU inference is the
/// supported path; every other engine action fails loudly or is hidden in UI.
/// </summary>
public static class LoopedModelPolicy
{
    public const string GpuMessage =
        "GPU inference engine (M0) does not support looped models (num_loops > 1); use CPU inference, which does.";

    public const string StreamingMessage =
        "Streaming weight loading is not supported for looped models (num_loops > 1); load the model in Full mode.";

    public const string TrainingMessage =
        "Training a looped model (num_loops > 1) is not supported; the shared weights would need gradients accumulated across every loop. Load it for inference instead.";

    public const string MtpMessage =
        "Looped models (NumLoops > 1) with MTP draft layers (NextnPredictLayers > 0) are not supported.";

    public static bool SupportsGpu(ModelConfig config) => !config.IsLooped;

    public static bool SupportsStreaming(ModelConfig config) => !config.IsLooped;

    public static bool SupportsTraining(ModelConfig config) => !config.IsLooped;

    public static bool SupportsMtp(ModelConfig config) =>
        !config.IsLooped || config.NextnPredictLayers <= 0;

    public static void EnsureStreamingSupported(ModelConfig config, bool streaming)
    {
        if (config.IsLooped && streaming)
            throw new NotSupportedException(StreamingMessage);
    }

    public static void EnsureTrainingSupported(ModelConfig config)
    {
        if (config.IsLooped)
            throw new NotSupportedException(TrainingMessage);
    }

    public static void EnsureMtpSupported(ModelConfig config)
    {
        if (config.IsLooped && config.NextnPredictLayers > 0)
            throw new NotSupportedException(MtpMessage);
    }

    public static string Badge(int physicalLayers, int loops)
    {
        if (loops <= 1) return "";
        int logical = checked(physicalLayers * loops);
        return $"Looped model: {physicalLayers} layers x {loops} loops ({logical} logical layers). CPU inference only in 1.1.4.";
    }

    public static string Badge(ModelConfig config) => Badge(config.NumLayers, config.NumLoops);
}
