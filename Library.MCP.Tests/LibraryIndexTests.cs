using Library.MCP.DataModels;
using Library.MCP.Indexing;

namespace Library.MCP.Tests;

public class LibraryIndexTests
{
    private static readonly LibrarySymbol BaseForm = TestSymbols.Type("Lib.Ui.BaseForm") with
    {
        BaseTypes = ["System.Object"],
        Interfaces = ["System.IDisposable"],
    };

    private static readonly LibrarySymbol MainForm = TestSymbols.Type("Lib.Ui.MainForm") with
    {
        BaseTypes = ["Lib.Ui.BaseForm", "System.Object"],
        Interfaces = ["System.IDisposable"],
    };

    private static readonly LibrarySymbol UiItem = TestSymbols.Type("Lib.Ui.Item");
    private static readonly LibrarySymbol DataItem = TestSymbols.Type("Lib.Data.Item");
    private static readonly LibrarySymbol Repository = TestSymbols.Type("Lib.IRepository", LibrarySymbolKinds.Interface);

    private static readonly LibrarySymbol UserRepository = TestSymbols.Type("Lib.IUserRepository", LibrarySymbolKinds.Interface) with
    {
        Interfaces = ["Lib.IRepository"],
    };

    private static readonly LibrarySymbol Extensions = TestSymbols.Type("Lib.Extensions") with { IsStatic = true };

    private static readonly LibraryIndex Index = new(
    [
        BaseForm,
        TestSymbols.Member(BaseForm, "BaseForm", LibrarySymbolKinds.Constructor),
        TestSymbols.Member(BaseForm, "Close"),
        TestSymbols.Member(BaseForm, "OnLoad") with { IsVirtual = true },
        TestSymbols.Member(BaseForm, "Title", LibrarySymbolKinds.Property),
        MainForm,
        TestSymbols.Member(MainForm, "MainForm", LibrarySymbolKinds.Constructor),
        TestSymbols.Member(MainForm, "OnLoad") with { IsOverride = true },
        TestSymbols.Member(MainForm, "Run", parameters: "(System.Int32)"),
        UiItem,
        DataItem,
        Repository,
        TestSymbols.Member(Repository, "Save"),
        UserRepository,
        TestSymbols.Member(UserRepository, "Find"),
        Extensions,
        Extension("Activate", "Lib.Ui.MainForm"),
        Extension("Refresh", "Lib.Ui.BaseForm"),
        Extension("Dump", "System.Object"),
        Extension("SafeDispose", "System.IDisposable"),
        Extension("Batch", "System.Collections.Generic.IEnumerable"),
        Extension("Truncate", "System.String"),
        TestSymbols.Member(Extensions, "Clone", parameters: "``1(``0)") with { IsExtension = true, IsGenericReceiver = true },
    ]);

    private static LibrarySymbol Extension(string name, string receiverTypeKey) =>
        TestSymbols.Member(Extensions, name, parameters: $"({receiverTypeKey})") with
        {
            IsStatic = true,
            IsExtension = true,
            ReceiverTypeKey = receiverTypeKey,
        };

    private static string[] Names(IEnumerable<LibrarySymbol> symbols) => symbols.Select(s => s.Name).ToArray();
    private static string[] Names(IEnumerable<LibraryEntry> entries) => entries.Select(e => e.Name).ToArray();

    [Fact]
    public void Constructor_KeepsTheFirstSymbolOfEachId()
    {
        var index = new LibraryIndex([UiItem, UiItem with { Summary = "duplicate" }]);

        Assert.Equal("", Assert.Single(index.Symbols).Summary);
    }

    [Fact]
    public void Search_OrdersByScoreThenTypesThenNameLength()
    {
        var result = SearchIndex().Search("print", null, 20);

        Assert.Equal(5, result.TotalMatches);
        Assert.Equal(["Print", "Printer", "PrintJob", "PrintAll", "Queue"], Names(result.Results));
    }

    [Theory]
    [InlineData("Type", new[] { "Printer", "PrintJob", "Queue" })]
    [InlineData("method", new[] { "Print", "PrintAll" })]
    [InlineData("Class", new[] { "Printer", "PrintJob", "Queue" })]
    public void Search_FiltersByKind(string kind, string[] expected)
    {
        Assert.Equal(expected, Names(SearchIndex().Search("print", kind, 20).Results));
    }

    [Fact]
    public void Search_ClampsTheLimitButCountsAllMatches()
    {
        var result = SearchIndex().Search("print", null, 0);

        Assert.Equal(5, result.TotalMatches);
        Assert.Single(result.Results);
    }

    [Fact]
    public void ResolveSymbols_PrefersIdThenFullNameThenName()
    {
        Assert.Equal("Run", Assert.Single(Index.ResolveSymbols("M:Lib.Ui.MainForm.Run(System.Int32)")).Name);
        Assert.Equal("Run", Assert.Single(Index.ResolveSymbols("lib.ui.mainform.run")).Name);
        Assert.Equal(
            ["M:Lib.Ui.BaseForm.OnLoad", "M:Lib.Ui.MainForm.OnLoad"],
            Index.ResolveSymbols("OnLoad").Select(s => s.Id));
        Assert.Empty(Index.ResolveSymbols("Unknown"));
    }

    [Fact]
    public void ResolveSymbols_ReturnsOnlyTypesWhenATypeMatches()
    {
        Assert.Equal("T:Lib.Ui.MainForm", Assert.Single(Index.ResolveSymbols("MainForm")).Id);
        Assert.Equal("T:Lib.Ui.MainForm", Assert.Single(Index.ResolveSymbols("  Lib.Ui.MainForm  ")).Id);
    }

    [Fact]
    public void ResolveTypes_ReturnsTypesOnly()
    {
        Assert.Equal(["T:Lib.Data.Item", "T:Lib.Ui.Item"], Index.ResolveTypes("Item").Select(s => s.Id));
        Assert.Equal("T:Lib.Ui.Item", Assert.Single(Index.ResolveTypes("Lib.Ui.Item")).Id);
        Assert.Equal("T:Lib.Ui.MainForm", Assert.Single(Index.ResolveTypes("mainform")).Id);
        Assert.Empty(Index.ResolveTypes("Close"));
    }

    [Fact]
    public void ResolveTypes_AcceptsAnExactTypeIdForTypesThatShareAFullName()
    {
        var plain = TestSymbols.Type("Lib.Result");
        var generic = TestSymbols.Type("Lib.Result") with { Id = "T:Lib.Result`1" };
        var index = new LibraryIndex([plain, generic, TestSymbols.Member(plain, "Close")]);

        Assert.Equal(2, index.ResolveTypes("Lib.Result").Count);
        Assert.Same(generic, Assert.Single(index.ResolveTypes(" T:Lib.Result`1 ")));
        Assert.Same(plain, Assert.Single(index.ResolveTypes("T:Lib.Result")));
        Assert.Empty(index.ResolveTypes("M:Lib.Result.Close"));
    }

    [Fact]
    public void GetNamespaces_CountsTypesPerNamespace()
    {
        Assert.Equal(
            [new NamespaceInfo("Lib", 3), new NamespaceInfo("Lib.Data", 1), new NamespaceInfo("Lib.Ui", 3)],
            Index.GetNamespaces());
    }

    [Fact]
    public void GetTypesInNamespace_IgnoresCaseAndOrdersByName()
    {
        Assert.Equal(["BaseForm", "Item", "MainForm"], Names(Index.GetTypesInNamespace("lib.ui")));
        Assert.Empty(Index.GetTypesInNamespace("Lib.Missing"));
    }

    [Fact]
    public void GetDeclaredMembers_OrdersByKindThenName()
    {
        Assert.Equal(["BaseForm", "Close", "OnLoad", "Title"], Names(Index.GetDeclaredMembers("T:Lib.Ui.BaseForm")));
    }

    [Fact]
    public void FindExtensionMethods_MatchesTheTypeItsBaseTypesAndInterfaces()
    {
        var result = Index.FindExtensionMethods("MainForm");

        Assert.Equal(MainForm, result.Type);
        Assert.Equal(
            ["Lib.Ui.MainForm:Activate", "Lib.Ui.BaseForm:Refresh", "System.Object:Dump", "System.IDisposable:SafeDispose"],
            result.Matches.Select(m => m.MatchedOn + ":" + m.Method.Name));
        Assert.Equal(["Clone"], Names(result.GenericReceiver));
    }

    [Theory]
    [InlineData("IEnumerable<T>", "Batch")]
    [InlineData("System.Collections.Generic.IEnumerable`1", "Batch")]
    [InlineData("string", "Truncate")]
    public void FindExtensionMethods_MatchesExternalTypesByName(string typeName, string expected)
    {
        var result = Index.FindExtensionMethods(typeName);

        Assert.Null(result.Type);
        Assert.Equal(expected, Assert.Single(result.Matches).Method.Name);
    }

    [Fact]
    public void FindExtensionMethods_ReturnsAmbiguousTypes()
    {
        var result = Index.FindExtensionMethods("Item");

        Assert.Equal(2, result.AmbiguousTypes.Count);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void GetTypeMembers_AddsInheritedLibraryMembersWithoutConstructorsOrOverriddenMembers()
    {
        var result = Index.GetTypeMembers(MainForm, includeInherited: true);

        Assert.Equal(["MainForm", "OnLoad", "Run"], Names(result.Declared));
        var inherited = Assert.Single(result.Inherited);
        Assert.Equal("Lib.Ui.BaseForm", inherited.DeclaringType);
        Assert.Equal(["Close", "Title"], Names(inherited.Members));
        Assert.Equal(["System.Object", "System.IDisposable"], result.ExternalBaseTypes);
    }

    [Fact]
    public void GetTypeMembers_SkipsInheritedMembersWhenNotRequested()
    {
        Assert.Empty(Index.GetTypeMembers(MainForm, includeInherited: false).Inherited);
    }

    [Fact]
    public void GetTypeMembers_WalksBaseInterfacesOfAnInterface()
    {
        var result = Index.GetTypeMembers(UserRepository, includeInherited: true);

        Assert.Equal(["Find"], Names(result.Declared));
        Assert.Equal("Lib.IRepository", Assert.Single(result.Inherited).DeclaringType);
        Assert.Equal(["Save"], Names(result.Inherited[0].Members));
        Assert.Empty(result.ExternalBaseTypes);
    }

    private static LibraryIndex SearchIndex()
    {
        var printer = TestSymbols.Type("Lib.Printer");
        var queue = TestSymbols.Type("Lib.Queue");
        return new LibraryIndex(
        [
            printer,
            TestSymbols.Member(printer, "Print"),
            TestSymbols.Type("Lib.PrintJob"),
            queue,
            TestSymbols.Member(queue, "PrintAll"),
        ]);
    }
}
