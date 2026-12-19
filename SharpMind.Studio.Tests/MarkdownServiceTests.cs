using SharpMind.Studio.Services;
using Xunit;

namespace SharpMind.Studio.Tests;

public sealed class MarkdownServiceTests
{
    private readonly MarkdownService _markdown = new();

    [Fact]
    public void PlanTable_RendersAsAnHtmlTable()
    {
        string html = _markdown.ToHtml(
            "| # | Unit | Deliverables |\n"
            + "|---|---|---|\n"
            + "| 1 | **Ideation** | Concept shortlist |\n"
            + "| 2 | **Design** | GDD |");

        Assert.Contains("<table", html);
        Assert.Contains("<th>Unit</th>", html);
        Assert.Contains("<strong>Ideation</strong>", html);
        Assert.Contains("<td>GDD</td>", html);
    }

    [Fact]
    public void RawHtmlAndUnsafeLinks_AreNeutralised()
    {
        string html = _markdown.ToHtml(
            "Hello <script>alert(1)</script>\n\n[bad](javascript:alert(1))");

        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("javascript:", html);
    }
}
