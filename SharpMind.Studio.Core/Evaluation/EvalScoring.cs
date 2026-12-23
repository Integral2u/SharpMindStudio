using System.Globalization;
using System.Text.RegularExpressions;

namespace SharpMind.Studio.Core.Evaluation;

/// <summary>
/// Deterministic answer matchers for generation tasks. A task or item picks one
/// of four scorers: <c>contains</c>, <c>exact</c>, <c>regex</c>, or <c>numeric</c>.
/// <c>expected</c> lists any acceptable answer; <c>requireAll</c> requires every
/// phrase; <c>forbidden</c> rejects a response containing any phrase.
/// </summary>
public static class EvalScoring
{
    private static readonly Regex NumberPattern = new(
        @"(?<![A-Za-z0-9_])[-+]?\d[\d,]*(?:\.\d+)?%?",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly char[] TrailingPunctuation =
        ['.', '!', '?', ';', ':', ',', '"', '\'', '\u201d', '\u2019', ')', ']'];

    /// <summary>Evaluates one generated response against the item's expected/forbidden clauses.</summary>
    public static bool EvaluateGeneration(
        EvalDataItem item,
        EvalTaskDefinition task,
        EvalSuiteDefaults defaults,
        string generated,
        out string note)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(defaults);

        string scorer = (item.Scorer ?? task.Scorer ?? "contains").Trim().ToLowerInvariant();
        string normalization = (item.Normalization ?? task.Normalization ?? defaults.Normalization)
            .Trim().ToLowerInvariant();
        bool caseSensitive = item.CaseSensitive ?? task.CaseSensitive ?? defaults.CaseSensitive;
        double tolerance = task.NumericTolerance ?? defaults.NumericTolerance;

        string candidate = NormalizeForMatch(generated, normalization, caseSensitive, trimEnd: true);
        List<string> expected = item.Expected ?? [];
        List<string> required = item.RequireAll ?? [];
        List<string> forbidden = item.Forbidden ?? [];

        foreach (string phrase in forbidden)
        {
            if (string.IsNullOrEmpty(phrase)) continue;
            string normalizedPhrase = NormalizeForMatch(phrase, normalization, caseSensitive, trimEnd: false);
            if (normalizedPhrase.Length > 0 && candidate.Contains(normalizedPhrase, StringComparison.Ordinal))
            {
                note = $"forbidden text present: '{phrase}'";
                return false;
            }
        }

        foreach (string phrase in required)
        {
            if (string.IsNullOrEmpty(phrase)) continue;
            string normalizedPhrase = NormalizeForMatch(phrase, normalization, caseSensitive, trimEnd: false);
            if (!candidate.Contains(normalizedPhrase, StringComparison.Ordinal))
            {
                note = $"missing required text: '{phrase}'";
                return false;
            }
        }

        if (expected.Count == 0)
        {
            note = "ok";
            return true;
        }

        bool matched = scorer switch
        {
            "exact" => expected.Any(answer => string.Equals(
                candidate,
                NormalizeForMatch(answer, normalization, caseSensitive, trimEnd: true),
                StringComparison.Ordinal)),
            "contains" => expected.Any(answer =>
            {
                string normalizedAnswer = NormalizeForMatch(answer, normalization, caseSensitive, trimEnd: false);
                return normalizedAnswer.Length > 0 &&
                       candidate.Contains(normalizedAnswer, StringComparison.Ordinal);
            }),
            "regex" => expected.Any(pattern => Regex.IsMatch(
                generated,
                pattern,
                RegexOptions.CultureInvariant | RegexOptions.Multiline |
                (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase))),
            "numeric" => MatchesNumber(generated, expected, tolerance),
            _ => false,
        };

        note = matched ? "ok" : $"expected {scorer}: {string.Join(" | ", expected)}";
        return matched;
    }

    /// <summary>
    /// Normalizes text for literal matching. <c>loose</c> folds case (unless
    /// case-sensitive) and whitespace; <c>strict</c> preserves whitespace too.
    /// Exact matching also ignores surrounding whitespace and trailing punctuation.
    /// </summary>
    public static string NormalizeForMatch(
        string text, string normalization, bool caseSensitive, bool trimEnd)
    {
        string value = text;
        if (!caseSensitive) value = value.ToLowerInvariant();

        if (string.Equals(normalization, "strict", StringComparison.OrdinalIgnoreCase))
        {
            if (trimEnd) value = value.Trim().TrimEnd(TrailingPunctuation).TrimEnd();
            return value;
        }

        value = Regex.Replace(value, @"\s+", " ").Trim();
        if (trimEnd)
        {
            value = value.TrimEnd(TrailingPunctuation).Trim();
            if ((value.StartsWith('"') && value.EndsWith('"')) ||
                (value.StartsWith('\'') && value.EndsWith('\'')))
                value = value[1..^1].Trim();
        }
        return value;
    }

    /// <summary>Converts token-weighted nats into bits per UTF-8 byte.</summary>
    public static double BitsPerByte(double lossNatsPerToken, long tokens, long bytes)
    {
        if (!double.IsFinite(lossNatsPerToken) || lossNatsPerToken < 0 || tokens <= 0 || bytes <= 0)
            return double.NaN;
        return lossNatsPerToken * tokens / (Math.Log(2) * bytes);
    }

    /// <summary>Parses a numeric answer, tolerating thousands separators and a trailing percent sign.</summary>
    public static bool TryParseNumber(string text, out double value)
    {
        string cleaned = text.Trim().TrimEnd('%').Trim().Replace(",", "");
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>All numbers in <paramref name="text"/>, in order of appearance.</summary>
    public static IReadOnlyList<double> ExtractNumbers(string text)
    {
        var numbers = new List<double>();
        foreach (Match match in NumberPattern.Matches(text))
        {
            string token = match.Value.TrimEnd('%');
            if (TryParseNumber(token, out double value)) numbers.Add(value);
        }
        return numbers;
    }

    private static bool MatchesNumber(string text, IEnumerable<string> expected, double tolerance)
    {
        double[] targets = [.. expected
            .Select(value => TryParseNumber(value, out double parsed) ? parsed : double.NaN)
            .Where(value => !double.IsNaN(value))];
        if (targets.Length == 0) return false;

        double[] found = [.. ExtractNumbers(text)];
        if (found.Length == 0) return false;

        foreach (double target in targets)
        {
            foreach (double value in found)
            {
                double scale = Math.Max(1.0, Math.Abs(target));
                if (Math.Abs(value - target) <= Math.Max(tolerance, tolerance * scale))
                    return true;
            }
        }
        return false;
    }
}

/// <summary>Bootstrap helpers used for suite and category confidence intervals.</summary>
public static class EvalStatistics
{
    /// <summary>Returns the mean and a percentile bootstrap 95% interval over the values.</summary>
    public static (double Mean, double Low, double High) MeanConfidenceInterval(
        IReadOnlyList<double> values, int samples, int seed)
    {
        if (values.Count == 0) return (double.NaN, double.NaN, double.NaN);

        double mean = values.Average();
        if (values.Count == 1) return (mean, mean, mean);

        samples = Math.Max(1, samples);
        var random = new Random(seed);
        var means = new double[samples];
        for (int sample = 0; sample < samples; sample++)
        {
            double total = 0;
            for (int i = 0; i < values.Count; i++)
                total += values[random.Next(values.Count)];
            means[sample] = total / values.Count;
        }
        Array.Sort(means);
        return (mean, Percentile(means, 0.025), Percentile(means, 0.975));
    }

    private static double Percentile(double[] sorted, double quantile)
    {
        if (sorted.Length == 0) return double.NaN;
        double position = Math.Clamp(quantile, 0, 1) * (sorted.Length - 1);
        int lower = (int)Math.Floor(position);
        int upper = (int)Math.Ceiling(position);
        if (lower == upper) return sorted[lower];
        double fraction = position - lower;
        return sorted[lower] + (sorted[upper] - sorted[lower]) * fraction;
    }
}
