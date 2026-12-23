using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SharpMind.Studio.Core.Evaluation;

/// <summary>Schema identifiers written into suite and result files.</summary>
public static class EvalSuiteSchema
{
    public const string Suite = "sharpmind-eval-suite/1";
    public const string Result = "sharpmind-eval-result/1";
}

/// <summary>Defaults inherited by every task in a suite unless overridden.</summary>
public sealed class EvalSuiteDefaults
{
    public string? System { get; set; }

    /// <summary><c>chat</c> renders messages through the model's chat template; <c>completion</c> uses raw text.</summary>
    public string Format { get; set; } = "chat";

    public int MaxNewTokens { get; set; } = 96;
    public float Temperature { get; set; }
    public float RepetitionPenalty { get; set; } = 1.0f;
    public bool EnableThinking { get; set; }

    /// <summary><c>loose</c> folds case and whitespace; <c>strict</c> compares raw text.</summary>
    public string Normalization { get; set; } = "loose";
    public bool CaseSensitive { get; set; }
    public double NumericTolerance { get; set; } = 1e-4;

    /// <summary><c>length</c> divides choice log-likelihood by continuation tokens; <c>sum</c> does not.</summary>
    public string ChoiceNormalization { get; set; } = "length";

    public int MaxTokensPerDocument { get; set; } = 1024;
    public int MaxDocuments { get; set; } = 128;
    public int Seed { get; set; } = 1234;
    public int BootstrapSamples { get; set; } = 1000;

    /// <summary>Extra stop strings merged with the chat template's defaults.</summary>
    public List<string> Stop { get; set; } = [];
}

/// <summary>One task entry in <c>suite.json</c>.</summary>
public sealed class EvalTaskDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Category { get; set; }

    /// <summary><c>generation</c>, <c>choice</c>, or <c>perplexity</c>.</summary>
    public string Type { get; set; } = "generation";

    /// <summary>JSONL data file, resolved relative to the suite file.</summary>
    public string Data { get; set; } = "";

    public string? System { get; set; }
    public string? Format { get; set; }
    public int? MaxNewTokens { get; set; }
    public float? Temperature { get; set; }
    public float? RepetitionPenalty { get; set; }
    public bool? EnableThinking { get; set; }

    /// <summary><c>contains</c>, <c>exact</c>, <c>regex</c>, or <c>numeric</c>.</summary>
    public string? Scorer { get; set; }
    public string? Normalization { get; set; }
    public bool? CaseSensitive { get; set; }
    public double? NumericTolerance { get; set; }
    public string? ChoiceNormalization { get; set; }
    public int? MaxTokensPerDocument { get; set; }
    public int? MaxDocuments { get; set; }
    public List<string> Stop { get; set; } = [];
}

/// <summary>Manifest loaded from a suite JSON file.</summary>
public sealed class EvalSuiteManifest
{
    public string Schema { get; set; } = EvalSuiteSchema.Suite;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public EvalSuiteDefaults Defaults { get; set; } = new();
    public List<EvalTaskDefinition> Tasks { get; set; } = [];
}

/// <summary>Small metadata view used by pickers and <c>eval list</c>.</summary>
public sealed record EvalSuiteInfo(
    string Path,
    string Id,
    string Name,
    string? Description,
    int TaskCount)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

/// <summary>One message in a chat-format eval item.</summary>
public sealed class EvalChatMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
}

/// <summary>Converts a JSON string or string array into a list.</summary>
public sealed class EvalStringListConverter : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return [];
        if (reader.TokenType == JsonTokenType.String)
            return [reader.GetString() ?? ""];
        if (reader.TokenType == JsonTokenType.Number)
            return [reader.GetDecimal().ToString(CultureInfo.InvariantCulture)];

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("expected a string, number, or an array of strings");

        var values = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String)
                values.Add(reader.GetString() ?? "");
            else if (reader.TokenType == JsonTokenType.Number)
                values.Add(reader.GetDecimal().ToString(CultureInfo.InvariantCulture));
            else
                throw new JsonException("expected every value in the array to be a string or number");
        }
        return values;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (string item in value) writer.WriteStringValue(item);
        writer.WriteEndArray();
    }
}

/// <summary>One JSONL row. Which fields are used depends on the task type.</summary>
public sealed class EvalDataItem
{
    public string? Id { get; set; }
    public string? Category { get; set; }
    public string? System { get; set; }

    // Generation and choice context: either a plain prompt or chat messages.
    public string? Prompt { get; set; }
    public List<EvalChatMessage>? Messages { get; set; }

    // Generation scoring. Expected is any acceptable answer.
    [JsonConverter(typeof(EvalStringListConverter))]
    public List<string>? Expected { get; set; }
    public List<string>? RequireAll { get; set; }
    public List<string>? Forbidden { get; set; }
    public string? Scorer { get; set; }
    public string? Normalization { get; set; }
    public bool? CaseSensitive { get; set; }
    public int? MaxNewTokens { get; set; }

    // Multiple choice.
    public List<string>? Choices { get; set; }
    public int? Answer { get; set; }

    // Perplexity document.
    public string? Text { get; set; }

    [JsonIgnore] public string ResolvedId { get; set; } = "";
    [JsonIgnore] public string ResolvedCategory { get; set; } = "";
}

/// <summary>A validated task paired with its parsed data rows.</summary>
public sealed class LoadedEvalTask
{
    public required EvalTaskDefinition Definition { get; init; }
    public required string DataPath { get; init; }
    public required IReadOnlyList<EvalDataItem> Items { get; init; }
    public int TotalItems { get; init; }
}

/// <summary>A validated suite ready to run.</summary>
public sealed class LoadedEvalSuite
{
    public required EvalSuiteManifest Manifest { get; init; }
    public required string SourcePath { get; init; }
    public required string Sha256 { get; init; }
    public required IReadOnlyList<LoadedEvalTask> Tasks { get; init; }
}
