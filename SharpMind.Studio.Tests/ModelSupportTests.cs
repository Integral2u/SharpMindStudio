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
    public void QuantizationFormats_DescribeThePracticalIqTargets()
    {
        Assert.Contains("32 elements / 18 bytes", QuantizationFormats.Description(QuantDType.IQ4_NL));
        Assert.Contains("256 elements / 136 bytes", QuantizationFormats.Description(QuantDType.IQ4_XS));
        Assert.Contains("256 elements / 110 bytes", QuantizationFormats.Description(QuantDType.IQ3_S));
        Assert.Contains("256 elements / 98 bytes", QuantizationFormats.Description(QuantDType.IQ3_XXS));
        // The four practical IQ encoders are valid quantize targets; the
        // 1-bit/ternary read formats and IQ2 are still not.
        Assert.True(TensorQuantizer.IsSupportedTarget(QuantDType.IQ4_NL));
        Assert.True(TensorQuantizer.IsSupportedTarget(QuantDType.IQ4_XS));
        Assert.True(TensorQuantizer.IsSupportedTarget(QuantDType.IQ3_S));
        Assert.True(TensorQuantizer.IsSupportedTarget(QuantDType.IQ3_XXS));
        Assert.False(TensorQuantizer.IsSupportedTarget(QuantDType.Q1_0));
        Assert.False(TensorQuantizer.IsSupportedTarget(QuantDType.IQ1_S));
        Assert.False(TensorQuantizer.IsSupportedTarget(QuantDType.MXFP4));
        Assert.False(TensorQuantizer.IsSupportedTarget(QuantDType.IQ2_XXS));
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
    public void FamilyDetector_NamesOuroNanbeigeAndSenseNovaLoop()
    {
        Assert.Equal("Ouro", FamilyDetector.Detect("ouro", "").DisplayName);
        Assert.Equal("Nanbeige", FamilyDetector.Detect("nanbeige", "").DisplayName);
        ModelFamily sense = FamilyDetector.Detect("sensenova_loop", "");
        Assert.Equal("sensenova-loop", sense.Id);
        Assert.Equal("SenseNova Loop", sense.DisplayName);
        Assert.Equal("SenseNova Loop",
            FamilyDetector.Detect(null, "SenseNova-Loop-9B-Q4_K_M.gguf").DisplayName);
    }

    [Fact]
    public void LoopedPolicy_BadgeForPartialLoopReadsStoredLayersIntervalAndMhc()
    {
        Assert.Equal(
            "Looped model: 32 stored layers, interval [4,28) x2 (56 logical executions), 2-stream mHC. CPU inference only in 1.1.4.",
            LoopedModelPolicy.Badge(32, 2, 56, partial: true, loopStart: 4, loopEnd: 28, mhcStreams: 2));
        Assert.Equal("", LoopedModelPolicy.Badge(32, 1, 32, partial: false, loopStart: 0, loopEnd: 32, mhcStreams: 0));

        ModelDescriptor sense = SenseNovaDescriptor();
        Assert.Equal(
            "Looped model: 32 stored layers, interval [4,28) x2 (56 logical executions), 2-stream mHC. CPU inference only in 1.1.4.",
            sense.LoopedSummary);
    }

    [Fact]
    public void Descriptor_LayerSummary_DescribesPartialAndWholeStackLoops()
    {
        Assert.Equal(
            "32 stored layers, interval [4,28) x2 = 56 logical executions, 2-stream mHC (final norm once, after the last loop)",
            SenseNovaDescriptor().LayerSummary);
        Assert.Equal("24 physical layers x 4 loops = 96 logical layers",
            Model(numLayers: 24, loops: 4, logicalLayers: 96).LayerSummary);
        Assert.Equal("24 layers", Model().LayerSummary);
    }

    [Fact]
    public void TunePlanner_SenseNovaLoop_Uses14KvSlotsAnd42DeltaNetStateSlots()
    {
        ModelDescriptor model = SenseNovaDescriptor();
        const int context = 4096;
        long expected = 14L * 8 * (128 + 128) * 4 * context + 42L * 4096;
        Assert.Equal(expected, TunePlanner.EstimateKvBytes(model, "KVCacherBuilder", context));

        TuneRecommendation rec = TunePlanner.Recommend(
            model, TuneTarget.Chat, TunePreset.Balanced, ["KVCacherBuilder"],
            totalMemoryOverride: 16L * 1024 * 1024 * 1024);
        Assert.Contains(rec.Notes, note => note.Contains(
            "Looped model: 32 stored layers, interval [4,28) x2 (56 logical executions), 2-stream mHC"));
        Assert.Contains(rec.Notes, note => note.Contains("14 KV slot(s) and 42 DeltaNet state slot(s)"));
        Assert.Equal("Full", rec.Overrides.LoadMode);
        Assert.False(rec.Overrides.MtpDraft);
    }

    [Fact]
    public void ArchitectureTemplate_SeededFromPartialLoop_KeepsExecutionCount()
    {
        ModelArchitectureTemplate template = ModelArchitectureTemplate.FromDescriptor(SenseNovaDescriptor());
        Assert.Equal(32, template.NumLayers);
        Assert.Equal(2, template.NumLoops);
        Assert.Equal(56, template.LogicalLayers);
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

    private static ModelDescriptor SenseNovaDescriptor() => Model(
        sizeBytes: 4L * 1024 * 1024 * 1024,
        numLayers: 32,
        loops: 2,
        logicalLayers: 56,
        loopStart: 4,
        resolvedLoopEnd: 28,
        hasPartialLoop: true,
        hasMhc: true,
        mhcStreams: 2,
        kvSlotCount: 14,
        recurrentSlotCount: 42,
        recurrentStateBytes: 4096,
        skipLoopFinalNorm: true);

    private static ModelDescriptor Model(
        long sizeBytes = 512L * 1024 * 1024,
        int numLayers = 24,
        int loops = 1,
        int logicalLayers = 0,
        int loopStart = 0,
        int resolvedLoopEnd = 0,
        bool hasPartialLoop = false,
        bool hasMhc = false,
        int mhcStreams = 0,
        int kvSlotCount = 0,
        int recurrentSlotCount = 0,
        long recurrentStateBytes = 0,
        bool skipLoopFinalNorm = false) => new()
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
        LoopStart = loopStart,
        ResolvedLoopEnd = resolvedLoopEnd,
        HasPartialLoop = hasPartialLoop,
        HasMhc = hasMhc,
        MhcStreams = mhcStreams,
        KvSlotCount = kvSlotCount,
        RecurrentSlotCount = recurrentSlotCount,
        RecurrentStateBytesPerSlot = recurrentStateBytes,
        SkipLoopFinalNorm = skipLoopFinalNorm,
        NumKvHeads = 8,
        HiddenDim = 1024,
        NumHeads = 16,
        KeyLength = 128,
        ValueLength = 128,
    };
}
