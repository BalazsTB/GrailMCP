using Grail.MCP.Indexing.Models;

namespace Grail.MCP.Tests;

/// <summary>Builds <see cref="LibrarySymbol"/> values for index and tool tests. Change fields with "with".</summary>
internal static class TestSymbols
{
    public static LibrarySymbol Type(string fullName, string kind = LibrarySymbolKinds.Class)
    {
        var dot = fullName.LastIndexOf('.');
        var name = dot < 0 ? fullName : fullName[(dot + 1)..];
        var ns = dot < 0 ? "" : fullName[..dot];
        return new LibrarySymbol(
            Id: "T:" + fullName,
            Name: name,
            FullName: fullName,
            Namespace: ns,
            Kind: kind,
            Accessibility: "Public",
            Signature: $"public {kind.ToLowerInvariant()} {name}",
            Summary: "",
            Documentation: "",
            SearchText: "",
            ContainingTypeId: null,
            IsStatic: false,
            IsAbstract: false,
            IsVirtual: false,
            IsOverride: false,
            IsSealed: false,
            ObsoleteMessage: null,
            Project: "TestLibrary",
            FilePath: null,
            StartLine: null,
            EndLine: null,
            OtherFilePaths: [],
            BaseTypes: [],
            Interfaces: [],
            IsExtension: false,
            ReceiverTypeKey: null,
            IsGenericReceiver: false);
    }

    /// <param name="parameters">Doc-comment parameter list for methods, for example "(System.Int32)".</param>
    public static LibrarySymbol Member(LibrarySymbol type, string name, string kind = LibrarySymbolKinds.Method, string parameters = "")
    {
        var prefix = kind switch
        {
            LibrarySymbolKinds.Method or LibrarySymbolKinds.Constructor => "M:",
            LibrarySymbolKinds.Property => "P:",
            LibrarySymbolKinds.Event => "E:",
            _ => "F:",
        };
        var idName = kind == LibrarySymbolKinds.Constructor ? "#ctor" : name;
        return Type(type.FullName + "." + name, kind) with
        {
            Id = prefix + type.FullName + "." + idName + parameters,
            Name = name,
            Namespace = type.Namespace,
            Signature = $"public void {type.Name}.{name}{parameters}",
            ContainingTypeId = type.Id,
        };
    }
}
