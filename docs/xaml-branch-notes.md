# Previous XAML branch notes

This file preserves the XAML and related API examples from the earlier README conflict.
These examples describe a different branch. See the [current tools](../README.md#tools)
for the active server's interface.

| Proposed tool | Description |
| --- | --- |
| `search_library(query, kind?, limit?, project?)` | Discover an API or XAML resource, or pass `kind="Context"` to search sections of project notes. A type hit can identify a matching member. XAML resource hits include merge URIs. |
| `get_symbol(name?, targetType?, names?, detail?)` | Look up one known symbol or compare up to 20 in order. Compact details include summaries, enum values, namespace declarations and dependency-property evidence. Use `detail="full"` for raw XML and inheritance details. |
| `find_usages(symbol, language?, limit?)` | Find verified C# calls to a method or extension, or XAML and C# uses of a type or property. Each result includes its project, file, line and snippet. |
For a known symbol or receiver, go directly to the matching tool. Use `get_symbol(names=["Gauge.Value","Gauge.Caption"])` for independent lookups. Each batch item has its input name and an individual result. Resource and symbol IDs resolve directly. General searches group constructors with their types. Use `kind="Constructor"` for overloads.

For source navigation, pass `name="Gauge", member="IsValueAllowed"` to open a specific declaration. An outline identifies overloads, declaration parts and one-based inclusive line ranges. Use `mode="text"` and optionally `range={"startLine":10,"endLine":25}` within a selected part. Pass the returned `next` object as the arguments to `get_source` for the following page.

### Looking up a control or property

If the control name is unknown, search once by functionality. `get_xaml_example(type="XNumericUpDown", properties=["Text","DecimalPlaces","EndContent"])` returns one original opening tag and identifies any requested attributes it lacks. The primary binding property comes from declared metadata or the uniquely most frequent writable binding target seen in at least two files on that exact control.

Use `get_type_members(typeName="XNumericUpDown", names=["Text","MinValue","MaxValue","CanBeEmpty","DecimalPlaces","EndContent"], xamlSettableOnly=true)` for defaults, enum choices and effective binding flags together. Public writable CLR properties and verified attached setters qualify. Use `includeXamlMetadata=true` to include the same facts while also inspecting read-only members. Related enum choices appear once per page.

Pass a control name to `get_symbol` to get `clrNamespace`, `assemblyName`, and a paste-ready
`xmlns` declaration. For example, `XNumericUpDown` in Merlin returns
`xmlns:cc="clr-namespace:Labman.UserInterface.CustomControls;assembly=Labman.Merlin"`.
Both `XNumericUpDown.NumberCategory` and `XNumericUpDown+NumberCategory` return the
same enum members and their numeric values in declaration order. Exact symbol IDs also work.

Use `find_usages("XNumericUpDown.ValidationCounter", language="xaml")` to see examples with
file paths, one-based line numbers, and source excerpts. Set `language="cs"` for C# or
omit it for both. The default limit is 5, the maximum is 20, and `totalMatches` counts
all verified hits for the selected language. C# references use Roslyn symbol binding.
For a service discovered with `kind="Type"`, pass the method's `matchedMember.id` directly
to `find_usages`. Both extension-call spellings resolve to the same method. Overloaded
names return candidate IDs. A resolved method with zero explicit calls returns an empty
`results` array. An unresolved name returns `found: false` with suggestions.
Use the attached property name (`Owner.Property`) for property usage across both
languages and the accessor name (`Owner.SetProperty`) for explicit C# calls to that setter.
XAML usage search reads evaluated WPF `Page`, `Resource`, `ApplicationDefinition`, and
`.xaml` `Content` items, including linked files.
XAML examples include control elements, property assignments, attached properties,
style setters, and explicit type references. A binding assignment counts as a use of
its target property. Source paths require a resolvable source, such as `ElementName` or
`RelativeSource Self`. An ordinary `{Binding Value}` with an unknown data context
supplies no evidence about which `Value` property it reads.

Use `get_type_members("XNumericUpDown", kind="Property", nameContains="Validation")` to
inspect a short list. Filters ignore case. Pass `declaredOnly=true` or `includeInherited=false`
to restrict it to the named type. Use `nextOffset` for the next page of the filtered
`total`, and `compact=false` for member IDs, modifiers, and the full type header.
The maximum page size is 100.

For a dependency property, pass `Type.Property` or its backing field ID to `get_symbol`.
Attached names such as `ButtonAssist.IsBusy` also work. Qualified names use the named
control as the target. Pass `targetType` to inspect an override when starting from a field
ID. The `dependencyProperty` result includes the registered value type, known default,
two-way flag, callback evidence, and registration or override locations. For example,
`XNumericUpDown.ValidationCounter` inherits an `Int32` default of `0` and two-way binding
from `XTextBox`. An explicit null default has `defaultValueKnown=true`. A computed default
has `defaultValueKnown=false` and its source expression when available. A null
`bindsTwoWayByDefault` means the indexed source could not establish the flag.
When a control overrides a framework property, its qualified name also exposes the
library’s override expression and location, even when the original registration is external.

### Reusing WPF resources

The index reads the selected projects’ evaluated WPF `Page` and `.xaml` `Resource` items.
Searchable kinds include `View`, `ResourceDictionary`, `Resource`, `Style`, `ControlTemplate`
and `DataTemplate`. Standalone dictionaries expose their direct entries. An explicit `x:Key`
identifies a resource. Implicit styles use `TargetType` and implicit data templates use `DataType`.
View-local resources, nested controls and attached-property assignments are visible in the enclosing markup.

For example, the test library defines `AccentButton` in both `Themes/Light.xaml` and
`Themes/Dark.xaml`. Search for `AccentButton` with kind `Style` and select the result by its
`logicalPath`. Use the search hit’s `mergeUri` in the consuming project’s merged dictionaries.

```xml
<ResourceDictionary.MergedDictionaries>
    <ResourceDictionary Source="/ThemeKit;component/Themes/Dark.xaml"/>
</ResourceDictionary.MergedDictionaries>
```

Apply `Style="{StaticResource AccentButton}"` on the button. Pass the same ID to `get_source`
to retrieve that style’s markup. A bare ambiguous key returns candidates. When a view
and its C# code-behind share a name, the name resolves to C# and the XAML ID resolves to the view.

| Proposed setting | Description |
| --- | --- |
| `BASE_LIBRARY_SEARCH` | Optional. The default `fts5` uses an EF Core managed, in-memory SQLite database for the current snapshot. Its trigram index matches the same case-insensitive substrings as `memory`; queries with a 2-character term use substring scoring. Select `memory` to use weighted substring scoring on the same fields. |
