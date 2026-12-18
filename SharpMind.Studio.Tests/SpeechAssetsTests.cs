using SharpMind.Studio.Core.Speech;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class SpeechAssetsTests
{
    [Fact]
    public void VadLookup_FindsSidecarBesideTheModelAndWarnsWhenMissing()
    {
        using var temp = new TempDirectory();
        string model = temp.Combine("parakeet-tdt-0.6b-v3.q8_0.gguf");
        File.WriteAllBytes(model, [0]);
        string? previous = Environment.GetEnvironmentVariable(SpeechAssets.VadEnvVariable);
        try
        {
            Environment.SetEnvironmentVariable(SpeechAssets.VadEnvVariable, null);
            Assert.Null(SpeechAssets.FindVadPath(model));
            Assert.Equal(SpeechAssets.MissingVadMessage, SpeechAssets.Diagnostic(model));

            string vad = temp.Combine("silero-vad-v6.2-F32.gguf");
            File.WriteAllBytes(vad, [0]);
            Assert.Equal(Path.GetFullPath(vad), SpeechAssets.FindVadPath(model));
            Assert.Null(SpeechAssets.Diagnostic(model));
        }
        finally
        {
            Environment.SetEnvironmentVariable(SpeechAssets.VadEnvVariable, previous);
        }
    }

    [Fact]
    public void Inspect_NonSpeechOrMissingFileReturnsNull()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("not-a-model.gguf");
        Assert.Null(SpeechAssets.Inspect(missing));
        Assert.Null(SpeechAssets.InspectKind(missing));
    }
}
