# Project context resources: implementation plan

Based on [the proposed design](2026-12-02-project-context-resources.md). The work below implements a startup snapshot of searchable Markdown notes, live note reads, symbol links, and optional MCP resources. It does not add a watcher or change notifications.

## Decisions and compatibility checks

- Treat an unset or empty `BASE_LIBRARY_NOTES` as disabled. Preserve existing search ordering, tool responses and startup behaviour when disabled. Register the new tool and resource capability only when enabled, if supported by the SDK.
- `BASE_LIBRARY_SOLUTION` can be a project as well as a solution. Use the directory containing that configured file as the solution boundary. Canonicalize roots before comparison; compare by path components, using the platform's filesystem case rules. Do not follow directory symlinks or reparse points during scanning, and recheck the file's resolved containment at read time so a replaced link cannot escape the configured root. The configured root itself is allowed to be a symlink only if resolved and consistently checked.
- A note ID is its slash-separated, extensionless relative path. Deduplicate the same physical file reached through overlapping roots. If distinct files produce the same ID, skip all conflicting files and log their paths; never silently select one. Define deterministic ordinal ordering and URI escaping per path segment; resolve requests through the indexed ID-to-file map, never by joining user input to a root.
- Use a Markdown parser and a safe YAML parser, pinned as dependencies after checking compatibility with .NET 10. Support the documented YAML fields and source locations; malformed or wrongly typed front matter skips the note with a diagnostic, rather than accidentally opting an external note in. Strip front matter from returned Markdown. Use a single parser for startup and live reads.
- Define section semantics before implementing: the preamble before the first level-two heading is a section; level-two and level-three headings start sections in document order, excluding headings in fenced code. Slug heading text deterministically, with `-2`, `-3`, etc. for duplicates; a level-two section ends at the next level-two or level-three heading. Provide a stable preamble ID. Test heading changes between startup and reads. Resolve Markdown links relative to the note, including fragments, only to indexed notes; ignore external or escaping targets.
- The design leaves default context inclusion and `projects` filtering open. Implement both explicit `kind="Context"` and an optional `project` filter, retaining unscoped notes when no project is supplied. Initially leave context out of unfiltered search; use the evaluation gate below to decide whether to enable mixing before release. This is a deliberate provisional choice, not a claim that scores already have a shared threshold.
- Existing search uses coverage, exact match and backend-specific scores, and has no common threshold. SQLite BM25 values for separate FTS tables and memory scores are not directly comparable. Do not compare their raw values. Keep context ranking separate, measure a shared coverage-based eligibility and deterministic merge policy against a baseline before enabling mixed search; record thresholds and tie breaks with the evaluation results. Keep the existing trigram code index unchanged.
- `get_source` uses `part` for a source declaration part and `cursor` for continuation, not a page number. For `read_context`, define `part` explicitly as a one-based page number with `truncated` and a complete `next` argument object; extract reusable byte-budget logic from `SourcePages` without changing `get_source`. All limits apply to the serialized UTF-8 response, including metadata and links.
- The proposal cites MCP 2026-07-28. Its [caching specification](https://modelcontextprotocol.io/specification/2026-07-28/server/utilities/caching) requires caching hints on complete resource list and read results, contrary to the proposal's statement that hints are optional. Check which protocol versions the installed ModelContextProtocol 2.4.0 SDK negotiates and implements before choosing an API or upgrade. For 2026-07-28, use `ttlMs: 0` and private scope for notes, including every list page; follow the negotiated version's requirements. Verify resource APIs, pagination and `resource_link` serialization with wire-level tests, not assumptions about SDK attributes.

## 1. Configuration and snapshot

1. Extend `Configuration/ConfigValidator.cs`, `Program.cs` and `IndexOptions` with semicolon-separated note roots. Normalize, deduplicate and validate roots. Log inaccessible or invalid roots and continue with the remaining roots; do not make an optional notes failure prevent code indexing. Define and test how empty segments and relative paths are handled; resolve relative paths against the configured solution directory, not the client's working directory.
2. Add context models and a scanner under `DataModels` and `Indexing/Context`. Enumerate `.md` case-insensitively, skip dot-prefixed directories, and respect cancellation. Only notes physically within the solution boundary are included by default; external notes require an explicit Boolean `grail: true`. Recheck this rule on every live read so a later removal of opt-in cannot expose the file.
3. Parse metadata, title, description, aliases, projects, headings and links. Derive a first-paragraph description capped at 200 characters when none is supplied. Retain line numbers for symbol diagnostics, startup modification time, a canonical path and cleaned search text. Remove images and HTML comments; preserve fenced code as searchable text and retain Markdown for reads. Log individual file errors and continue.
4. After code symbols are extracted in `IndexProvider.BuildAsync`, build an immutable context snapshot and attach it to `LibraryIndex`. Dispose SQLite resources with the index. An empty snapshot is valid. The code index retains its current failure behaviour if it contains no code or XAML.

## 2. Resolve symbol links

1. Resolve exact documentation IDs only against indexed C# symbols. Expand terminal `*` patterns with a required documentation-kind prefix, using ordinal prefix matching. Reject malformed patterns, zero matches and more than 200 matches with note path and source line in the log; keep the note searchable.
2. Build reverse maps from symbol ID to notes, recording exact versus pattern provenance. For member requests, merge direct links with links to the declaring type. Deduplicate, put exact links first, then pattern links, tie-break by ID, and cap at three. Specify and test the ordering when a member has both direct and type-derived matches; use direct exact, type exact, direct pattern, type pattern.
3. Add optional `context` to successful `get_symbol`, `get_type_members` and `find_usages` results, including individual batch lookups. Keep ambiguous and unresolved cases consistent with current error shapes. Verify inherited members use the actual resolved declaring type and do not attach unrelated notes.

## 3. Search

1. Create one context search row per section containing note/section IDs, title, heading, aliases, description only on the first row, and cleaned body. Implement a separate `context_fts` table with the proposed unicode61 tokenizer and BM25 weights; parameterize queries and escape FTS syntax. Keep immutable row-to-metadata mappings and serialize access to the SQLite connection.
2. Implement the memory backend on the same rows, with documented equivalent field weights and eligibility. Specify token handling for punctuation, identifiers, short words, empty queries and unmatched terms; do not claim identical ordering across BM25 and substring scoring. Ensure `Journal.Append` and identifiers are searchable and test section-specific snippets and ties.
3. Extend `search_library` with `Context` and `project` handling. Return note ID, section ID, title, heading, description, snippet, validated symbols and escaped resource URI. Preserve current kind and limit behaviour and calculate `totalMatches` before limiting. Keep context-specific result construction distinct from C#/XAML `Brief`, which assumes non-symbol entries are XAML.
4. Add a repeatable evaluation to the existing lookup comparison workflow, with representative code-only, context-only and mixed queries. Compare top-k relevance and displaced code hits for both backends. Enable default mixing only if the chosen eligibility and merge policy meets an agreed baseline; otherwise keep it opt-in and document the decision and measurements.

## 4. Read tool and MCP resources

1. Add `read_context` to `Tools/LibraryTools.cs` or a context partial. Wait for the index through the same timeout and cancellation path as other tools. Resolve only snapshot IDs; re-read and parse the mapped file on every call. Return title, description, current section list, validated startup symbol links, resolved related notes and a first text page; an explicit section returns that current section. Explain that metadata and symbol links are snapshot data while returned text and section list are current, and surface that distinction in the response or documentation.
2. Provide closest-ID suggestions for unknown IDs; report missing, unreadable or newly ineligible files without exposing a filesystem path. Unknown sections return the current section list. Bound metadata as well as text; page by serialized UTF-8 bytes without splitting Unicode characters, and return deterministic continuation arguments. Define behaviour if a note changes between pages, such as an optional content fingerprint that rejects stale continuations.
3. Add resource list/read handlers in `Program.cs` using APIs verified for the installed SDK. Advertise only the supported resource capability; list the startup snapshot in deterministic pages using opaque, validated cursors. Return ID, title, description, `text/markdown` and startup `lastModified`. A resource read reuses the live reader and returns cleaned Markdown; deleted, unknown or ineligible resources produce the protocol-version-appropriate error. The cited 2026 specification requires `-32602` for a missing resource.
4. Make search return the current JSON text content plus one actual MCP `resource_link` content block per distinct context note. The existing tool returns `Task<string>`; adapt its result type while preserving the text JSON that existing clients consume. Do not put a JSON object labelled `resource_link` inside the text and treat it as a protocol content block. Validate encoded URIs, unknown cursors, timeout, cancellation and missing files over stdio.

## 5. Verification and delivery

- Add temporary-directory fixtures covering internal and external notes, explicit opt-in, nested and overlapping roots, duplicate IDs, Unicode, spaces, symlinks, unreadable files, malformed YAML and files added, edited or deleted after startup. Assert no access outside configured roots and no external note leaks after opt-in removal.
- Add parser and link tests for empty notes, headingless files, duplicate headings, nested headings, fenced headings, relative and escaping links, images, HTML comments, exact IDs, overloaded members, type inheritance, unmatched and overbroad patterns, and source line diagnostics.
- Test both search backends for field weighting, section selection, project filtering, no-match and short queries, valid snippets and deterministic results. Run the comparison gate before enabling mixed results.
- Exercise byte limits and continuation with multibyte text, large metadata, changed/deleted notes and invalid page arguments. Verify code-tool output remains compatible with and without notes.
- Extend `StdioEndToEndTests` to check negotiated capabilities, tool discovery, paginated resource listing, live reads, errors and real resource-link content items. Verify behaviour against the negotiated protocol version. Run `dotnet test Grail.MCP\Grail.MCP.slnx` and document any environment constraints.
- Update both project READMEs with configuration, privacy boundary, front matter, IDs, search, pagination, restart/freshness semantics and concrete examples. Record any changed protocol assumptions and the default-search evaluation decision.

## Search evaluation

**Default search decision (3 December 2026).** Context search ships behind `kind="Context"`.
The Ledger fixture comparison placed one note section matching every query term ahead of code hits.
On the two code queries this moved the expected hits from ranks 1 and 3 to rank 2 and outside the
top three with memory search, and from ranks 1 and 1 to rank 2 for both with FTS5. Explicit context
search found both expected note sections in the top two on each backend. This comparison covers four
fixture queries and one merge policy. Run the comparison against a debug build with this command.

```powershell
py scripts/compare-lookups.py --context-ranking --server Grail.MCP/bin/Debug/net10.0/Grail.MCP.dll
```

## Acceptance criteria

An enabled server indexes eligible notes once, resolves and validates their symbol links, finds individual sections with either search backend, reads current eligible content in bounded tool pages, and exposes the same snapshot through conformant MCP resources. Startup with notes disabled preserves existing behaviour. Invalid notes and broken links cannot prevent unrelated code and notes from being indexed. The tests and search evaluation above pass before release.
