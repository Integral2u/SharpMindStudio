using System.Text;
using System.Text.RegularExpressions;

namespace SharpMind.Studio.Core.Work;

/// <summary>
/// A small, dependency-free glob and .gitignore matcher for the native file
/// search. It intentionally covers the common patterns (<c>*</c>, <c>**</c>,
/// <c>?</c>, negation and directory-only rules) rather than every corner of the
/// Git specification.
/// </summary>
public static class SearchGlob
{
    public static bool IsMatch(string pattern, string value, bool pathAware = false)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        value = value.Replace('\\', '/');
        pattern = pattern.Replace('\\', '/');
        try
        {
            return ToRegex(pattern, pathAware).IsMatch(value);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static Regex ToRegex(string pattern, bool pathAware)
    {
        var builder = new StringBuilder();
        builder.Append(pathAware ? "^" : "(?:^|/)");

        for (int i = 0; i < pattern.Length; i++)
        {
            char current = pattern[i];
            if (current == '*')
            {
                bool doubleStar = i + 1 < pattern.Length && pattern[i + 1] == '*';
                if (doubleStar)
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        builder.Append("(?:.*/)?");
                    }
                    else
                    {
                        builder.Append(".*");
                    }
                }
                else
                {
                    builder.Append("[^/]*");
                }
            }
            else if (current == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(current.ToString()));
            }
        }

        builder.Append('$');
        return new Regex(
            builder.ToString(),
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            TimeSpan.FromMilliseconds(250));
    }
}

/// <summary>
/// The accumulated .gitignore rules for one directory in the search tree.
/// A set is forked when the walk enters a child directory so a rule in one
/// sibling never leaks into another.
/// </summary>
public sealed class GitIgnoreSet
{
    private readonly List<Rule> _rules;

    private GitIgnoreSet(List<Rule> rules) => _rules = rules;

    public static GitIgnoreSet Empty => new([]);

    public static GitIgnoreSet ForDirectory(string directory) =>
        Empty.WithFile(Path.Combine(directory, ".gitignore"));

    public GitIgnoreSet Clone() => new([.. _rules]);

    public GitIgnoreSet WithFile(string path)
    {
        if (!File.Exists(path)) return this;

        string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch
        {
            return this;
        }

        var rules = new List<Rule>(_rules);
        foreach (string raw in lines)
        {
            Rule? rule = Rule.Parse(baseDirectory, raw);
            if (rule is not null) rules.Add(rule);
        }

        return new GitIgnoreSet(rules);
    }

    public bool IsIgnored(string fullPath, bool isDirectory)
    {
        bool ignored = false;
        foreach (Rule rule in _rules)
        {
            if (rule.DirectoryOnly && !isDirectory) continue;
            if (rule.Matches(fullPath, isDirectory)) ignored = !rule.Negated;
        }

        return ignored;
    }

    private sealed record Rule(
        string BaseDirectory,
        Regex Pattern,
        bool Negated,
        bool DirectoryOnly)
    {
        public bool Matches(string fullPath, bool isDirectory)
        {
            string relative = Path.GetRelativePath(BaseDirectory, fullPath).Replace('\\', '/');
            if (relative.StartsWith("../", StringComparison.Ordinal)) return false;
            return Pattern.IsMatch(relative) || Pattern.IsMatch(Path.GetFileName(fullPath));
        }

        public static Rule? Parse(string baseDirectory, string raw)
        {
            string line = raw.TrimEnd();
            if (line.Length == 0) return null;
            if (line.StartsWith('#')) return null;

            bool negated = line.StartsWith('!');
            if (negated) line = line[1..];
            if (line.Length == 0) return null;

            bool directoryOnly = line.EndsWith('/');
            if (directoryOnly) line = line[..^1];
            if (line.Length == 0) return null;

            bool anchored = line.StartsWith('/');
            if (anchored) line = line[1..];

            // A pattern without a slash matches at any depth. A pattern with a
            // slash (or a leading slash) is anchored to this .gitignore's folder.
            bool pathAware = anchored || line.Contains('/');
            if (line.Contains('/')) line = line.TrimStart('/');

            try
            {
                return new Rule(
                    baseDirectory,
                    SearchGlob.ToRegex(line, pathAware),
                    negated,
                    directoryOnly);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }
}
