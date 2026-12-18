using SharpMind.Core.Quantization;
using SharpMind.Studio.Core.Inference;
using SharpMind.Studio.Core.Training;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class ModelSupportTests
{
    [Fact]
    public void QuantizationFormats_LabelNewCanonicalLowBitFormats()
    {
        Assert.Equal("Q1_0", QuantizationFormats.Label(QuantDType.Q1_0));
        Assert.Equal("Q2_0", QuantizationFormats.Label(QuantDType.Q2_0));
        Assert.Equal("PTQ1_0", QuantizationFormats.Label(QuantDType.PTQ1_0));
        Assert.Equal("IQ1_S", QuantizationFormats.Label(QuantDType.IQ1_S));
        Assert.Equal("IQ1_M", QuantizationFormats.Label(QuantDType.IQ1_M));
        Assert.Equal("TQ1_0", QuantizationFormats.Label(QuantDType.TQ1_0));
        Assert.Equal("TQ2_0", QuantizationFormats.Label(QuantDType.TQ2_0));
        Assert.Contains("128 elements / 18 bytes", QuantizationFormats.Description(QuantDType.Q1_0));
        Assert.Contains("64 elements / 18 bytes", QuantizationFormats.Description(QuantDType.Q2_0));
        Assert.Contains("128 elements / 28 bytes", QuantizationFormats.Description(QuantDType.PTQ1_0));
    }

    [Fact]
    public void QuantizationFormats_ShowMixedFilesAsAList()
    {
        Assert.Equal("Q4_K", QuantizationFormats.Summary([QuantDType.Q4_K]));
        Assert.Equal("Mixed: Q4_K, Q8_0",
            QuantizationFormats.Summary([QuantDType.Q4_K, QuantDType.Q8_0]));
        Assert.Equal("Unknown quantization", QuantizationFormats.Summary([]));
        Assert.Contains("Q1_0", QuantizationFormats.Tooltip([QuantDType.Q1_0, QuantDType.Q8_0]));
    }

    [Fact]
    public void FamilyDetector_NamesOuroAndNanbeige()
    {
        Assert.Equal("Ouro", FamilyDetector.Detect("ouro", "").DisplayName);
        Assert.Equal("Nanbeige", FamilyDetector.Detect("nanbeige", "").DisplayName);
    }

    [Fact]
    public void LoopedPolicy_UsesTheExactRefusalMessages()
    {
        Assert.Equal(
            "GPU inference engine (M0) does not support looped models (num_loops > 1); use CPU inference, which does.",
            LoopedModelPolicy.GpuMessage);
        Assert.Equal(
            "Streaming weight loading is not supported for looped models (num_loops > 1); load the model in Full mode.",
            LoopedModelPolicy.StreamingMessage);
        Assert.Equal(
            "Training a looped model (num_loops > 1) is not supported; the shared weights would need gradients accumulated across every loop. Load it for inference instead.",
            LoopedModelPolicy.TrainingMessage);
        Assert.Equal(
            "Looped models (NumLoops > 1) with MTP draft layers (NextnPredictLayers > 0) are not supported.",
            LoopedModelPolicy.MtpMessage);
        Assert.Equal(
            "Looped model: 24 layers x 4 loops (96 logical layers). CPU inference only in 1.1.4.",
            LoopedModelPolicy.Badge(24, 4));
        Assert.Equal("", LoopedModelPolicy.Badge(24, 1));
    }

    [Fact]
    public void TunePlanner_LoopedModel_BudgetsLogicalLayersAndNeverSelectsStreaming()
    {
        ModelDescriptor model = Model(numLayers: 24, loops: 4, logicalLayers: 96);
        TuneRecommendation normal = TunePlanner.Recommend(
            Model(), TuneTarget.Chat, TunePreset.Balanced, ["KVCacherBuilder"],
            totalMemoryOverride: 16L * 1024 * 1024 * 1024);
        TuneRecommendation looped = TunePlanner.Recommend(
            model, TuneTarget.Chat, TunePreset.Balanced, ["KVCacherBuilder"],
            totalMemoryOverride: 16L * 1024 * 1024 * 1024);

        Assert.Equal(4 * normal.Estimate.KvBytes, looped.Estimate.KvBytes);
        Assert.Equal("Full", looped.Overrides.LoadMode);
        Assert.False(looped.Overrides.MtpDraft);
        Assert.Contains(looped.Notes, note => note.Contains("Looped model: 24 layers x 4 loops"));

        TuneRecommendation overBudget = TunePlanner.Recommend(
            Model((long)(3L * 1024 * 1024 * 1024), numLayers: 24, loops: 4, logicalLayers: 96),
            TuneTarget.Chat, TunePreset.Balanced, ["KVCacherBuilder"],
            totalMemoryOverride: 2L * 1024 * 1024 * 1024);
        Assert.Equal("Full", overBudget.Overrides.LoadMode);
        Assert.False(overBudget.Estimate.FitsFull);
        Assert.Equal("Full", TunePlanner.Estimate(
            model, "KVCacherBuilder", 4096, totalMemoryOverride: 1L * 1024).LoadMode);
    }

    [Fact]
    public void ArchitectureTemplate_RendersLogicalLayersForLoopedModel()
    {
        ModelDescriptor model = Model(numLayers: 24, loops: 4, logicalLayers: 96);
        ModelArchitectureTemplate template = ModelArchitectureTemplate.FromDescriptor(model);

        Assert.Equal(24, template.NumLayers);
        Assert.Equal(4, template.NumLoops);
        Assert.Equal(96, template.LogicalLayers);
        Assert.Equal(24, template.LayerTypes.Count);
    }

    [Fact]
    public async Task CatalogScan_RecordsABrokenFileWithoutAborting()
    {
        using var temp = new TempDirectory();
        await File.WriteAllBytesAsync(temp.Combine("broken.gguf"), [1, 2, 3, 4]);
        var catalog = new ModelCatalog(temp.Path);

        IReadOnlyList<ModelDescriptor> models = await catalog.GetAsync(forceRefresh: true);

        Assert.Empty(models);
        ModelScanError error = Assert.Single(catalog.Errors);
        Assert.Equal("broken.gguf", error.FileName);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void DisplayName_RejectsGuidAndGenericNamesAndUsesTheFileNameStem()
    {
        Assert.Equal("LFM2.5-2.6B",
            ModelCatalog.ResolveDisplayName(
                "799e37a4e60bdaae12c03b982cd0b0a531d87047", null, null,
                "LFM2.5-2.6B-Q8_0.gguf"));
        Assert.Equal("Qwen2-0.5B",
            ModelCatalog.ResolveDisplayName("models", null, null, "Qwen2-0.5B.Q2_K.gguf"));
        Assert.Equal("Qwen2-0.5B",
            ModelCatalog.ResolveDisplayName(null, "models", null, "Qwen2-0.5B.Q4_0-sm.gguf"));
        Assert.Equal("bge-small-en-v1.5",
            ModelCatalog.ResolveDisplayName("bge", null, null, "bge-small-en-v1.5-q8_0.gguf"));
        Assert.Equal("DeepSeek-R1-Distill-Qwen-1.5B",
            ModelCatalog.ResolveDisplayName("DeepSeek-R1-Distill-Qwen-1.5B", null, null,
                "DeepSeek-R1-Distill-Qwen-1.5B-Q3_K_M.gguf"));
    }

    private static ModelDescriptor Model(
        long sizeBytes = 512L * 1024 * 1024,
        int numLayers = 24,
        int loops = 1,
        int logicalLayers = 0) => new()
    {
        Path = "model.gguf",
        FileName = "model.gguf",
        SizeBytes = sizeBytes,
        LastWriteUtc = DateTimeOffset.UtcNow,
        DisplayName = "model",
        Family = new ModelFamily("ouro", "Ouro"),
        ContextLength = 8192,
        NumLayers = numLayers,
        NumLoops = loops,
        NumLogicalLayers = logicalLayers,
        NumKvHeads = 8,
        HiddenDim = 1024,
        NumHeads = 16,
        KeyLength = 128,
        ValueLength = 128,
    };
}
