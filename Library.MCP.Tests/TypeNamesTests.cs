using Library.MCP.Indexing;

namespace Library.MCP.Tests;

public class TypeNamesTests
{
    [Theory]
    [InlineData("BaseClass", "BaseClass")]
    [InlineData("  Labman.Merlin.BaseClass  ", "Labman.Merlin.BaseClass")]
    [InlineData("global::System.Collections.Generic.List<int>", "System.Collections.Generic.List")]
    [InlineData("IEnumerable<T>", "IEnumerable")]
    [InlineData("System.Collections.Generic.List`1", "System.Collections.Generic.List")]
    [InlineData("string", "System.String")]
    [InlineData("int?", "System.Int32")]
    [InlineData("byte[]", "System.Byte")]
    [InlineData("global::Library.Outer<List<int>>.Inner<Value>", "Library.Outer.Inner")]
    [InlineData("Library.Outer`1+Inner`2", "Library.Outer.Inner")]
    public void Normalize_ReturnsTheLookupName(string input, string expected)
    {
        Assert.Equal(expected, TypeNames.Normalize(input));
    }

    [Theory]
    [InlineData("System.Collections.Generic.IEnumerable", "IEnumerable")]
    [InlineData("Widget", "Widget")]
    public void LastSegment_ReturnsTheTextAfterTheLastDot(string input, string expected)
    {
        Assert.Equal(expected, TypeNames.LastSegment(input));
    }
}
