using Grail.MCP.Indexing.Models;

namespace Grail.MCP.Tests;

public class SymbolExtractorTests
{
    private const string WidgetsCode = """
        using System;
        using System.CodeDom.Compiler;
        using System.Collections.Generic;

        namespace Sample.Widgets
        {
            public abstract class WidgetBase
            {
                public abstract void Draw();
            }

            /// <summary>A widget that runs work.</summary>
            /// <remarks>Used by the bulk processor.</remarks>
            public class Widget : WidgetBase, IDisposable
            {
                public Widget() { }

                /// <summary>Runs the widget.</summary>
                /// <param name="count">How many times.</param>
                public void Run(int count = 1) { }

                protected virtual void OnRun() { }
                protected internal int Counter;
                internal void Hidden() { }
                private void Secret() { }
                public string Title { get; set; } = "";
                public event EventHandler? Changed;

                [Obsolete("Use Run instead.")]
                public void Start() { }

                [Obsolete]
                public void Stop() { }

                public static Widget operator +(Widget a, Widget b) => a;
                public override void Draw() { }
                public void Dispose() { }

                public class Nested { }
                private class PrivateNested { }
            } // Widget end

            public sealed class Locked
            {
                protected void Guarded() { }
                public void Open() { }
            }

            internal class InternalType
            {
                public void Visible() { }
            }

            [GeneratedCode("tool", "1.0")]
            public class GeneratedType { }

            public enum Mode { Off, On }

            public static class WidgetExtensions
            {
                /// <summary>Splits items into batches.</summary>
                public static IEnumerable<IReadOnlyList<T>> Batch<T>(this IEnumerable<T> source, int size) => throw new NotImplementedException();
                public static void Reset(this Widget widget) { }
                public static T Clone<T>(this T value) where T : class => value;
                public static int Sum(this int[] values) => 0;
            }
        }

        public class GlobalThing { }
        """;

    private const string ShellCode = """
        namespace Sample.Ui
        {
            /// <summary>The main shell.</summary>
            public partial class Shell
            {
                public void Show() { }
            }
        }
        """;

    private const string ShellPart2Code = """
        namespace Sample.Ui
        {
            public partial class Shell
            {
                public void Hide() { }
            }
        }
        """;

    private const string GeneratedCode = """
        namespace Sample.Ui
        {
            public partial class Shell
            {
                public void FromXaml() { }
            }

            public class GeneratedOnly { }
        }
        """;

    private static readonly IReadOnlyList<LibrarySymbol> Symbols = TestCompilation.Extract(
        ("Widgets.cs", WidgetsCode),
        ("Window.g.cs", GeneratedCode),
        ("Shell.cs", ShellCode),
        ("Shell.Part2.cs", ShellPart2Code));

    private static LibrarySymbol Get(string id) => Assert.Single(Symbols, s => s.Id == id);

    [Fact]
    public void Extract_IncludesPublicProtectedAndProtectedInternalMembers()
    {
        var members = Symbols
            .Where(s => s.ContainingTypeId == "T:Sample.Widgets.Widget" && !s.IsType)
            .Select(s => s.Id)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            [
                "E:Sample.Widgets.Widget.Changed",
                "F:Sample.Widgets.Widget.Counter",
                "M:Sample.Widgets.Widget.#ctor",
                "M:Sample.Widgets.Widget.Dispose",
                "M:Sample.Widgets.Widget.Draw",
                "M:Sample.Widgets.Widget.OnRun",
                "M:Sample.Widgets.Widget.Run(System.Int32)",
                "M:Sample.Widgets.Widget.Start",
                "M:Sample.Widgets.Widget.Stop",
                "P:Sample.Widgets.Widget.Title",
            ],
            members);
    }

    [Theory]
    [InlineData("T:Sample.Widgets.InternalType")]
    [InlineData("M:Sample.Widgets.InternalType.Visible")]
    [InlineData("T:Sample.Widgets.Widget.PrivateNested")]
    [InlineData("T:Sample.Widgets.GeneratedType")]
    [InlineData("M:Sample.Widgets.Locked.Guarded")]
    [InlineData("M:Sample.Ui.Shell.FromXaml")]
    [InlineData("T:Sample.Ui.GeneratedOnly")]
    public void Extract_ExcludesHiddenAndGeneratedSymbols(string id)
    {
        Assert.DoesNotContain(Symbols, s => s.Id == id);
    }

    [Fact]
    public void Extract_IncludesNestedTypesEnumMembersAndGlobalTypes()
    {
        var nested = Get("T:Sample.Widgets.Widget.Nested");
        Assert.Equal("Sample.Widgets.Widget.Nested", nested.FullName);
        Assert.Equal("T:Sample.Widgets.Widget", nested.ContainingTypeId);

        Assert.Equal(LibrarySymbolKinds.EnumMember, Get("F:Sample.Widgets.Mode.On").Kind);
        Assert.Equal(LibrarySymbolKinds.Enum, Get("T:Sample.Widgets.Mode").Kind);
        Assert.Equal("", Get("T:GlobalThing").Namespace);
        Get("M:Sample.Widgets.Locked.Open");
    }

    [Fact]
    public void Extract_SetsNamesKindsAndAccessibility()
    {
        var constructor = Get("M:Sample.Widgets.Widget.#ctor");
        Assert.Equal("Widget", constructor.Name);
        Assert.Equal("Sample.Widgets.Widget.Widget", constructor.FullName);
        Assert.Equal(LibrarySymbolKinds.Constructor, constructor.Kind);

        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.Equal("Run", run.Name);
        Assert.Equal("Sample.Widgets.Widget.Run", run.FullName);
        Assert.Equal("Sample.Widgets", run.Namespace);
        Assert.Equal(LibrarySymbolKinds.Method, run.Kind);
        Assert.Equal("Public", run.Accessibility);
        Assert.Equal("TestLibrary", run.Project);

        Assert.Equal("ProtectedInternal", Get("F:Sample.Widgets.Widget.Counter").Accessibility);
        Assert.Equal(LibrarySymbolKinds.Field, Get("F:Sample.Widgets.Widget.Counter").Kind);
        Assert.Equal("Protected", Get("M:Sample.Widgets.Widget.OnRun").Accessibility);
        Assert.Equal(LibrarySymbolKinds.Property, Get("P:Sample.Widgets.Widget.Title").Kind);
        Assert.Equal(LibrarySymbolKinds.Event, Get("E:Sample.Widgets.Widget.Changed").Kind);
        Assert.Equal(LibrarySymbolKinds.Class, Get("T:Sample.Widgets.Widget").Kind);
    }

    [Fact]
    public void Extract_SetsModifiers()
    {
        Assert.True(Get("M:Sample.Widgets.Widget.OnRun").IsVirtual);
        Assert.True(Get("M:Sample.Widgets.Widget.Draw").IsOverride);
        Assert.True(Get("M:Sample.Widgets.WidgetBase.Draw").IsAbstract);
        Assert.True(Get("T:Sample.Widgets.Locked").IsSealed);
        Assert.True(Get("T:Sample.Widgets.WidgetExtensions").IsStatic);
        Assert.False(Get("M:Sample.Widgets.Widget.Run(System.Int32)").IsStatic);
    }

    [Fact]
    public void Extract_CreatesReadableSignatures()
    {
        Assert.Contains("Run(int count = 1)", Get("M:Sample.Widgets.Widget.Run(System.Int32)").Signature);
        Assert.Contains("class Widget", Get("T:Sample.Widgets.Widget").Signature);
        Assert.Contains(
            "Batch<T>(this IEnumerable<T> source, int size)",
            Get("M:Sample.Widgets.WidgetExtensions.Batch``1(System.Collections.Generic.IEnumerable{``0},System.Int32)").Signature);
        Assert.Contains("where T : class", Get("M:Sample.Widgets.WidgetExtensions.Clone``1(``0)").Signature);
    }

    [Fact]
    public void Extract_ReadsDocumentation()
    {
        var widget = Get("T:Sample.Widgets.Widget");
        Assert.Equal("A widget that runs work.", widget.Summary);
        Assert.Contains("<remarks>Used by the bulk processor.</remarks>", widget.Documentation);
        Assert.Contains("used by the bulk processor.", widget.SearchText);

        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.Equal("Runs the widget.", run.Summary);
        Assert.Contains("how many times.", run.SearchText);
        Assert.Equal("", Get("M:Sample.Widgets.Widget.OnRun").Summary);
    }

    [Fact]
    public void Extract_ReadsObsoleteMessages()
    {
        Assert.Equal("Use Run instead.", Get("M:Sample.Widgets.Widget.Start").ObsoleteMessage);
        Assert.Equal("", Get("M:Sample.Widgets.Widget.Stop").ObsoleteMessage);
        Assert.Null(Get("M:Sample.Widgets.Widget.Run(System.Int32)").ObsoleteMessage);
    }

    [Fact]
    public void Extract_ListsBaseTypesAndInterfaces()
    {
        var widget = Get("T:Sample.Widgets.Widget");

        Assert.Equal(["Sample.Widgets.WidgetBase", "System.Object"], widget.BaseTypes);
        Assert.Equal(["System.IDisposable"], widget.Interfaces);
        Assert.Empty(Get("M:Sample.Widgets.Widget.Run(System.Int32)").BaseTypes);
    }

    [Fact]
    public void Extract_DescribesExtensionMethodReceivers()
    {
        var batch = Get("M:Sample.Widgets.WidgetExtensions.Batch``1(System.Collections.Generic.IEnumerable{``0},System.Int32)");
        Assert.True(batch.IsExtension);
        Assert.Equal("System.Collections.Generic.IEnumerable", batch.ReceiverTypeKey);
        Assert.False(batch.IsGenericReceiver);

        Assert.Equal("Sample.Widgets.Widget", Get("M:Sample.Widgets.WidgetExtensions.Reset(Sample.Widgets.Widget)").ReceiverTypeKey);
        Assert.Equal("System.Int32", Get("M:Sample.Widgets.WidgetExtensions.Sum(System.Int32[])").ReceiverTypeKey);

        var clone = Get("M:Sample.Widgets.WidgetExtensions.Clone``1(``0)");
        Assert.True(clone.IsExtension);
        Assert.Null(clone.ReceiverTypeKey);
        Assert.True(clone.IsGenericReceiver);

        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.False(run.IsExtension);
        Assert.False(run.IsGenericReceiver);
    }

    [Fact]
    public void Extract_DeclarationSpanStartsAtDocCommentOrAttribute()
    {
        var run = Get("M:Sample.Widgets.Widget.Run(System.Int32)");
        Assert.Equal("Widgets.cs", run.FilePath);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "<summary>Runs the widget."), run.StartLine);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "public void Run("), run.EndLine);

        var start = Get("M:Sample.Widgets.Widget.Start");
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "[Obsolete(\"Use Run instead.\")]"), start.StartLine);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "public void Start()"), start.EndLine);

        var counter = Get("F:Sample.Widgets.Widget.Counter");
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "protected internal int Counter"), counter.StartLine);
        Assert.Equal(counter.StartLine, counter.EndLine);

        var widget = Get("T:Sample.Widgets.Widget");
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "<summary>A widget that runs work."), widget.StartLine);
        Assert.Equal(TestCompilation.LineOf(WidgetsCode, "} // Widget end"), widget.EndLine);
    }

    [Fact]
    public void Extract_UsesFirstNonGeneratedFileForPartialTypes()
    {
        var shell = Get("T:Sample.Ui.Shell");

        Assert.Equal("Shell.cs", shell.FilePath);
        Assert.Equal(["Shell.Part2.cs"], shell.OtherFilePaths);
        Assert.Equal("The main shell.", shell.Summary);
        Assert.Equal("Shell.Part2.cs", Get("M:Sample.Ui.Shell.Hide").FilePath);
        Assert.Empty(Get("M:Sample.Ui.Shell.Show").OtherFilePaths);
    }
}
