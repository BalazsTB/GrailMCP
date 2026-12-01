using Library.MCP.DataModels;
using Library.MCP.Indexing;

namespace Library.MCP.Tests;

public class XamlExtractorTests
{
    private const string Namespaces = """
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        """;
    private static readonly XamlFile File = new("physical.xaml", "Themes/Basic.xaml");

    [Fact]
    public void ExplicitAndImplicitEntriesKeepTheirDictionaryAndSkipNestedScopes()
    {
        var xml = $$"""
            <ResourceDictionary {{Namespaces}} xmlns:vm="clr-namespace:Models">
              <Style TargetType="Button"/>
              <Style x:Key="Accent/#" TargetType="Button"/>
              <DataTemplate DataType="{x:Type vm:Customer}"><Grid/></DataTemplate>
              <DataTemplate DataType="vm:Customer" x:Key="CustomerCard"/>
              <SolidColorBrush x:Key="Ink" Color="Black"/>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary><Style TargetType="TextBox"/></ResourceDictionary>
              </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """;
        var entries = XamlExtractor.Extract("ThemeKit", File, xml);
        var dictionary = Assert.Single(entries, e => e.Kind == "ResourceDictionary");
        Assert.Equal(6, entries.Count);
        Assert.Equal("xaml:ThemeKit/Themes/Basic.xaml#dictionary", dictionary.Id);
        Assert.All(entries.Where(e => e != dictionary), entry =>
        {
            var details = Assert.IsType<XamlDetails>(entry.Details);
            Assert.Equal(dictionary.Id, details.DictionaryId);
            Assert.Equal("/ThemeKit;component/Themes/Basic.xaml", details.MergeUri);
        });
        Assert.EndsWith("#key=Accent%2F%23", Assert.Single(entries, e => e.Name == "Accent/#").Id);
        Assert.EndsWith("#key=CustomerCard", Assert.Single(entries, e => e.Name == "CustomerCard").Id);
        Assert.Equal("Resource", Assert.Single(entries, e => e.Name == "Ink").Kind);
        Assert.Equal("DataTemplate", Assert.Single(entries, e => e.Name == "vm:Customer").Kind);
        Assert.All(entries, e => Assert.Same(((XamlDetails)dictionary.Details).Document, ((XamlDetails)e.Details).Document));
    }

    [Fact]
    public void ImplicitIdsSurviveRelocationReformattingAndNamespaceAliases()
    {
        const string before = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:v="clr-namespace:Models">
              <Style TargetType="v:Item"/><DataTemplate DataType="v:Item"/>
            </ResourceDictionary>
            """;
        const string after = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:m="clr-namespace:Models" xmlns:t="http://schemas.microsoft.com/winfx/2006/xaml">
              <DataTemplate DataType="{t:Type m:Item}"/>
              <Style TargetType="{t:Type m:Item}"/>
            </ResourceDictionary>
            """;
        var first = XamlExtractor.Extract("UI Kit", new("old/path.xaml", @"Themes\An Example.xaml"), before);
        var second = XamlExtractor.Extract("UI Kit", new("new/path.xaml", "Themes/An Example.xaml"), after);
        Assert.Equal(first.Select(e => e.Id).Order(), second.Select(e => e.Id).Order());
        Assert.Equal(3, first.Select(e => e.Id).Distinct().Count());
        Assert.All(first, e => Assert.StartsWith("xaml:UI%20Kit/Themes/An%20Example.xaml#", e.Id));
        var otherNamespace = XamlExtractor.Extract("UI Kit", File, before.Replace("clr-namespace:Models", "clr-namespace:Other"));
        Assert.Contains("Other", Assert.Single(otherNamespace, e => e.Kind == "Style").Id);
    }

    [Fact]
    public void OnlyTheViewRootIsAddressableAndLocalResourcesStayInItsSource()
    {
        var xml = $"""
            <ui:DialogBase {Namespaces} xmlns:ui="clr-namespace:Views" x:Class="Library.ConfirmDialog">
                <UserControl.Resources><Style x:Key="Local" TargetType="Button"/></UserControl.Resources>
                <Grid><Button Grid.Row="1"/></Grid>
            </ui:DialogBase>
            """;
        var entry = Assert.Single(XamlExtractor.Extract("Lib", File, xml));
        Assert.Equal("View", entry.Kind);
        Assert.Equal("ConfirmDialog", entry.Name);
        Assert.Null(((XamlDetails)entry.Details).MergeUri);
        Assert.Empty(XamlExtractor.Extract("Lib", File, xml.Replace("x:Class=", "x:ClassModifier='internal' x:Class=")));
        Assert.Empty(XamlExtractor.Extract("Lib", File, $"<Grid {Namespaces}/>"));
    }

    [Fact]
    public void ExactSpansHandleSameLineSiblingsQuotedAnglesAndMultilineTags()
    {
        const string first = "<Style x:Key='A' TargetType='Button'><Setter Property='Tag' Value='a/>b'/></Style>";
        const string second = "<Style x:Key='B'\r\n TargetType='Button'  />";
        var xml = $"<ResourceDictionary {Namespaces}>\r{first}{second}</ResourceDictionary>";
        var entries = XamlExtractor.Extract("Kit", File, xml);
        foreach (var (name, source, endLine) in new[] { ("A", first, 2), ("B", second, 3) })
        {
            var entry = Assert.Single(entries, e => e.Name == name);
            var xaml = (XamlDetails)entry.Details;
            Assert.Equal(source, xaml.Document.Text[xaml.StartOffset..xaml.EndOffset]);
            Assert.Equal(new SourceSpan(File.FilePath, 2, endLine), entry.SourceSpan);
        }
    }
}
