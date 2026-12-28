using SharpMind.Studio.Core.Inference;

namespace SharpMind.Studio.Tests;

public sealed class TunePlannerTests
{
    private static ModelDescriptor Model(long sizeBytes = 512L * 1024 * 1024) => new()
    {
        Path = "model.gguf",
        FileName = "model.gguf",
        SizeBytes = sizeBytes,
        LastWriteUtc = DateTimeOffset.UtcNow,
        DisplayName = "model",
        Family = new ModelFamily("qwen2", "Qwen2"),
        ContextLength = 8192,
        NumLayers = 24,
        NumKvHeads = 8,
        HiddenDim = 1024,
        NumHeads = 16,
        KeyLength = 128,
        ValueLength = 128,
    };

    [Fact]
    public void WorkPreset_UsesTheToolSafeGenerator()
    {
        TuneRecommendation tune = TunePlanner.Recommend(
            Model(), TuneTarget.Work, TunePreset.Balanced, ["KVCacherBuilder", "Int8KVCacherBuilder"],
            totalMemoryOverride: 16L * 1024 * 1024 * 1024);

        Assert.Equal("StandardGeneratorBuilder", tune.Overrides.Generator);
        Assert.Equal("KVCacherBuilder", tune.Overrides.Cache);
        Assert.True(tune.Estimate.FitsFull);
        Assert.Contains(tune.Notes, note => note.Contains("StandardGeneratorBuilder"));
    }

    [Fact]
    public void OversizedModel_FallsBackToStreaming()
    {
        TuneRecommendation tune = TunePlanner.Recommend(
            Model(3L * 1024 * 1024 * 1024), TuneTarget.Chat, TunePreset.Balanced, ["KVCacherBuilder"],
            totalMemoryOverride: 2L * 1024 * 1024 * 1024);

        Assert.Equal("Streaming", tune.Overrides.LoadMode);
        Assert.False(tune.Estimate.FitsFull);
        Assert.Contains(tune.Notes, note => note.Contains("Streaming"));
    }

    [Fact]
    public void WorkPresets_RunColderThanChatForReliableToolCalls()
    {
        foreach (TunePreset preset in Enum.GetValues<TunePreset>())
        {
            TuneRecommendation work = TunePlanner.Recommend(
                Model(), TuneTarget.Work, preset, ["KVCacherBuilder"],
                totalMemoryOverride: 16L * 1024 * 1024 * 1024);
            TuneRecommendation chat = TunePlanner.Recommend(
                Model(), TuneTarget.Chat, preset, ["KVCacherBuilder"],
                totalMemoryOverride: 16L * 1024 * 1024 * 1024);

            Assert.True(work.Overrides.Temperature <= 0.2f, $"{preset} Work temperature");
            Assert.True(work.Overrides.Temperature < chat.Overrides.Temperature, $"{preset} Work vs Chat");
        }
    }

    [Fact]
    public void ToolCallRecovery_ChatIsStrictAndWorkUsesLenientOrLoose()
    {
        foreach (TunePreset preset in Enum.GetValues<TunePreset>())
        {
            TuneRecommendation chat = TunePlanner.Recommend(
                Model(), TuneTarget.Chat, preset, ["KVCacherBuilder"],
                totalMemoryOverride: 16L * 1024 * 1024 * 1024);
            TuneRecommendation work = TunePlanner.Recommend(
                Model(), TuneTarget.Work, preset, ["KVCacherBuilder"],
                totalMemoryOverride: 16L * 1024 * 1024 * 1024);

            Assert.Equal("Strict", chat.Overrides.ToolCallRecovery);
            Assert.Equal(
                preset == TunePreset.Accuracy ? "Loose" : "Lenient",
                work.Overrides.ToolCallRecovery);
        }
    }

    [Fact]
    public void AccuracyPreset_UsesLowerTemperatureAndF32Cache()
    {
        TuneRecommendation tune = TunePlanner.Recommend(
            Model(), TuneTarget.Chat, TunePreset.Accuracy, ["KVCacherBuilder", "Int8KVCacherBuilder"],
            totalMemoryOverride: 16L * 1024 * 1024 * 1024);

        Assert.Equal("KVCacherBuilder", tune.Overrides.Cache);
        Assert.Equal(0.2f, tune.Overrides.Temperature);
        Assert.Equal(0.9f, tune.Overrides.TopP);
    }

    [Fact]
    public void PerformancePreset_PrefersFloatCacheWhenItFits()
    {
        TuneRecommendation tune = TunePlanner.Recommend(
            Model(), TuneTarget.Chat, TunePreset.Performance,
            ["KVCacherBuilder", "Int8KVCacherBuilder"],
            totalMemoryOverride: 16L * 1024 * 1024 * 1024);

        Assert.Equal("KVCacherBuilder", tune.Overrides.Cache);
        Assert.Equal("Full", tune.Overrides.LoadMode);
        Assert.True(tune.Estimate.FitsFull);
        Assert.DoesNotContain(tune.Notes, note => note.Contains("lossy"));
    }

    [Fact]
    public void CacheFallsBackToInt8WhenFloatKvDoesNotFit()
    {
        // 24 layers x 8 kv heads x 256 elements is 192 KB/token as float and
        // 48 KB/token as int8. At a 2 GB budget and 1.2 GB weights, the 4k
        // performance context needs int8; float KV would not fit.
        TuneRecommendation tune = TunePlanner.Recommend(
            Model((long)(1.2 * 1024 * 1024 * 1024)), TuneTarget.Chat, TunePreset.Performance,
            ["KVCacherBuilder", "Int8KVCacherBuilder"],
            totalMemoryOverride: 2L * 1024 * 1024 * 1024);

        Assert.Equal("Int8KVCacherBuilder", tune.Overrides.Cache);
        Assert.Equal("Full", tune.Overrides.LoadMode);
        Assert.True(tune.Estimate.FitsFull);
        Assert.Contains(tune.Notes, note => note.Contains("lossy"));
    }

    [Fact]
    public void ContextShrinksBeforeFallingBackToStreaming()
    {
        TuneRecommendation tune = TunePlanner.Recommend(
            Model((long)(1.5 * 1024 * 1024 * 1024)), TuneTarget.Chat, TunePreset.Balanced,
            ["KVCacherBuilder", "Int8KVCacherBuilder"],
            totalMemoryOverride: 2L * 1024 * 1024 * 1024);

        Assert.Equal("Full", tune.Overrides.LoadMode);
        Assert.True(tune.Estimate.FitsFull);
        Assert.InRange(tune.Estimate.ContextTokens, 512, 8191);
        Assert.Contains(tune.Notes, note => note.Contains("Context reduced"));
    }

    [Fact]
    public void WeightsOverBudget_UseStreamingAndMinimumContext()
    {
        TuneRecommendation tune = TunePlanner.Recommend(
            Model(3L * 1024 * 1024 * 1024), TuneTarget.Chat, TunePreset.Balanced,
            ["KVCacherBuilder", "Int8KVCacherBuilder"],
            totalMemoryOverride: 2L * 1024 * 1024 * 1024);

        Assert.Equal("Streaming", tune.Overrides.LoadMode);
        Assert.Equal(512, tune.Estimate.ContextTokens);
        Assert.False(tune.Estimate.FitsFull);
        Assert.Contains(tune.Notes, note => note.Contains("Weights alone exceed"));
    }

    [Fact]
    public void ProfileSet_RequiresAllThreePresets()
    {
        var set = new TuneProfileSet
        {
            ModelFingerprint = "1:2",
            Profiles =
            [
                new TuneProfile { Target = TuneTarget.Chat, Preset = TunePreset.Performance },
                new TuneProfile { Target = TuneTarget.Chat, Preset = TunePreset.Balanced },
                new TuneProfile { Target = TuneTarget.Chat, Preset = TunePreset.Accuracy },
            ],
        };

        Assert.True(set.HasAll(TuneTarget.Chat));
        Assert.False(set.HasAll(TuneTarget.Work));
        Assert.NotNull(set.Find(TuneTarget.Chat, TunePreset.Accuracy));
    }

    [Fact]
    public void KvEstimate_UsesContextAndCacheWidth()
    {
        var model = Model();
        long f32 = TunePlanner.EstimateKvBytes(model, "KVCacherBuilder", 4096);
        long f16 = TunePlanner.EstimateKvBytes(model, "F16KVCacherBuilder", 4096);
        long int8 = TunePlanner.EstimateKvBytes(model, "Int8KVCacherBuilder", 4096);

        Assert.True(f32 > f16);
        Assert.Equal(f32 / 2, f16);
        Assert.Equal(f32 / 4, int8);
    }

    [Fact]
    public void BuilderCatalog_ExposesF16CacheWhenTheEngineProvidesIt()
    {
        BuilderCatalogResult builders = BuilderCatalog.Discover(pluginsFolder: null);

        Assert.Contains(builders.Caches, option =>
            option.Name == "KVCacherBuilder" &&
            option.Type == typeof(SharpMind.Model.KVCacherBuilder));
        Type? f16Type = Type.GetType("SharpMind.Model.F16KVCacherBuilder, SharpMind.Model");
        if (f16Type is not null)
        {
            Assert.Contains(builders.Caches, option =>
                option.Name == "F16KVCacherBuilder" &&
                option.Type == f16Type &&
                !option.IsPlugin);
        }
    }
}

