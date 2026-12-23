namespace SharpMind.Studio.Core.Evaluation;

/// <summary>One scored candidate answer for a multiple-choice item.</summary>
public sealed class EvalChoiceScore
{
    public required string Text { get; init; }
    public double LogLikelihood { get; init; }
    public double Score { get; init; }
    public int Tokens { get; init; }
    public bool Selected { get; init; }
}

/// <summary>Per-item result; fields are populated according to the task type.</summary>
public sealed class EvalItemResult
{
    public required string Id { get; init; }
    public required string Category { get; init; }

    /// <summary>Generation and multiple-choice correctness; null for perplexity items.</summary>
    public bool? Passed { get; init; }

    /// <summary>Multiple-choice selected index and its scored candidates.</summary>
    public int? SelectedChoice { get; init; }
    public int? Answer { get; init; }
    public List<EvalChoiceScore>? Choices { get; init; }

    /// <summary>Generation output and expected answers.</summary>
    public string? Generated { get; init; }
    public List<string>? Expected { get; init; }
    public string? Note { get; init; }
    public int? CompletionTokens { get; init; }
    public bool TruncatedPrompt { get; init; }
    public bool TruncatedDocument { get; init; }

    /// <summary>Perplexity document loss and normalization counts.</summary>
    public double? Loss { get; init; }
    public double? BitsPerByte { get; init; }
    public long? Tokens { get; init; }
    public long? Bytes { get; init; }

    public double DurationSeconds { get; init; }
}

/// <summary>Aggregated result for one task in a suite.</summary>
public sealed class EvalTaskResult
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public required string Category { get; init; }
    public required string DataFile { get; init; }

    public int Samples { get; init; }
    public int TotalSamples { get; init; }
    public int Errors { get; init; }

    // Classification tasks (generation and multiple choice).
    public int? Correct { get; init; }
    public double? Accuracy { get; init; }
    public double? AccuracyLow { get; init; }
    public double? AccuracyHigh { get; init; }

    // Language-modelling task (perplexity).
    public double? Loss { get; init; }
    public double? Perplexity { get; init; }
    public double? BitsPerByte { get; init; }
    public long? Tokens { get; init; }
    public long? Bytes { get; init; }
    public int? TruncatedDocuments { get; init; }

    public double DurationSeconds { get; init; }
    public List<EvalItemResult> Items { get; init; } = [];
}

/// <summary>Category roll-up across every task.</summary>
public sealed class EvalCategoryResult
{
    public required string Category { get; init; }
    public int ClassifiedSamples { get; init; }
    public int ClassifiedCorrect { get; init; }
    public double? Accuracy { get; init; }
    public double? AccuracyLow { get; init; }
    public double? AccuracyHigh { get; init; }
    public int PerplexityDocuments { get; init; }
    public long PerplexityTokens { get; init; }
    public long PerplexityBytes { get; init; }
    public double? Loss { get; init; }
    public double? BitsPerByte { get; init; }
}

/// <summary>
/// Complete, serializable report for one suite run against one model. The JSON
/// file is self-contained (including per-item outputs) and the sibling Markdown
/// file is the human-readable view.
/// </summary>
public sealed class EvalSuiteResult
{
    public string Schema { get; set; } = EvalSuiteSchema.Result;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public required string SuiteId { get; init; }
    public required string SuiteName { get; init; }
    public required string SuitePath { get; init; }
    public required string SuiteSha256 { get; init; }

    public required string ModelPath { get; init; }
    public required string ModelName { get; init; }
    public required string ModelFormat { get; init; }
    public string? ModelFingerprint { get; init; }
    public string? Device { get; init; }

    public DateTime StartedUtc { get; init; } = DateTime.UtcNow;
    public DateTime CompletedUtc { get; init; } = DateTime.UtcNow;
    public double DurationSeconds { get; init; }
    public int Seed { get; init; }

    /// <summary>Pooled classification accuracy across generation and choice tasks.</summary>
    public int ClassifiedSamples { get; init; }
    public int ClassifiedCorrect { get; init; }
    public double? Accuracy { get; init; }
    public double? AccuracyLow { get; init; }
    public double? AccuracyHigh { get; init; }

    /// <summary>Pooled perplexity-task statistics (token-weighted loss and bits per byte).</summary>
    public double? Loss { get; init; }
    public double? BitsPerByte { get; init; }
    public long? Tokens { get; init; }
    public long? Bytes { get; init; }

    public List<EvalTaskResult> Tasks { get; init; } = [];
    public List<EvalCategoryResult> Categories { get; init; } = [];

    public string? ReportPath { get; set; }
    public string? MarkdownPath { get; set; }
}
