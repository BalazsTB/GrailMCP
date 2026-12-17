using Grail.MCP.Indexing.CSharp;

namespace Grail.MCP.Tests;

public class TypeNamesTests
{
    [Theory]
    [InlineData("BaseClass", "BaseClass")]
    [InlineData("  Example.Library.BaseClass  ", "Example.Library.BaseClass")]
    [InlineData("global::System.Collections.Generic.List<int>", "System.Collections.Generic.List")]
    [InlineData("IEnumerable<T>", "IEnumerable")]
    [InlineData("System.Collections.Generic.List`1", "System.Collections.Generic.List")]
    [InlineData("string", "System.String")]
    [InlineData("int?", "System.Int32")]
    [InlineData("byte[]", "System.Byte")]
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
