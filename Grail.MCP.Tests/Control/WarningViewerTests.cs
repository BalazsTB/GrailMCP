using Grail.MCP.Control;
using Grail.MCP.Dashboard.Control;
using Grail.MCP.Hosting;
using Grail.MCP.Indexing.Refresh;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Testing;

namespace Grail.MCP.Tests.Control;

/// <summary>
/// Covers the owner-only diagnostic channel and the keyboard-driven warning viewer.
/// </summary>
[Collection("HTTP server")]
public sealed class WarningViewerTests
{
    /// <summary>
    /// A live server reports source diagnostics and multiple pages of invalid notes, then forgets repaired inputs.
    /// </summary>
    [Fact]
    public async Task LiveWarningsFollowThePublishedRevision()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var root = Directory.CreateTempSubdirectory("grail-warnings-");
        try
        {
            var project = Path.Combine(root.FullName, "Warnings.csproj");
            var source = Path.Combine(root.FullName, "Driver.cs");
            var notes = root.CreateSubdirectory("docs");
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(source, """
                public class Device { public void Run() {} }
                public class Driver : Device { public void Run() {} }
                public class Broken : MissingBase {}
                """);
            for (var i = 0; i <= WarningPage.Size; i++)
                File.WriteAllText(Path.Combine(notes.FullName, $"manual-{i}.md"), "---\ngrail: true\nkind: General\n---\n");
            var name = $"Grail.Tests.{Guid.NewGuid():N}";
            var channel = new ControlChannel(name);
            await using var app = LocalServer.Create(project, 0, name, notes.FullName);
            await app.StartAsync(token);
            try
            {
                var provider = app.Services.GetRequiredService<IIndexSource>();
                var snapshot = await provider.GetSnapshotAsync(token);
                var first = await channel.ReadWarningsAsync(0, token);
                Assert.NotNull(first);
                Assert.Equal(snapshot.Revision, first.Revision);
                Assert.Equal(provider.Status.WarningCount + provider.Status.ErrorCount, first.Total);
                Assert.Equal(WarningPage.Size, first.Items.Length);
                var second = await channel.ReadWarningsAsync(WarningPage.Size, token);
                Assert.NotNull(second);
                Assert.Equal(WarningPage.Size, second.Offset);
                var issues = first.Items.Concat(second.Items).ToArray();
                var error = Assert.Single(issues, i => i.Code == "CS0246");
                Assert.True(error.IsError);
                Assert.Equal(source, error.File);
                Assert.Equal(3, error.Line);
                Assert.True(error.Column > 0);
                Assert.Contains(issues, i => i.Code == "CS0108" && !i.IsError);
                Assert.Equal(WarningPage.Size + 1, issues.Count(i => i.Source == "Documentation"));
                Assert.Contains(issues, i => i.File!.EndsWith("manual-8.md") && i.Suggestion!.Contains("title:"));

                using var initial = new TestConsole().Interactive().SupportsAnsi(true).SupportsUnicode(false);
                initial.Input.PushKey(ConsoleKey.Escape);
                await WarningViewer.ShowAsync(channel, initial, token);
                Assert.Contains("Details", initial.Output);
                Assert.Contains("1 of ", initial.Output);
                Assert.Contains("Up/Down", initial.Output);
                Assert.Contains("PgUp/PgDn", initial.Output);

                using var console = new TestConsole().Interactive();
                console.Input.PushKey(ConsoleKey.End);
                console.Input.PushKey(ConsoleKey.Home);
                console.Input.PushKey(ConsoleKey.R);
                console.Input.PushKey(ConsoleKey.Escape);
                await WarningViewer.ShowAsync(channel, console, token);
                await WarningViewer.PrintAsync(channel, console, token);
                Assert.Contains("manual-8.md", console.Output);
                Assert.Contains("Missing title.", console.Output);
                Assert.Contains("CS0246", console.Output);
                Assert.False((await channel.RequestAsync(Guid.Empty, token))!.Stopping);

                File.WriteAllText(Path.Combine(notes.FullName, "manual-8.md"),
                    "---\ngrail: true\nkind: General\ntitle: Repaired\n---\n");
                while (provider.Status.Revision == snapshot.Revision) await Task.Delay(40, token);
                var updated = await channel.ReadWarningsAsync(WarningPage.Size, token);
                Assert.NotNull(updated);
                Assert.NotEqual(first.Revision, updated.Revision);
                Assert.Equal(first.Total - 1, updated.Total);
                Assert.DoesNotContain(updated.Items, i => i.File!.EndsWith("manual-8.md"));
                Assert.Equal(0, (await channel.ReadWarningsAsync(10000, token))!.Offset);
            }
            finally { await app.StopAsync(CancellationToken.None); }
        }
        finally { root.Delete(true); }
    }

    /// <summary>
    /// Navigation clamps at both ends, including a partial final page.
    /// </summary>
    [Fact]
    public void NavigationAndEmptyStatesAreExplicit()
    {
        var page = new WarningPage("sample:1", IndexState.Ready, 8, 11, [], null);
        Assert.Equal(7, WarningViewer.Destination(page, 0, ConsoleKey.UpArrow));
        Assert.Equal(10, WarningViewer.Destination(page, 2, ConsoleKey.DownArrow));
        Assert.Equal(10, WarningViewer.Destination(page, 0, ConsoleKey.PageDown));
        Assert.Equal(0, WarningViewer.Destination(page, 0, ConsoleKey.PageUp));
        using var console = new TestConsole();
        console.Write(WarningViewer.Render(page with { Offset = 0, Total = 0 }, 0, 80));
        Assert.Contains("No warnings or errors", console.Output);
        Assert.DoesNotContain("PgUp/PgDn", console.Output);
        Assert.Contains("Refresh", console.Output);
        console.Write(WarningViewer.Render(new(null, IndexState.Failed, 0, 0, [], "failure [example]"), 0, 80));
        Assert.Contains("failure [example]", console.Output);
        Assert.Contains("No index has been published", console.Output);
    }

    /// <summary>
    /// A literal path and diagnostic cannot be interpreted as terminal markup.
    /// </summary>
    [Fact]
    public void DetailsDisplayLiteralFileNamesAndRemediation()
    {
        var issue = new IndexIssue("Documentation", "Missing [yellow] title.", "docs/[test].md",
            Suggestion: "Add title: Example.");
        using var console = new TestConsole();
        console.Write(WarningViewer.Render(new("sample:3", IndexState.Ready, 0, 1, [issue], null), 0, 80));
        Assert.Contains("docs/[test].md", console.Output);
        Assert.Contains("Missing [yellow] title.", console.Output);
        Assert.Contains("Add title: Example.", console.Output);
    }
}
