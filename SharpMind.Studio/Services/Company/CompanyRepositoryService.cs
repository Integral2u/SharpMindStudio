using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using SharpMind.Studio.Core.Company;

namespace SharpMind.Studio.Services.Company;

/// <summary>The result of a connect or publish operation, with the updated settings.</summary>
public sealed record CompanyRepositoryResult(
    bool Ok,
    string Message,
    CompanyRepository Repository);

/// <summary>Publishes one run into the company repository. Faked in tests.</summary>
public interface ICompanyRepositoryPublisher
{
    Task<CompanyRepositoryResult> PublishAsync(
        CompanyStore store,
        CompanyDocument company,
        CompanyRun run,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Clones, updates and publishes a company's git repository. The working copy
/// lives at <c>&lt;company&gt;/Repository</c>, so the normal company file tools can
/// write into it with relative paths. Authentication is the machine's git
/// credentials (HTTPS credential manager or SSH agent); no token is stored in
/// the company document.
/// </summary>
public sealed partial class CompanyRepositoryService : ICompanyRepositoryPublisher
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public string WorkingCopy(CompanyStore store) => store.RepositoryPath;

    public async Task<CompanyRepositoryResult> ConnectAsync(
        CompanyStore store,
        CompanyRepository repository,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(repository);

        if (!repository.Enabled)
            return Fail(repository, "Enable the repository first.");
        if (!IsSafeUrl(repository.Url))
            return Fail(repository, "Enter an HTTPS, SSH or local git URL.");
        if (!IsValidBranch(repository.Branch))
            return Fail(repository, "Enter a valid branch name, or leave it blank for the default.");

        string path = store.RepositoryPath;
        string branch = repository.BranchOrDefault;
        GitResult result;

        if (Directory.Exists(Path.Combine(path, ".git")))
        {
            result = await GitAsync(
                path, ["fetch", "--prune", "origin"], cancellationToken).ConfigureAwait(false);
            if (result.Ok && branch.Length > 0)
            {
                result = await GitAsync(
                    path, ["checkout", branch], cancellationToken).ConfigureAwait(false);
            }
            if (result.Ok)
            {
                result = await GitAsync(
                    path,
                    branch.Length > 0
                        ? ["pull", "--ff-only", "origin", branch]
                        : ["pull", "--ff-only"],
                    cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            if (Directory.Exists(path)
                && Directory.EnumerateFileSystemEntries(path).Any())
            {
                return Fail(
                    repository,
                    "The repository folder exists but is not a git checkout. "
                    + "Move it away or clear it before connecting.");
            }

            result = branch.Length > 0
                ? await GitAsync(
                    store.Root,
                    [
                        "clone", "--branch", branch, "--single-branch",
                        repository.Url.Trim(), path,
                    ],
                    cancellationToken).ConfigureAwait(false)
                : await GitAsync(
                    store.Root,
                    ["clone", repository.Url.Trim(), path],
                    cancellationToken).ConfigureAwait(false);

            if (!result.Ok
                && branch.Length > 0
                && result.Output.Contains("Remote branch", StringComparison.OrdinalIgnoreCase))
            {
                // A brand-new empty remote has no branch yet. Clone it and create
                // the branch locally so the first publish can push it.
                TryDeleteDirectory(path);
                result = await GitAsync(
                    store.Root,
                    ["clone", repository.Url.Trim(), path],
                    cancellationToken).ConfigureAwait(false);
                if (result.Ok)
                {
                    result = await GitAsync(
                        path,
                        ["checkout", "-B", branch],
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (!result.Ok)
            return Fail(repository, result.Output);

        repository = repository with
        {
            LastConnectedUtc = DateTimeOffset.UtcNow,
            LastStatus = "Connected.",
        };
        return new CompanyRepositoryResult(true, "Repository connected.", repository);
    }

    public async Task<CompanyRepositoryResult> PublishAsync(
        CompanyStore store,
        CompanyDocument company,
        CompanyRun run,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(run);

        CompanyRepository repository = company.Repository;
        if (!repository.IsConfigured)
            return Fail(repository, "Add a repository URL and enable it first.");

        string path = store.RepositoryPath;
        if (!Directory.Exists(Path.Combine(path, ".git")))
        {
            CompanyRepositoryResult connected = await ConnectAsync(
                store, repository, cancellationToken).ConfigureAwait(false);
            if (!connected.Ok) return connected;
            repository = connected.Repository;
        }

        // Make sure the playable build and report are published even if the
        // units did not write them — but never impose a structure over work the
        // units already did.
        string branch = repository.BranchOrDefault;
        GitResult before = await GitAsync(path, ["status", "--porcelain"], cancellationToken)
            .ConfigureAwait(false);
        if (!before.Ok) return Fail(repository, before.Output);
        if (string.IsNullOrWhiteSpace(before.Output))
            StageRun(store, run, path);

        // Publishing always leaves the showcase consistent with the published
        // game: if the Showcase agent missed a card (or ran before the folder
        // existed), add/update it here before the commit is made.
        string folderName = DeliverableFolder(store, run);
        if (File.Exists(Path.Combine(path, "deliverables", folderName, "index.html")))
            UpdateShowcaseForGame(path, folderName);

        GitResult add = await GitAsync(path, ["add", "-A"], cancellationToken)
            .ConfigureAwait(false);
        if (!add.Ok) return Fail(repository, add.Output);

        GitResult status = await GitAsync(path, ["status", "--porcelain"], cancellationToken)
            .ConfigureAwait(false);
        if (!status.Ok) return Fail(repository, status.Output);
        if (string.IsNullOrWhiteSpace(status.Output))
        {
            repository = repository with { LastStatus = "Nothing new to publish." };
            return new CompanyRepositoryResult(true, repository.LastStatus, repository);
        }

        string message = $"Company cycle {run.Cycle}: {run.Directive}";
        GitResult commit = await GitAsync(
            path,
            [
                "-c", "user.name=SharpMind Company",
                "-c", "user.email=company@sharpmind.local",
                "commit", "-m", Truncate(message, 120),
            ],
            cancellationToken).ConfigureAwait(false);
        if (!commit.Ok) return Fail(repository, commit.Output);

        GitResult push = await GitAsync(
            path,
            branch.Length > 0
                ? ["push", "-u", "origin", branch]
                : ["push", "-u", "origin", "HEAD"],
            cancellationToken).ConfigureAwait(false);
        if (!push.Ok) return Fail(repository, push.Output);

        GitResult head = await GitAsync(
            path, ["rev-parse", "--short", "HEAD"], cancellationToken).ConfigureAwait(false);
        repository = repository with
        {
            LastPublishedUtc = DateTimeOffset.UtcNow,
            LastStatus = "Published.",
            LastCommit = head.Ok ? head.Output.Trim() : "",
        };
        return new CompanyRepositoryResult(true, "Published to the repository.", repository);
    }

    /// <summary>A stable folder name for the run, from the locked concept or directive.</summary>
    public static string Slug(CompanyRun run)    {
        ArgumentNullException.ThrowIfNull(run);
        string source = !string.IsNullOrWhiteSpace(run.LockedConcept)
            ? run.LockedConcept
            : run.Directive;
        string line = source
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "";
        line = Regex.Replace(line, @"^[#*\-\s]+", "");
        string slug = NonSlug().Replace(line.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > 48) slug = slug[..48].Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? $"game-cycle-{run.Cycle}" : slug;
    }

    /// <summary>The prototype's title when it has one, otherwise the run slug.</summary>
    public static string DeliverableName(CompanyStore store, CompanyRun run)
    {
        string? prototype = run.ArtifactPaths.FirstOrDefault(path =>
            path.EndsWith("prototype/index.html", StringComparison.OrdinalIgnoreCase));
        if (prototype is not null)
        {
            try
            {
                string full = CompanyArtifacts.Resolve(store, prototype);
                if (File.Exists(full))
                {
                    Match match = TitlePattern().Match(File.ReadAllText(full));
                    if (match.Success)
                    {
                        string title = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
                        string slug = NonSlug().Replace(title.ToLowerInvariant(), "-").Trim('-');
                        if (slug.Length > 0)
                        {
                            return slug.Length <= 48 ? slug : slug[..48].Trim('-');
                        }
                    }
                }
            }
            catch
            {
                // Fall back to the run slug.
            }
        }

        return Slug(run);
    }

    /// <summary>
    /// The published folder for a run. A post update stores the source folder so
    /// it replaces that game instead of creating a new cycle folder.
    /// </summary>
    public static string DeliverableFolder(CompanyStore store, CompanyRun run)
    {
        if (!string.IsNullOrWhiteSpace(run.DeliverableFolder))
            return run.DeliverableFolder!;

        string slug = DeliverableName(store, run);
        return run.Cycle <= 1 ? slug : $"{slug}-c{run.Cycle}";
    }

    public static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        string value = url.Trim();
        if (value.Contains('\n') || value.Contains('\r')) return false;
        if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("git@", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A local path is useful for a private server or a test repository.
        return Path.IsPathRooted(value);
    }

    public static bool IsValidBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch)) return true; // use the repository default
        string value = branch.Trim();
        if (value.Length > 120) return false;
        if (value.StartsWith('-') || value.EndsWith('/') || value.Contains(".."))
            return false;
        if (value.Contains("//") || value.Contains(' ') || value.Contains('\\'))
            return false;
        return BranchPattern().IsMatch(value);
    }

    private static void StageRun(
        CompanyStore store,
        CompanyRun run,
        string repositoryPath)
    {
        string? prototype = run.ArtifactPaths.FirstOrDefault(path =>
            path.EndsWith("prototype/index.html", StringComparison.OrdinalIgnoreCase));
        if (prototype is null) return;

        string source = CompanyArtifacts.Resolve(store, prototype);
        if (!File.Exists(source) || !IsHtmlFile(source)) return;

        string folder = "deliverables";
        // A post update reuses the source folder; a normal cycle gets its own.
        string folderName = DeliverableFolder(store, run);
        string targetDirectory = Path.Combine(repositoryPath, folder, folderName);
        Directory.CreateDirectory(targetDirectory);
        string targetIndex = Path.Combine(targetDirectory, "index.html");
        File.Copy(source, targetIndex, overwrite: true);

        string? report = run.ArtifactPaths.FirstOrDefault(path =>
            path.EndsWith("exec-report.md", StringComparison.OrdinalIgnoreCase));
        if (report is not null)
        {
            string reportPath = CompanyArtifacts.Resolve(store, report);
            if (File.Exists(reportPath))
            {
                File.Copy(
                    reportPath,
                    Path.Combine(targetDirectory, "REPORT.md"),
                    overwrite: true);
            }
        }

        UpdateReadmeLink(
            repositoryPath, folderName, ReadDisplayTitle(targetIndex, folderName));
    }

    /// <summary>
    /// Keep the public showcase and README in step with a published deliverable.
    /// Agent-authored showcase edits are preserved; any missing cabinet card is
    /// added with the game's own title and the counters are corrected. This is
    /// the deterministic safety net behind "publish" so a game cannot be
    /// committed without appearing on the landing page.
    /// </summary>
    private static void UpdateShowcaseForGame(string repositoryPath, string folderName)
    {
        string gameIndex = Path.Combine(repositoryPath, "deliverables", folderName, "index.html");
        if (!File.Exists(gameIndex)) return;
        string title = ReadDisplayTitle(gameIndex, folderName);
        UpdateReadmeLink(repositoryPath, folderName, title);

        string showcasePath = Path.Combine(repositoryPath, "index.html");
        if (!File.Exists(showcasePath)) return;
        string html = File.ReadAllText(showcasePath);
        Match sectionMatch = Regex.Match(
            html,
            @"<section\b[^>]*\bid\s*=\s*[""']games[""'][^>]*>.*?</section>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!sectionMatch.Success) return;

        string section = sectionMatch.Value;
        string href = $"deliverables/{folderName}/index.html";
        string encodedTitle = WebUtility.HtmlEncode(title);
        string encodedHref = WebUtility.HtmlEncode(href);
        string encodedUpper = WebUtility.HtmlEncode(title.ToUpperInvariant());

        MatchCollection articles = Regex.Matches(
            section,
            @"<article\b[^>]*class\s*=\s*[""'][^""']*\bcabinet\b[^""']*[""'][^>]*>.*?</article>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        Match? existing = null;
        foreach (Match article in articles)
        {
            if (article.Value.Contains(href, StringComparison.OrdinalIgnoreCase))
            {
                existing = article;
                break;
            }
        }

        if (existing is not null)
        {
            string updated = Regex.Replace(
                existing.Value,
                @"(<h3\b[^>]*>).*?(</h3>)",
                m => m.Groups[1].Value + encodedTitle + m.Groups[2].Value,
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            updated = Regex.Replace(
                updated,
                @"(<span\b[^>]*class\s*=\s*[""']screen-title[""'][^>]*>).*?(</span>)",
                m => m.Groups[1].Value + encodedUpper + m.Groups[2].Value,
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            section = section.Remove(existing.Index, existing.Length).Insert(existing.Index, updated);
        }
        else
        {
            int next = articles.Count + 1;
            string card = "\n\n      <article class=\"cabinet auto-cabinet\">\n"
                + "        <div class=\"cab-top\">\n"
                + $"          <span class=\"cab-no\">{next:00}</span>\n"
                + $"          <h3>{encodedTitle}</h3>\n"
                + "          <span class=\"cab-badge\">playable build</span>\n"
                + "        </div>\n"
                + "        <div class=\"screen\" aria-hidden=\"true\">\n"
                + $"          <span class=\"screen-title\">{encodedUpper}</span>\n"
                + "          <span class=\"screen-sub\">Single-file arcade game</span>\n"
                + "          <span class=\"scan\"></span>\n"
                + "        </div>\n"
                + $"        <p class=\"hook\">{encodedTitle} is published and ready to play.</p>\n"
                + "        <ul class=\"tags\">\n"
                + "          <li>Arcade</li>\n"
                + "          <li>Single-file</li>\n"
                + "          <li>Browser</li>\n"
                + "        </ul>\n"
                + "        <div class=\"cab-actions\">\n"
                + $"          <a class=\"btn play\" href=\"{encodedHref}\">Play</a>\n"
                + "        </div>\n"
                + "      </article>";
            int insertAt = section.LastIndexOf("</article>", StringComparison.OrdinalIgnoreCase);
            if (insertAt >= 0)
            {
                insertAt += "</article>".Length;
                section = section.Insert(insertAt, card);
            }
            else
            {
                Match grid = Regex.Match(
                    section,
                    @"<div\b[^>]*class\s*=\s*[""'][^""']*\bgrid\b[^""']*[""'][^>]*>",
                    RegexOptions.IgnoreCase);
                if (!grid.Success) return;
                section = section.Insert(grid.Index + grid.Length, card);
            }
        }

        int count = Regex.Matches(
            section,
            @"<article\b[^>]*class\s*=\s*[""'][^""']*\bcabinet\b[^""']*[""']",
            RegexOptions.IgnoreCase).Count;
        string twoDigits = count.ToString("00");
        string machines = count == 1 ? "1 machine" : $"{count} machines";
        section = Regex.Replace(
            section,
            @"(<span\b[^>]*class\s*=\s*[""']section-note[""'][^>]*>)(.*?)(</span>)",
            m =>
            {
                string inner = m.Groups[2].Value;
                return Regex.IsMatch(inner, @"\bmachines?\b", RegexOptions.IgnoreCase)
                    ? m.Groups[1].Value
                      + Regex.Replace(
                          inner,
                          @"\b\d+\s+machines?\b",
                          machines,
                          RegexOptions.IgnoreCase)
                      + m.Groups[3].Value
                    : m.Value;
            },
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        html = html.Remove(sectionMatch.Index, sectionMatch.Length)
            .Insert(sectionMatch.Index, section);
        html = Regex.Replace(
            html,
            @"(<b>)\d{1,3}(</b>\s*games\s*</span>)",
            m => m.Groups[1].Value + twoDigits + m.Groups[2].Value,
            RegexOptions.IgnoreCase);
        html = Regex.Replace(
            html,
            @"(<b>)\d{1,3}(</b>\s*cycles\s*</span>)",
            m => m.Groups[1].Value + twoDigits + m.Groups[2].Value,
            RegexOptions.IgnoreCase);
        File.WriteAllText(showcasePath, html);
    }

    private static void UpdateReadmeLink(string repositoryPath, string folderName, string title)
    {
        string readmePath = Path.Combine(repositoryPath, "README.md");
        string href = $"deliverables/{folderName}/index.html";
        string linkText = Regex.Replace(title ?? "", @"[\r\n]+", " ").Replace("]", "\\]").Trim();
        if (linkText.Length == 0) linkText = folderName;
        string readme = File.Exists(readmePath)
            ? File.ReadAllText(readmePath)
            : "# Deliverables\n\nPublished by this SharpMind company.\n";
        string pattern = @"(?m)^-\s*\[[^\]]*\]\(" + Regex.Escape(href) + @"\)\s*$";
        string replacement = $"- [{linkText}]({href})";
        string updated = Regex.IsMatch(readme, pattern, RegexOptions.IgnoreCase)
            ? Regex.Replace(readme, pattern, replacement, RegexOptions.IgnoreCase)
            : readme.TrimEnd() + $"\n\n{replacement}\n";
        if (!string.Equals(readme, updated, StringComparison.Ordinal))
            File.WriteAllText(readmePath, updated);
    }

    private static string ReadDisplayTitle(string indexPath, string fallback)
    {
        try
        {
            if (!File.Exists(indexPath)) return fallback;
            Match match = Regex.Match(
                File.ReadAllText(indexPath),
                @"<title[^>]*>(.*?)</title>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!match.Success) return fallback;
            string value = Regex.Replace(
                WebUtility.HtmlDecode(match.Groups[1].Value), @"\s+", " ").Trim();
            if (value.Length == 0) return fallback;
            int cut = value.IndexOf(" - ", StringComparison.Ordinal);
            if (cut < 0) cut = value.IndexOf(" | ", StringComparison.Ordinal);
            if (cut < 0) cut = value.IndexOf(" — ", StringComparison.Ordinal);
            if (cut < 0) cut = value.IndexOf(" – ", StringComparison.Ordinal);
            if (cut > 0) value = value[..cut].Trim();
            return value.Length == 0 ? fallback : value;
        }
        catch
        {
            return fallback;
        }
    }

    private static bool IsHtmlFile(string path)
    {
        try
        {
            string text = File.ReadAllText(path);
            return text.Contains("<html", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase)
                || text.Contains("<canvas", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<GitResult> GitAsync(
        string workingDirectory,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        // Never block the UI on an interactive git or credential-manager prompt.
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GCM_INTERACTIVE"] = "never";

        try
        {
            using Process? process = Process.Start(startInfo);
            if (process is null) return new GitResult(false, "git could not start.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeout.CancelAfter(Timeout);
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new GitResult(false, "git timed out.");
            }

            string output = ((await stdout.ConfigureAwait(false))
                + "\n"
                + (await stderr.ConfigureAwait(false))).Trim();
            if (output.Length > 4000)
                output = output[..4000] + "\n[truncated]";
            return new GitResult(process.ExitCode == 0, output);
        }
        catch (Win32Exception ex)
        {
            return new GitResult(
                false,
                "git is not installed or not on PATH. Install Git for Windows and try again. "
                + ex.Message);
        }
    }

    private static CompanyRepositoryResult Fail(CompanyRepository repository, string message)
    {
        string status = Truncate(message, 800);
        return new CompanyRepositoryResult(
            false, status, repository with { LastStatus = status });
    }

    private static string Truncate(string text, int max)
    {
        string value = (text ?? "").Trim();
        return value.Length <= max ? value : value[..max].TrimEnd() + "…";
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // A locked file leaves the checkout in place; the next attempt reports it.
        }
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    [GeneratedRegex(@"^[A-Za-z0-9._/-]+$")]
    private static partial Regex BranchPattern();

    [GeneratedRegex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitlePattern();

    private sealed record GitResult(bool Ok, string Output);
}
