using Grail.MCP.Indexing.CSharp;

namespace Grail.MCP.Tests;

public class DocumentationTextTests
{
    [Fact]
    public void GetSummary_ReturnsCollapsedSummaryText()
    {
        const string xml = """
            <member name="M:Ns.Batch">
              <summary>
                Splits a collection
                into batches.
              </summary>
              <remarks>Not part of the summary.</remarks>
            </member>
            """;

        Assert.Equal("Splits a collection into batches.", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSummary_ReplacesInlineReferencesWithNames()
    {
        const string xml =
            "<summary>Calls <see cref=\"M:Ns.Widget.Run(System.Int32)\"/> with <paramref name=\"count\"/>, " +
            "returns <see langword=\"null\"/> or <c>Items</c> of <see cref=\"T:System.Collections.Generic.List`1\"/>.</summary>";

        Assert.Equal("Calls Run with count, returns null or Items of List.", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSummary_UsesInnerTextOfSeeWithContent()
    {
        const string xml = "<summary>See <see href=\"https://example.com\">the manual</see>.</summary>";

        Assert.Equal("See the manual.", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSummary_StripsTagsFromMalformedXml()
    {
        Assert.Equal("Broken text", DocumentationText.GetSummary("<summary>Broken <b>text</summary>"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<member name=\"M:Ns.Run\"></member>")]
    public void GetSummary_ReturnsEmptyWhenThereIsNoSummary(string? xml)
    {
        Assert.Equal("", DocumentationText.GetSummary(xml));
    }

    [Fact]
    public void GetSearchText_CombinesSummaryRemarksParamsAndReturnsInLowercase()
    {
        const string xml =
            "<summary>Splits</summary><remarks>Bulk Database</remarks><param name=\"size\">Batch Size</param>" +
            "<returns>The Batches</returns><example>IGNORED</example>";

        Assert.Equal("splits bulk database batch size the batches", DocumentationText.GetSearchText(xml));
    }

    [Theory]
    [InlineData("M:Ns.Widget.Run(System.Int32)", "Run")]
    [InlineData("T:System.Collections.Generic.List`1", "List")]
    [InlineData("M:Ns.Widget.#ctor", "Widget")]
    [InlineData("P:Ns.Widget.Title", "Title")]
    [InlineData("Widget", "Widget")]
    public void CrefName_ReturnsTheSimpleName(string cref, string expected)
    {
        Assert.Equal(expected, DocumentationText.CrefName(cref));
    }
}
