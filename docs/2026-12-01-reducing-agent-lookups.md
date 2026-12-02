# Reduce MCP lookups per correct library answer

## Success criterion

Count every agent-initiated library tool call, including searches, individual lookups, misses, parallel calls and continuation pages. A batch is one call. A question succeeds when the returned evidence supports every requested fact. Report incomplete answers separately and break out literal `search_library` calls. The reported Merlin example used 32 calls and omitted precision.

| Question | Target calls |
|---|---:|
| Inspect a known symbol, compare up to 20 named symbols, or inspect a nested enum | 1 |
| Find an extension for a resolvable receiver, including its base types and interfaces | 1 |
| Find a reusable style and its dictionary URI | 1 |
| Discover a type or property and show a verified use, or recover from a mistyped member name | ≤2 |
| Configure the Merlin numeric control with bounds, empty-value policy, units and requested precision | ≤4 |

## Changes

1. Rank C# and XAML discovery results using identifiers, their component words, signatures, documentation, property information and resource metadata. Show a matching property when it explains a type hit. Group constructors under their type in general searches and carry obsolete guidance onto related hits.
2. Compare the in-memory scorer and SQLite FTS5 on identical catalog fields. EF Core manages a private SQLite database for the indexed snapshot. A migration creates the full-text table. The search handler runs a parameterized `MATCH` query with weighted `bm25`. Exact IDs and case-sensitive resource keys use the catalog’s existing lookups.
3. Return compact symbol details by default, support ordered batches, and allow full declaration details on request. Select exact member names before paging. Resolve referenced extension receivers using Roslyn and include a resource’s merge URI in its search hit.
4. Return verified property values for the target control in one member request. Report known-null defaults, unknown defaults and two-way binding flags distinctly. Group enum choices by type. Select actual writable members when requested.
5. Provide one real XAML opening tag for the closest instance of the exact type. Include its namespace, source location, missing requested properties and evidence for the primary binding property.
6. Return scoped suggestions and open private and protected declarations by ID or owner and name. Offer bounded outlines of large and partial types and page exact source ranges from the same snapshot.

## Evaluation

The exploratory type-only comparison used 1,588 Merlin types. For `checksum byte sequence`, the expected type ranked eleventh with the previous search and first with FTS5. For `numeric min max units`, it ranked fifth with the previous search, third with enriched in-memory scoring and second with enriched FTS5. These measurements count result positions.

The held-back agent comparison exercises API discovery, a framework extension receiver, source navigation, a dictionary merge URI, effective inherited properties and a verified element instance. Each backend serves the same fixtures and tool responses. Each question gets three fresh sessions. Inspect the answers as well as the automated fact checks. Adopt FTS5 as the default only when it reduces average calls per correct answer and preserves correctness. A tie retains the in-memory default.

The fixture comparison can be repeated from the repository root with a Release build, Python and an authenticated Codex CLI.

```powershell
dotnet build Library.MCP/Library.MCP.slnx -c Release
py scripts/compare-lookups.py
```

Each output row records the question, backend, answer and ordered calls. The summary counts completed answers and reports the mean lookups for those answers. Set `--model` to pin a particular agent model for a comparison.

## Measured results

Three fresh sessions answered each of six fixture questions against each implementation using the same local Codex CLI default model settings. All 54 answers met the required facts using only the library tools. The table counts calls across the three answers for each question.

| Question | Previous server | Enriched in-memory search | SQLite FTS5 |
|---|---:|---:|---:|
| Discover the C# batching API | 6 | 4 | 5 |
| Find the extension on `List<int>` | 10 | 5 | 3 |
| Identify the gauge’s private validation expression | 6 | 8 | 8 |
| Find the dark style and merge URI | 6 | 3 | 3 |
| Read the inherited binding and default facts | 6 | 3 | 3 |
| Show the real control instance and namespace | 14 | 9 | 6 |
| **All lookups** | **48** | **32** | **28** |
| **Mean per correct answer** | **2.67** | **1.78** | **1.56** |
| Calls specifically to `search_library` | 20 | 11 | 10 |

FTS5 is the default. The C# subset went from 22 calls to 16 and the XAML subset from 26 to 12. The private-source question took two additional calls across three trials. Agent tool choices varied even on tools shared by both backends, and the six fixture prompts measure a limited workload.

The separate Merlin check runs entirely over local stdio. One unfiltered search ranked `XNumericUpDown` first with both backends. One example request identified `Text` from 222 bound instances across 52 files and found a real opening tag with precision and units. One filtered member request supplied the six properties needed to bind a decimal, set inclusive bounds, disable empty input, display units and set the requested precision. This is a three-call scripted workflow. Use `--merlin-project PATH` to repeat it locally.
