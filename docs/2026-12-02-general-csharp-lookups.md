# C# discovery and call-site lookups

The primary measure is how many library MCP requests an agent needs to give a correct, complete answer. A miss, a page request and each call in a parallel batch count separately. A single tool call that accepts several names counts once.

## Verified workflows

| Starting information | Evidence returned | Library calls |
|---|---|---:|
| Purpose of a service | `search_library(kind="Type")` identifies the service and matching overload. Passing `matchedMember.id` to `find_usages` returns the consumer project, file, line and snippet. | 2 |
| Exact generic extension method ID | `find_usages` returns both the extension spelling and the static spelling from another project. | 1 |
| Method name with no direct callers | `find_usages` returns zero and an empty result list. An unresolved name instead returns `found: false` and suggestions. | 1 |

The stdio tests exercise these paths on the SQLite and in-memory backends. Type search also uses inherited public event and method documentation. An event match identifies its declaring member. C# usage counts refer to explicit invocations bound by Roslyn to the selected method.

A local comparison on the same fixture illustrates the capability change. The baseline returned no type for `shipment tracking receipt` and could not resolve the exact `Journal.Append(Guid)` ID in `find_usages`. The candidate returned `Journal` with that overload as its matching member. Passing the ID back returned the single call in the LedgerJobs project.

## Agent comparison

The baseline is the SQLite server captured before the C# changes. Both builds use the same fixtures. Six original questions cover C# and XAML. Six additional questions use the non-UI LedgerKit library and its LedgerJobs consumer. They cover a service identified by behavior, an event, an inherited interface, an overloaded method, generic extension calls and a method with no callers. Expected answers stay in the grader. For call-site questions it checks the quoted expressions and source lines against the fixture.

Run each question in three fresh sessions per build using the same model. Keep failed answers in the totals. Compare calls per correct answer on C# questions that the baseline completed in every trial, and report newly consistent answers separately. Review individual traces for source navigation and XAML alongside the aggregate.

```powershell
py scripts/compare-lookups.py --baseline artifacts/general-lookups-baseline/Library.MCP.dll --server artifacts/general-lookups-candidate/Library.MCP.dll --model gpt-6.2-astra --repeats 3 --output artifacts/general-lookups-paired.jsonl
```

The output file contains the ordered library calls, arguments, answer and grade for each completed session. Use a fresh output file for a new comparison. To continue an interrupted comparison with identical builds and settings, pass the same arguments with `--resume`.
