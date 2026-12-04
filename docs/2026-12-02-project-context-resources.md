# Project context notes

The code index tells an agent what a symbol is and where it is used. It cannot tell the agent why the code is shaped that way, which steps a task needs, or which team words map to which types. That knowledge lives in markdown: documentation that ships with the solution, and notes kept in folders outside it. This proposal lets the server index those notes next to the code and give agents a way to search and read them.

The design has four rules:

1. A note needs almost no front matter. The server indexes the note body, so authors write normal notes.
2. Search finds sections, not whole files. An agent reads only the part it needs.
3. A tool is the primary read path. MCP resources are a second path for hosts that show them.
4. Notes link to code by symbol ID, and the server checks those links.

[Server entry point](../Grail.MCP/Program.cs) · [Tools](../Grail.MCP/Tools/LibraryTools.cs) · [Catalog search](../Grail.MCP/Indexing/CatalogSearch.cs)

## Configuration

A new environment variable, `BASE_LIBRARY_NOTES`, holds one or more folder paths separated by `;`. A path can be a `docs` folder in the solution, a notes folder outside it, or both. If the variable is not set, the feature is off and the server behaves as it does today.

```json
"env": {
  "BASE_LIBRARY_SOLUTION": "C:\\src\\Merlin\\Merlin.sln",
  "BASE_LIBRARY_NOTES": "C:\\Notes\\Engineering;C:\\src\\Merlin\\docs"
}
```

The scanner reads `*.md` files only. It skips folders whose names start with `.`, such as `.git/`. A folder outside the solution can hold private notes too, so a file there is indexed only when it opts in with `grail: true`. Markdown files under the solution folder are indexed by default, because they already ship with the code.

## Note format

Front matter is optional and small. The server derives everything else from the file.

```yaml
---
grail: true
description: Why the dock pass appends to the journal before it posts stock.
aliases: [goods-in, receiving]
symbols:
  - M:LedgerKit.Journal.Append(System.Guid)
  - T:LedgerKit.Intake.*
---
```

| Field | Required | Purpose |
|---|---|---|
| `grail` | Outside the solution only | Opt-in. Set it to `true` to index the note. |
| `description` | No | One sentence that says what the note answers. Shown in search hits, `resources/list` and the `context` list on symbols. |
| `aliases` | No | Words that people use but the body does not contain. |
| `symbols` | No | Documentation comment IDs (`T:`, `M:`, `P:`…) that the note explains. An ID that ends in `*` is a pattern. |
| `projects` | No | Project names that the note applies to. Search can filter on them. |

The server derives the other values:

| Value | Source |
|---|---|
| ID | Path relative to its notes folder, without `.md`, with `/` separators, for example `engineering/engineering-actions`. |
| Title | First `#` heading. If there is no heading, the file name. |
| Description | The `description` field. If there is none, the first paragraph after the title, cut to 200 characters. |
| Updated | File modification time. |

Write a `description` when the first paragraph is an introduction rather than an answer. An agent decides from the description whether to read the note, so it must say what the note answers, not what the topic is.

### Symbol patterns

A `symbols` entry that ends in `*` matches every ID that starts with the text before the `*`. The kind prefix is required.

| Entry | Matches |
|---|---|
| `T:LedgerKit.Intake.*` | Every type in `LedgerKit.Intake` and its child namespaces. |
| `T:LedgerKit.Intake.Dock*` | Types in `LedgerKit.Intake` whose names start with `Dock`. |
| `M:LedgerKit.Journal.Append*` | Every overload of `Journal.Append`. |

A note linked to a type also applies to the members of that type, so `T:LedgerKit.Journal` covers `Journal.Append` too. Use a pattern for a group of types, not for the members of one type.

Patterns are expanded once at index time, so a lookup costs the same as an exact ID. A pattern that matches nothing or more than 200 symbols is logged and ignored, because it is wrong or too broad to help.

Do not put search terms in front matter. The body is indexed, so the words that explain a topic already find it. Add an alias only when an agent search misses a note that should match.

## Indexing the body

The indexer splits each note at its `##` and `###` headings. Each section becomes one row, so a hit points to the part of the note that matches. With the `fts5` backend, the rows go into a new FTS5 table:

```sql
CREATE VIRTUAL TABLE context_fts USING fts5(
  note_id UNINDEXED, section_id UNINDEXED,
  title, heading, aliases, description, body,
  tokenize = 'unicode61 tokenchars ''_.'''
);
```

The query ranks with `bm25(context_fts, 0, 0, 10.0, 5.0, 8.0, 4.0, 1.0)`, so a word in the title, an alias, a heading or the description ranks above the same word in the body. The description is stored only on the first section row of a note, so it does not repeat on every section. The `_` and `.` token characters keep code identifiers such as `EngineeringMethodAttribute` and `Journal.Append` as single words. The `memory` backend uses the same section rows with the existing in-memory scorer.

Before indexing, the server reduces markdown to plain text:

| Markdown | Result |
|---|---|
| Links to other `.md` files | Keeps the link text. Records the target for related notes. |
| Images | Removed. |
| HTML comments | Removed. |
| Fenced code | Kept, because identifiers in code are useful search words. |

FTS5 matches words, not meanings. A search for “maintenance screen” does not find a note that only says “engineering screen”. Aliases are the fix: when a search misses, add the missing words to the note’s `aliases`.

[Index provider](../Grail.MCP/Indexing/IndexProvider.cs)

## Agent access

### Search

`search_library` gets a new kind, `Context`. A hit returns the section, not the whole note:

```json
{
  "kind": "Context",
  "id": "engineering/engineering-actions",
  "section": "adding-a-parameter",
  "title": "Engineering actions",
  "heading": "Adding a parameter",
  "snippet": "…put one [EngineeringParameter] on the method for each parameter. Name must match the C# parameter name…",
  "symbols": ["T:Labman.Attributes.EngineeringParameterAttribute"],
  "uri": "grail://context/engineering/engineering-actions"
}
```

When no `kind` is given, context hits are mixed with type hits. A context hit is returned only when its score passes the same threshold as code hits, so notes do not push code out of the results.

### `read_context`

A new tool returns note text:

```text
read_context(id, section?, part?)
```

- Without `section`, it returns the title, description, section list, symbols and related notes, plus the first page of the body.
- With `section`, it returns only that section.
- Long text is paged through the existing `SourcePages` byte budget, with the same `part` and `truncated` fields that `get_source` uses.
- An unknown ID returns an error with the closest IDs as suggestions.
- It reads the file from disk on each call, so the text is always current. An unknown `section` returns the note's current section list.

A tool is the primary path because MCP resources are application-driven: the host decides whether the model can read them, and many coding-agent hosts do not let the model call `resources/read`. A tool works in every host.

[Source pages](../Grail.MCP/Tools/SourcePages.cs) · [Tools spec](https://modelcontextprotocol.io/specification/2026-07-28/server/tools)

### MCP resources

The server also publishes each note as a resource, for hosts that have a resource picker or attach resources to context:

```json
{
  "uri": "grail://context/engineering/engineering-actions",
  "name": "engineering/engineering-actions",
  "title": "Engineering actions",
  "description": "Which public methods the engineering screen shows as actions, and which attributes set the description, parameters, warnings and can-execute checks.",
  "mimeType": "text/markdown"
}
```

- `resources/list` pages through the notes found at startup, with a cursor. Each entry carries the file modification time as the `lastModified` annotation.
- `resources/read` reads the file from disk and returns the cleaned markdown. An unknown URI returns `-32602`.
- Search hits include a `resource_link` content item with the same URI, so a host can open the note without a second search.
- The server declares `"resources": {}`. It does not declare `listChanged` or `subscribe`, because it sends no change notifications.

[Resources spec](https://modelcontextprotocol.io/specification/2026-07-28/server/resources)

### Links from code to notes

At index time the server expands patterns and resolves every ID in `symbols` against the code index. An unknown ID, or a pattern that matches nothing, is logged with the note path and line and is left out of the links. This catches notes that refer to renamed or deleted code.

`get_symbol`, `get_type_members` and `find_usages` add a `context` list with the ID, title and description of each note linked to the symbol or to its declaring type. Notes that name the symbol exactly come before notes that match through a pattern, and the list holds at most three notes. An agent that looks up a type sees that a note explains it and what the note answers, without a separate search.

## Freshness

MCP does not require a server to track changes on disk. Change notifications (`listChanged`, `subscribe`) and cache hints (`ttlMs`) are optional, so the server uses none of them.

The note index is built once at startup, together with the code index. Note text is not cached: `read_context` and `resources/read` read the file on each call. The result:

| Change after startup | Effect until restart |
|---|---|
| Edit a note | Reads return the new text. Search uses the old words and headings. |
| Add a note | Not found by search or `resources/list`. |
| Delete or rename a note | Search can return it. A read returns “note not found”. |

Hosts usually start a stdio server for each session, so a new session picks up all changes. A file watcher that re-indexes only the context rows can come later if stale search becomes a problem. With a watcher, the server can then declare `listChanged` and send `notifications/resources/list_changed`.

[Resources spec](https://modelcontextprotocol.io/specification/2026-07-28/server/resources) · [Caching](https://modelcontextprotocol.io/specification/2026-07-28/server/utilities/caching)

## Example: engineering actions in the Merlin base application library

The Merlin library builds an engineering screen from a class: every public method of the class becomes an action that a user can run, with a form for its parameters. The rules for which methods appear and how attributes change the form live in reflection code inside `AutomaticallyGeneratedEngineeringUserControlViewModel`. An agent that reads only the attribute classes misses those rules. A short note fills the gap.

### The note

`C:\Notes\Engineering\merlin\engineering-actions.md`, ID `merlin/engineering-actions`:

````markdown
---
grail: true
description: Which public methods the engineering screen shows as actions, and which attributes set the description, parameters, warnings and can-execute checks.
aliases: [engineering screen, engineering page, maintenance actions, service actions]
symbols:
  - T:Labman.Attributes.*
  - T:Labman.UserInterface.ViewModels.AutomaticallyGeneratedEngineeringUserControlViewModel
  - T:Labman.UserInterface.AttachedProperties.EngineeringActions
  - T:Labman.Messaging.Messages.EngineeringActionRunningMessage
---

# Engineering actions

The engineering screen turns the public methods of one class into actions. You do not write UI for an action. You write a method, and attributes control the form.

## Which methods appear

`AutomaticallyGeneratedEngineeringUserControlViewModel` loads the class by its full name and lists a method when all of these are true:

- It is public, is not a property accessor, and is not declared on `System.Object`.
- It has no `[IgnoreEngineeringMethod]`.
- Every parameter is a supported type: `bool`, `byte`, `short`, `int`, `long`, `float`, `double`, `decimal`, `string`, their nullable forms, or an enum.

A method with any other parameter type is hidden with no error. The list shows the name with spaces added: `PrimePump` appears as “Prime Pump”.

## Describing an action

- `[EngineeringMethod("…")]` sets the description shown for the action.
- `[EngineeringMethodWarning("…", EngineeringMethodWarningType.PreRequisite)]` adds a message. Types are `Warning` (the default), `Hint` and `PreRequisite`. You can add more than one.

## Adding a parameter

Put one `[EngineeringParameter]` on the **method** for each parameter. `Name` must match the C# parameter name, or the attribute is ignored. The attribute sets the tooltip, default, minimum, maximum, units, placeholder and display name. With no attribute, the field uses the C# default value and the parameter name.

Only the constructors that take a `string[]` of choices accept a minimum and maximum. For a number field, set `MinValue` and `MaxValue` as named properties.

## Disabling an action

- `[CanExecuteEngineeringMethod(typeof(T), nameof(T.Method))]` names a public static method with no parameters that returns `bool`. Anything else is ignored. You can add more than one.
- Derive from `ConditionalEngineeringMethodAttributeBase` for a check that needs more than a static method.

## Example

```csharp
public class PumpEngineering
{
    [EngineeringMethod("Primes the pump for a number of cycles.")]
    [EngineeringParameter("cycles", "Number of prime cycles", 3, MinValue = 1, MaxValue = 20)]
    [EngineeringMethodWarning("Fit the waste line before you prime.", EngineeringMethodWarningType.PreRequisite)]
    [CanExecuteEngineeringMethod(typeof(PumpEngineering), nameof(IsIdle))]
    public void PrimePump(int cycles) { /* … */ }

    [IgnoreEngineeringMethod]
    public void ResetCounters() { /* … */ }

    public static bool IsIdle() => !Pump.IsBusy;
}
```

## Related

- [Engineering actions database](engineering-actions-database.md) stores user notes for each action.
- `EngineeringActionRunningMessage` is sent while an action runs.
````

The front matter has no title or search terms. The title comes from the `#` heading. The `description` replaces the first paragraph, which introduces the topic but does not say what the note answers. The aliases add the words that operators use (“maintenance actions”), which the body does not contain. The section headings become search rows, so “parameter”, “disable” and “which methods” each find one section.

`T:Labman.Attributes.*` covers the seven engineering attribute types and `PathType`, which `EngineeringParameterAttribute` uses. Those are the only types in that namespace, so one pattern replaces seven IDs. The other three entries are exact IDs, because their namespaces hold unrelated types.

`PumpEngineering` and `Pump` are illustrative. The attribute names, constructor arguments and rules come from `Labman.Merlin/Attributes/EngineeringAttributes.cs` and the view model’s method discovery code.

### Agent flow

A developer asks: “Add an engineering action to prime the pump, and grey it out while the pump is busy.”

1. The agent searches for the topic:

   ```text
   search_library("engineering action parameter", kind="Context")
   ```

   ```json
   {
     "results": [
       {
         "kind": "Context",
         "id": "merlin/engineering-actions",
         "section": "adding-a-parameter",
         "title": "Engineering actions",
         "heading": "Adding a parameter",
         "description": "Which public methods the engineering screen shows as actions, and which attributes set the description, parameters, warnings and can-execute checks.",
         "snippet": "Put one [EngineeringParameter] on the method for each parameter. Name must match the C# parameter name…",
         "uri": "grail://context/merlin/engineering-actions"
       },
       {
         "kind": "Context",
         "id": "merlin/engineering-actions",
         "section": "disabling-an-action",
         "heading": "Disabling an action",
         "snippet": "[CanExecuteEngineeringMethod(typeof(T), nameof(T.Method))] names a public static method with no parameters that returns bool…"
       }
     ]
   }
   ```

2. The agent reads the whole note, because both sections matter:

   ```text
   read_context("merlin/engineering-actions")
   ```

   The result has the body, the section list and the validated `symbols`.

3. The agent checks the constructor it needs against the code:

   ```text
   get_type_members("T:Labman.Attributes.EngineeringParameterAttribute")
   ```

   The result confirms `EngineeringParameterAttribute(string name, string desc, object defaultValue)` and the settable `MinValue` and `MaxValue` properties. The note already warned that the constructors with a minimum and maximum also need `string[]` choices.

4. The agent finds an existing class to copy:

   ```text
   find_usages("T:Labman.Attributes.EngineeringMethodAttribute")
   ```

   The result lists the classes that already use the attribute. The symbol result also carries the note, matched through `T:Labman.Attributes.*`:

   ```json
   "context": [
     {
       "id": "merlin/engineering-actions",
       "title": "Engineering actions",
       "description": "Which public methods the engineering screen shows as actions, and which attributes set the description, parameters, warnings and can-execute checks."
     }
   ]
   ```

The agent needs four calls. Without the note, it would read the attribute classes, then page through the view model to find the parameter-type filter, the `Name` match and the static-method rule. Those rules are not in any documentation comment.

An agent that starts from the code instead of a search finds the note too. A `get_symbol` call on any attribute in `Labman.Attributes`, or on one of its members, returns the same `context` entry. The description tells the agent whether to call `read_context`.

### What the index validates

At index time the server expands `T:Labman.Attributes.*` to eight types and resolves the three exact IDs. If someone renames the `EngineeringActions` attached-property class, or moves the attributes to another namespace, the next startup logs:

```text
context: merlin/engineering-actions.md:8 unknown symbol T:Labman.UserInterface.AttachedProperties.EngineeringActions
context: merlin/engineering-actions.md:6 pattern matches no symbols T:Labman.Attributes.*
```

The note stays searchable, and the broken links are left out of `context` lists until the note is fixed.

## Open questions

- Whether the attached property `EngineeringActions.ClassName` is the only way to bind a class to the screen. No XAML in the library uses it, so applications may set `ClassName` on the view model directly.
- Whether context hits should appear in default `search_library` results or only with `kind="Context"`. Measure both with the lookup comparison script.
- Whether `projects` is worth keeping. Symbol links may give the same filter with no extra front matter.
