using System.Text;
using System.Text.RegularExpressions;
using SharpMind.Core;

namespace SharpMind.Studio.Core.Work;

/// <summary>
/// File tools for Work mode. Every operation resolves through one path jail and
/// asks the project permission profile before touching disk. Path jailing is a
/// guardrail for a cooperative model, not an OS sandbox.
/// </summary>
public sealed class WorkFileTools(
    string projectRoot,
    IReadOnlyList<string> allowedRoots,
    Func<WorkToolAccess, Task<bool>>? permission = null)
{
    private static readonly char[] Separators =
        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", ".venv", "__pycache__",
        "bin", "obj", "node_modules", "packages",
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".7z", ".avi", ".bin", ".bmp", ".class", ".dll", ".dylib", ".exe", ".flac",
        ".gif", ".gz", ".ico", ".jpeg", ".jpg", ".mkv", ".mov", ".mp3", ".mp4",
        ".nupkg", ".ogg", ".pdf", ".png", ".so", ".tar", ".ttf", ".wav", ".webm",
        ".webp", ".woff", ".woff2", ".zip",
    };

    private readonly string _root = NormalizeRoot(projectRoot);
    private readonly IReadOnlyList<string> _roots = [.. allowedRoots.Select(NormalizeRoot).Distinct(StringComparer.OrdinalIgnoreCase)];

    public WorkFileTools(string projectRoot, Func<WorkToolAccess, Task<bool>>? permission = null)
        : this(projectRoot, [projectRoot], permission)
    {
    }

    [ToolDesc("Lists files and folders inside the project. Use relative paths, with '.' for the project root.")]
    public async Task<string> ListFiles(
        [ToolDesc("Relative directory path. Use '.' for the project root.")] string relativePath = ".")
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(ListFiles), WorkToolCategory.Read, relativePath))
                return Denied(nameof(ListFiles), relativePath);
            if (!Directory.Exists(path)) return $"Directory not found: {relativePath}";

            string[] entries = Directory.GetFileSystemEntries(path)
                .OrderByDescending(entry => Directory.Exists(entry))
                .ThenBy(entry => Path.GetFileName(entry), StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (entries.Length == 0) return "Directory is empty.";

            var output = new StringBuilder();
            foreach (string entry in entries)
                output.AppendLine($"{(Directory.Exists(entry) ? "[DIR]" : "[FILE]")} {Path.GetFileName(entry)}");
            return output.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            return $"Error listing files: {ex.Message}";
        }
    }

    [ToolDesc(
        "Reads a UTF-8 text file inside the project. Use a relative path. "
        + "With no line range the full file is returned unchanged; pass startLine "
        + "and/or maxLines for a numbered, bounded slice.")]
    public async Task<string> ReadFile(
        [ToolDesc("Relative path to the file.")] string relativePath,
        [ToolDesc("First line to return, 1-based. Defaults to 1.")] int startLine = 1,
        [ToolDesc("Maximum number of lines to return. 0 returns through the end of the file.")] int maxLines = 0)
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(ReadFile), WorkToolCategory.Read, relativePath))
                return Denied(nameof(ReadFile), relativePath);
            if (!File.Exists(path)) return $"File not found: {relativePath}";
            if (new FileInfo(path).Length > 2 * 1024 * 1024)
                return $"File is larger than 2 MB: {relativePath}";

            string content = await File.ReadAllTextAsync(path);
            if (startLine <= 1 && maxLines <= 0) return content;

            string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            int total = normalized.EndsWith('\n') ? lines.Length - 1 : lines.Length;
            if (total == 0) return $"{relativePath} is empty (0 lines).";

            startLine = Math.Clamp(startLine, 1, total);
            int count = maxLines > 0
                ? Math.Min(maxLines, total - startLine + 1)
                : total - startLine + 1;
            int endLine = startLine + count - 1;
            var output = new StringBuilder();
            output.Append($"{relativePath} (lines {startLine}-{endLine} of {total}):\n");
            for (int i = startLine; i <= endLine; i++)
            {
                output.Append(i).Append(": ").Append(lines[i - 1]);
                if (i < endLine) output.Append('\n');
            }
            if (endLine < total)
            {
                output.Append($"\n[truncated: showing lines {startLine}-{endLine} of {total}; "
                    + $"pass startLine={endLine + 1} to continue]");
            }
            return output.ToString();
        }
        catch (Exception ex)
        {
            return $"Error reading file: {ex.Message}";
        }
    }

    [ToolDesc(
        "Searches text files inside the project and returns matching lines with line numbers. "
        + "Literal search is case-insensitive by default; set regex=true for a regular expression. "
        + "Respects .gitignore, skips binary files and build folders, and accepts a file glob in include.")]
    public async Task<string> SearchFiles(
        [ToolDesc("Text or regular expression to search for.")] string query,
        [ToolDesc("Relative directory to search from. Use '.' for the project root.")] string relativePath = ".",
        [ToolDesc("Maximum number of matching lines to return.")] int maxResults = 50,
        [ToolDesc("Treat the query as a regular expression instead of literal text.")] bool regex = false,
        [ToolDesc("Match case when true. The default is case-insensitive.")] bool caseSensitive = false,
        [ToolDesc("File glob to include, for example '*.cs'. Use '*' for every text file.")] string include = "*",
        [ToolDesc("Number of matching lines to skip before returning results.")] int offset = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query))
                return "Search text is required.";

            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(SearchFiles), WorkToolCategory.Read, relativePath))
                return Denied(nameof(SearchFiles), relativePath);

            bool searchFile = File.Exists(path);
            if (!searchFile && !Directory.Exists(path)) return $"Directory not found: {relativePath}";

            Regex? pattern = null;
            if (regex)
            {
                try
                {
                    pattern = new Regex(
                        query,
                        RegexOptions.CultureInvariant
                        | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase),
                        TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException ex)
                {
                    return $"Invalid regular expression: {ex.Message}";
                }
            }

            maxResults = Math.Clamp(maxResults, 1, 200);
            offset = Math.Max(0, offset);
            var matches = new List<string>();
            bool timedOut = false;
            bool hasMore = false;
            int seenMatches = 0;
            string searchRoot = searchFile ? Path.GetDirectoryName(path) ?? _root : path;

            var pending = new Stack<(string Directory, GitIgnoreSet Ignores)>();
            pending.Push((searchRoot, GitIgnoreSet.ForDirectory(searchRoot)));

            while (pending.Count > 0 && !hasMore)
            {
                (string directory, GitIgnoreSet ignores) = pending.Pop();
                string[] files;
                string[] directories;
                try
                {
                    files = Directory.GetFiles(directory);
                    directories = Directory.GetDirectories(directory);
                }
                catch
                {
                    continue;
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    if (hasMore) break;
                    if (searchFile && !string.Equals(file, path, StringComparison.OrdinalIgnoreCase)) continue;
                    if (BinaryExtensions.Contains(Path.GetExtension(file))) continue;
                    if (ignores.IsIgnored(file, isDirectory: false)) continue;
                    if (!IncludeMatches(include, searchRoot, file)) continue;

                    long length;
                    try { length = new FileInfo(file).Length; }
                    catch { continue; }
                    if (length > 2 * 1024 * 1024) continue;
                    if (await IsBinaryAsync(file)) continue;

                    try
                    {
                        string relative = Path.GetRelativePath(_root, file).Replace('\\', '/');
                        int lineNumber = 0;
                        await foreach (string line in File.ReadLinesAsync(file))
                        {
                            lineNumber++;
                            if (!LineMatches(line, query, pattern, caseSensitive)) continue;

                            if (seenMatches++ < offset) continue;
                            if (matches.Count >= maxResults)
                            {
                                hasMore = true;
                                break;
                            }

                            string text = line.Trim();
                            if (text.Length > 220) text = text[..220] + "...";
                            matches.Add($"{relative}:{lineNumber}: {text}");
                        }
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        timedOut = true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // A file that disappears or is locked during the walk is skipped.
                    }
                }

                if (hasMore) break;
                Array.Sort(directories, StringComparer.OrdinalIgnoreCase);
                for (int i = directories.Length - 1; i >= 0; i--)
                {
                    string child = directories[i];
                    if (SkippedDirectories.Contains(Path.GetFileName(child))) continue;
                    try
                    {
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                    }
                    catch
                    {
                        continue;
                    }
                    if (ignores.IsIgnored(child, isDirectory: true)) continue;
                    pending.Push((child, ignores.Clone().WithFile(Path.Combine(child, ".gitignore"))));
                }
            }

            string output;
            if (matches.Count == 0)
            {
                output = offset > 0
                    ? $"No matches for \"{query}\" at offset {offset} (after {seenMatches} matching line(s))."
                    : $"No matches for \"{query}\".";
            }
            else
            {
                output = string.Join(Environment.NewLine, matches);
                int first = offset + 1;
                int last = offset + matches.Count;
                if (hasMore)
                {
                    output += Environment.NewLine
                        + $"[showing matches {first}-{last}; more matches exist. "
                        + $"Pass offset={offset + matches.Count} to continue.]";
                }
                else if (offset > 0)
                {
                    output += Environment.NewLine
                        + $"[showing matches {first}-{last}; end of results]";
                }
            }
            if (timedOut)
            {
                output += Environment.NewLine
                    + "One or more files exceeded the regular expression time limit and were skipped.";
            }
            return output;
        }
        catch (Exception ex)
        {
            return $"Error searching files: {ex.Message}";
        }
    }

    private static bool LineMatches(string line, string query, Regex? pattern, bool caseSensitive) =>
        pattern is not null
            ? pattern.IsMatch(line)
            : line.Contains(
                query,
                caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static bool IncludeMatches(string include, string searchRoot, string file)
    {
        if (string.IsNullOrWhiteSpace(include) || include == "*") return true;

        if (include.Contains('/') || include.Contains('\\'))
        {
            string relative = Path.GetRelativePath(searchRoot, file).Replace('\\', '/');
            return SearchGlob.IsMatch(include, relative, pathAware: true);
        }

        return SearchGlob.IsMatch(include, Path.GetFileName(file));
    }

    private static async Task<bool> IsBinaryAsync(string file)
    {
        try
        {
            await using var stream = new FileStream(
                file,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] buffer = new byte[8192];
            int read = await stream.ReadAsync(buffer);
            return buffer.AsSpan(0, read).IndexOf((byte)0) >= 0;
        }
        catch
        {
            return true;
        }
    }

    [ToolDesc("Writes UTF-8 text to a file inside the project, creating parents and overwriting the file.")]
    public async Task<string> WriteFile(
        [ToolDesc("Relative path to the file.")] string relativePath,
        [ToolDesc("Text to write.")] string content)
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(WriteFile), WorkToolCategory.Write, relativePath))
                return Denied(nameof(WriteFile), relativePath);

            string? directory = Path.GetDirectoryName(path);
            if (directory is not null) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, content ?? "");
            return $"Wrote {relativePath}.";
        }
        catch (Exception ex)
        {
            return $"Error writing file: {ex.Message}";
        }
    }

    [ToolDesc("Appends UTF-8 text to a file inside the project, creating it when missing.")]
    public async Task<string> AppendToFile(
        [ToolDesc("Relative path to the file.")] string relativePath,
        [ToolDesc("Text to append.")] string content)
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(AppendToFile), WorkToolCategory.Write, relativePath))
                return Denied(nameof(AppendToFile), relativePath);

            string? directory = Path.GetDirectoryName(path);
            if (directory is not null) Directory.CreateDirectory(directory);
            await File.AppendAllTextAsync(path, content ?? "");
            return $"Appended to {relativePath}.";
        }
        catch (Exception ex)
        {
            return $"Error appending to file: {ex.Message}";
        }
    }

    [ToolDesc("Replaces an exact piece of text in a file. Use it to insert, replace or remove a section without rewriting the whole file. The old text must match exactly and appear once unless replaceAll is true.")]
    public async Task<string> EditFile(
        [ToolDesc("Relative path to the file.")] string relativePath,
        [ToolDesc("The exact text to replace. Include surrounding context so it appears once.")] string oldText,
        [ToolDesc("The replacement text. Use an empty string to remove the section.")] string newText,
        [ToolDesc("Replace every occurrence instead of failing when the text appears more than once.")] bool replaceAll = false)
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(EditFile), WorkToolCategory.Write, relativePath))
                return Denied(nameof(EditFile), relativePath);
            if (!File.Exists(path)) return $"File not found: {relativePath}";
            if (string.IsNullOrEmpty(oldText)) return "The old text is required.";

            if (new FileInfo(path).Length > 2 * 1024 * 1024)
                return $"File is larger than 2 MB: {relativePath}";

            string content = await File.ReadAllTextAsync(path);

            // A Windows file usually has CRLF while a model emits LF. Matching the
            // snippet as written would fail on every multi-line edit, so align the
            // snippet and the replacement with the file once.
            bool crlf = content.Contains("\r\n", StringComparison.Ordinal);
            string match = crlf ? ToCrlf(oldText) : oldText;
            string replacement = crlf ? ToCrlf(newText ?? "") : newText ?? "";

            int count = CountOccurrences(content, match);
            if (count == 0)
            {
                var message = new StringBuilder(
                    $"The old text was not found in {relativePath} (match count: 0). "
                    + "Read the file and copy the exact text, including indentation and line breaks.");
                IReadOnlyList<string> hints = FindNearLines(content, match);
                if (hints.Count > 0)
                {
                    message.Append("\nNearest lines in the file:");
                    foreach (string hint in hints)
                        message.Append("\n  ").Append(hint);
                }
                return message.ToString();
            }
            if (count > 1 && !replaceAll)
            {
                IReadOnlyList<int> lines = FindOccurrenceLines(content, match, maxLines: 8);
                string where = lines.Count > 0
                    ? $" (first lines: {string.Join(", ", lines)}"
                      + (count > lines.Count ? ", ..." : "") + ")"
                    : "";
                return $"The old text appears {count} times in {relativePath}{where}. Include more "
                       + "surrounding context, or set replaceAll to change every occurrence.";
            }

            int firstIndex = content.IndexOf(match, StringComparison.Ordinal);
            string updated = replaceAll
                ? content.Replace(match, replacement, StringComparison.Ordinal)
                : ReplaceFirst(content, match, replacement);

            await File.WriteAllTextAsync(path, updated);
            string summary = count == 1
                ? $"Edited {relativePath}."
                : $"Edited {relativePath} ({count} replacements).";
            string diff = BuildDiff(match, replacement, LineNumberAt(content, firstIndex));
            return $"{summary}\nMatch count: {count}.\nDiff:\n{diff}";
        }
        catch (Exception ex)
        {
            return $"Error editing file: {ex.Message}";
        }
    }

    private static string ToCrlf(string text) =>
        text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        if (index < 0) return text;
        return string.Concat(
            text.AsSpan(0, index),
            newValue,
            text.AsSpan(index + oldValue.Length));
    }

    private static int LineNumberAt(string content, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < content.Length; i++)
        {
            if (content[i] == '\n') line++;
        }
        return line;
    }

    private static IReadOnlyList<int> FindOccurrenceLines(string content, string value, int maxLines)
    {
        var lines = new List<int>();
        int index = 0;
        while (lines.Count < maxLines
            && (index = content.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            lines.Add(LineNumberAt(content, index));
            index += Math.Max(1, value.Length);
        }
        return lines;
    }

    private static IReadOnlyList<string> FindNearLines(string content, string wanted)
    {
        string[] wantedLines = wanted
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        if (wantedLines.Length == 0) return [];

        var probes = wantedLines
            .OrderByDescending(line => line.Length)
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .ToArray();
        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        var hints = new List<string>();
        foreach (string probe in probes)
        {
            for (int i = 0; i < lines.Length && hints.Count < 3; i++)
            {
                string actual = lines[i].Trim();
                bool near = actual.Equals(probe, StringComparison.OrdinalIgnoreCase)
                    || (probe.Length >= 8 && actual.Contains(probe, StringComparison.OrdinalIgnoreCase))
                    || (actual.Length >= 8 && probe.Contains(actual, StringComparison.OrdinalIgnoreCase));
                if (!near) continue;
                string hint = $"{i + 1}: {ClipLine(lines[i], 180)}";
                if (!hints.Contains(hint, StringComparer.Ordinal)) hints.Add(hint);
            }
            if (hints.Count > 0) break;
        }
        return hints;
    }

    private static string BuildDiff(string oldText, string newText, int startLine)
    {
        string[] oldLines = DiffLines(oldText);
        string[] newLines = DiffLines(newText);
        var text = new StringBuilder();
        text.Append($"@@ -{startLine},{oldLines.Length} +{startLine},{newLines.Length} @@\n");

        const int MaxPerSide = 40;
        bool truncated = false;
        foreach (string line in oldLines.Take(MaxPerSide))
            text.Append('-').Append(ClipLine(line, 240)).Append('\n');
        if (oldLines.Length > MaxPerSide) truncated = true;
        foreach (string line in newLines.Take(MaxPerSide))
            text.Append('+').Append(ClipLine(line, 240)).Append('\n');
        if (newLines.Length > MaxPerSide) truncated = true;
        if (truncated) text.Append("[diff truncated]\n");
        return text.ToString().TrimEnd();
    }

    private static string[] DiffLines(string text)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.Length == 0) return [];
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized.Split('\n');
    }

    private static string ClipLine(string line, int max) =>
        line.Length <= max ? line : line[..max] + "...";

    [ToolDesc("Creates an empty file inside the project, creating parent directories when needed.")]
    public async Task<string> CreateFile(
        [ToolDesc("Relative path to the file.")] string relativePath)
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(CreateFile), WorkToolCategory.Write, relativePath))
                return Denied(nameof(CreateFile), relativePath);

            string? directory = Path.GetDirectoryName(path);
            if (directory is not null) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, "");
            return $"Created {relativePath}.";
        }
        catch (Exception ex)
        {
            return $"Error creating file: {ex.Message}";
        }
    }

    [ToolDesc("Deletes a file inside the project. This cannot be undone.")]
    public async Task<string> DeleteFile(
        [ToolDesc("Relative path to the file.")] string relativePath)
    {
        try
        {
            string path = ResolvePath(relativePath);
            if (!await AllowedAsync(nameof(DeleteFile), WorkToolCategory.Delete, relativePath))
                return Denied(nameof(DeleteFile), relativePath);
            if (!File.Exists(path)) return $"File not found: {relativePath}";

            File.Delete(path);
            return $"Deleted {relativePath}.";
        }
        catch (Exception ex)
        {
            return $"Error deleting file: {ex.Message}";
        }
    }

    private async Task<bool> AllowedAsync(string tool, WorkToolCategory category, string path)
    {
        if (permission is null) return false;
        string fullPath = Path.IsPathRooted(path) ? Path.GetFullPath(path) : ResolvePath(path);
        return await permission(new WorkToolAccess(tool, category, fullPath));
    }

    private static string Denied(string tool, string path) =>
        $"Permission denied: {tool} may not access '{path}' with the current project permission.";

    private string ResolvePath(string relativePath)
    {
        string candidate = string.IsNullOrWhiteSpace(relativePath) ? "." : relativePath.Trim();
        string fullPath = Path.GetFullPath(Path.Combine(_root, candidate));

        bool inside = _roots.Any(root => IsUnderRoot(fullPath, root));
        if (!inside)
            throw new UnauthorizedAccessException($"Path '{relativePath}' is outside the allowed project locations.");
        return fullPath;
    }

    private static bool IsUnderRoot(string fullPath, string root)
    {
        if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (char separator in Separators)
        {
            if (fullPath.StartsWith(root + separator, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
    private static string NormalizeRoot(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        string full = Path.GetFullPath(root);
        string pathRoot = Path.GetPathRoot(full) ?? "";
        return string.Equals(full, pathRoot, StringComparison.OrdinalIgnoreCase)
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}




