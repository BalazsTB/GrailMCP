"""Replay held-back library questions in fresh MCP-only Codex sessions. Uses Python's standard library."""

import argparse
import concurrent.futures
import contextlib
import hashlib
import itertools
import json
import os
import re
import shutil
import statistics
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FIXTURE = ROOT / "Library.MCP.Tests/Fixtures/ThemeKit.slnx"
LEDGER = FIXTURE.with_name("Ledger.slnx")

# Expected facts are private to the grader. The agent receives only the question.
CASES = {
    "cs-discovery": (
        "Our database writer needs fixed-size groups of records from an enumerable. Which library API can we reuse, "
        "what arguments does it accept, and what is its return type?",
        (r"\bBatch\b", r"IEnumerable", r"\bsize\b", r"IReadOnlyList"),
    ),
    "cs-receiver": (
        "Given a System.Collections.Generic.List<int> called values, show how to obtain groups of at most eight "
        "items with a library extension. Identify its declared receiver interface.",
        (r"\.Batch(?:<int>)?\(8\)", r"IEnumerable"),
    ),
    "xaml-resource": (
        "I need the dark theme's AccentButton style. What resource key should I use and what exact dictionary URI should I merge?",
        (r"AccentButton", r"/ThemeKit;component/Themes/Dark\.xaml"),
    ),
    "xaml-properties": (
        "On FineGauge, what is the effective Value default, does it bind two-way by default, and is the Caption default "
        "a known null or a computed value? Give JSON with fields valueDefault, twoWay, captionDefaultKnown and captionDefault.",
        (r'"valueDefault"\s*:\s*2\b', r'"twoWay"\s*:\s*true', r'"captionDefaultKnown"\s*:\s*true',
         r'"captionDefault"\s*:\s*null'),
    ),
    "cs-source": (
        "Which private method of the gauge verifies that a reading is acceptable? Quote the return expression "
        "and name its declaring class.",
        (r"IsValueAllowed", r"\(int\)\s*value\s*>=\s*0", r"\bGauge\b"),
    ),
    "xaml-instance": (
        "Show the actual FineGauge opening tag in CustomersView and its consumer-ready XML namespace declaration. "
        "Does that element set Caption?",
        (r"<kit:FineGauge", r'Value\s*=\s*"5"', r'x:Name="Reading"', r'Tag="\{Binding Value, RelativeSource=\{RelativeSource Self\}\}"',
         r"clr-namespace:ThemeKit;assembly=ThemeKit", r"Caption"),
    ),
}

LEDGER_CASES = {
    "cs-service": (
        "Which library class records a delivery receipt by tracking identifier? Give the method and the parameter type and name.",
        (r"\bJournal\b", r"\bAppend\b", r"\bGuid\b", r"\btrackingId\b"),
    ),
    "cs-event": (
        "Which interface declares the notification that a durable checkpoint is sealed? Name the event and its delegate type.",
        (r"\bICommitFeed\b", r"\bSealed\b", r"\bEventHandler\b"),
    ),
    "cs-inherited": (
        "Which interface for recovery workers lets me subscribe when a checkpoint becomes durable? "
        "Name the worker-facing interface, the interface that declares the notification and the event.",
        (r"\bIRecoveryFeed\b", r"\bICommitFeed\b", r"\bSealed\b"),
    ),
    "cs-overload": (
        "Show the actual call in the import job that writes an operator annotation. "
        "Quote the expression and cite its source as filename:line.",
        (r'journal\.Append\("operator override"\)',),
    ),
    "cs-generic-calls": (
        "How does the import job read the final confirmed record from its array? Show both call expressions "
        "already used in the job and cite the filename:line for each one.",
        (r"records\.LastConfirmed\(\)", r"SequenceChecks\.LastConfirmed<int>\(records\)"),
    ),
    "cs-no-callers": (
        "How many times does the indexed solution explicitly invoke Journal.Rewind? "
        "Verify the count and explain whether assigning it to a delegate counts as an invocation.",
        (r"\b(?:0|zero|no (?:explicit |direct |actual )*(?:calls|invocations)|never (?:invoked|called))\b", r"\bdelegate\b"),
    ),
}
CASES.update(LEDGER_CASES)


def cited_lines_match(case, answer):
    expressions = {
        "cs-overload": ['journal.Append("operator override")'],
        "cs-generic-calls": ["records.LastConfirmed()", "SequenceChecks.LastConfirmed<int>(records)"],
    }.get(case, [])
    if not expressions:
        return True
    source = (LEDGER.parent / "LedgerJobs/ImportRun.cs").read_text().splitlines()
    for expression in expressions:
        line, = (n for n, text in enumerate(source, 1) if expression in text)
        if not re.search(rf"ImportRun\.cs(?:[:#]L?|\s+line\s+){line}\b", answer, re.I):
            return False
    return True


def verified_no_calls(trace):
    if any(call.get("emptyRewindUsages") for call in trace):
        return True
    # Exhaustively inspecting the fixture's type declarations is also valid on older servers.
    inspected = {call.get("fullSource") for call in trace}
    return {"T:LedgerJobs.ImportRun", "T:LedgerKit.Journal", "T:LedgerKit.SequenceChecks",
            "T:LedgerKit.ICommitFeed", "T:LedgerKit.IRecoveryFeed"} <= inspected


def lock_output(path):
    # Leave the small lock file in place. The OS releases the lock even if the runner is killed.
    lock = path.with_suffix(path.suffix + ".lock").open("a+b")
    try:
        if os.name == "nt":
            import msvcrt
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        lock.close()
        raise SystemExit(f"Another comparison is using {path}") from None
    return lock


@contextlib.contextmanager
def local_tools(server, project, backend, notes=""):
    env = dict(os.environ, BASE_LIBRARY_SOLUTION=str(project), BASE_LIBRARY_SEARCH=backend,
               BASE_LIBRARY_NOTES=str(notes))
    process = subprocess.Popen(["dotnet", str(server)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                               stderr=subprocess.DEVNULL, env=env)
    calls = []
    request_id = 0

    def send(message):
        process.stdin.write(json.dumps(message).encode("utf-8") + b"\n")
        process.stdin.flush()

    def request(method, params):
        nonlocal request_id
        request_id += 1
        send(dict(jsonrpc="2.0", id=request_id, method=method, params=params))
        for line in process.stdout:
            response = json.loads(line)
            if response.get("id") == request_id:
                if "error" in response:
                    raise RuntimeError(response["error"])
                return response["result"]
        raise RuntimeError("MCP server exited before responding")

    def tool(name, **arguments):
        calls.append(name)
        response = request("tools/call", dict(name=name, arguments=arguments))
        result = json.loads(response["content"][0]["text"])
        if response.get("isError") or "error" in result:
            raise RuntimeError(result)
        return result

    try:
        request("initialize", dict(protocolVersion="2025-06-18", capabilities={},
                                   clientInfo=dict(name="local-workflow-test", version="1")))
        send(dict(jsonrpc="2.0", method="notifications/initialized"))
        yield tool, calls
    finally:
        process.stdin.close()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()


def verify_merlin(server, project, backend):
    """Check the three-call numeric workflow locally over stdio."""
    with local_tools(server, project, backend) as (tool, calls):
        hits = tool("search_library", query="numeric min max units", limit=3)["results"]
        rank, control = next((i, h) for i, h in enumerate(hits, 1) if h["name"] == "XNumericUpDown" and h["kind"] == "Class")
        example = tool("get_xaml_example", type=control["id"], properties=["DecimalPlaces", "EndContent"])
        names = ["Text", "MinValue", "MaxValue", "CanBeEmpty", "DecimalPlaces", "EndContent"]
        members = tool("get_type_members", typeName=control["id"], names=names, xamlSettableOnly=True)
        rows = members["declared"] + [m for g in members["inherited"] for m in g["members"]]
        properties = {r["name"]: r for r in rows}
        checks = [
            set(properties) == set(names),
            example["primaryBindingProperty"]["name"] == "Text",
            not example["missingProperties"] and bool(example["example"]["snippet"]),
            "clr-namespace:" in example["xmlns"] and ";assembly=Labman.Merlin" in example["xmlns"],
            properties["Text"]["dependencyProperty"]["bindsTwoWayByDefault"] is True,
            "less than" in properties["MinValue"]["summary"].lower(),
            "more than" in properties["MaxValue"]["summary"].lower(),
            "empty" in properties["CanBeEmpty"]["summary"].lower(),
            "units" in properties["EndContent"]["summary"].lower(),
            all(row["xamlSettable"] for row in rows),
        ]
        print(json.dumps(dict(backend=backend, local=True, rank=rank, calls=calls, complete=all(checks))), flush=True)
        if not all(checks):
            raise RuntimeError("Incomplete numeric-control evidence")


def compare_context_ranking(server, backend):
    """Compare explicit search with placing a fully matching note before code results."""
    cases = [
        ("code", "shipment tracking receipt", "M:LedgerKit.Journal.Append(System.Guid)"),
        ("code", "durable checkpoint", "E:LedgerKit.ICommitFeed.Sealed"),
        ("context", "receiving clerk initials", "dock#record-a-receipt"),
        ("context", "manifest next shift", "dock#seal-the-log"),
    ]
    def key(hit):
        return hit["id"] + ("#" + hit["section"] if hit["kind"] == "Context" else "")
    def rank(hits, expected):
        return next((i for i, h in enumerate(hits[:3], 1) if key(h) == expected), None)
    with local_tools(server, LEDGER, backend, LEDGER.parent / "ContextNotes") as (tool, _):
        def search(query, **options):
            return tool("search_library", query=query, limit=50, **options)["results"]
        for intent, query, expected in cases:
            code, notes = search(query), search(query, kind="Context")
            # Probe each term separately so alias and body matches outside the snippet count.
            eligible = set.intersection(*(
                {key(h) for h in search(term, kind="Context")} for term in query.split()
            ))
            mixed = [h for h in notes if key(h) in eligible][:1] + code
            explicit = rank(code if intent == "code" else notes, expected)
            print(json.dumps(dict(backend=backend, intent=intent, query=query, expected=expected,
                                  explicit_rank=explicit, mixed_rank=rank(mixed, expected),
                                  displaced_code=[key(h) for h in code[:3] if h not in mixed[:3]])))
            if explicit is None:
                raise RuntimeError(f"Expected explicit hit outside top three: {expected}")


def replay(executable, server, project, cases, question, backend, repeat, model):
    prompt, required = cases[question]
    config = (
        'mcp_servers.library={command="dotnet",args=[' + json.dumps(str(server)) + '],env={BASE_LIBRARY_SOLUTION='
        + json.dumps(str(project)) + ',BASE_LIBRARY_SEARCH=' + json.dumps(backend) + '},startup_timeout_sec=150}'
    )
    with tempfile.TemporaryDirectory(prefix="grail-lookups-") as directory:
        command = [executable, "exec", "--ephemeral", "--ignore-user-config", "--sandbox", "read-only",
                   "--disable", "apps", "--disable", "plugins", "--disable", "shell_tool",
                   "--skip-git-repo-check", "--json", "-C", directory, "-c", config]
        if model:
            command.extend(["-m", model])
        command.append("Use only the library MCP tools. Answer concisely. " + prompt)
        try:
            run = subprocess.run(command, stdin=subprocess.DEVNULL, capture_output=True, text=True,
                                 encoding="utf-8", errors="replace", timeout=240)
        except subprocess.TimeoutExpired as error:
            def tail(stream):
                if isinstance(stream, bytes):
                    stream = stream.decode("utf-8", errors="replace")
                return (stream or "")[-600:]
            raise RuntimeError(f"Agent session timed out for {question} ({backend}, run {repeat}): "
                               f"{tail(error.stdout)} {tail(error.stderr)}") from None
    calls, trace, other_tools, answers, errors = [], [], [], [], []
    for line in run.stdout.splitlines():
        try:
            event = json.loads(line)
        except ValueError:
            continue
        item = event.get("item", {})
        if event.get("type") in ("error", "turn.failed"):
            errors.append(str(event.get("message") or event.get("error")))
        if event.get("type") != "item.completed":
            continue
        kind = item.get("type")
        if kind == "mcp_tool_call" and item.get("server") == "library":
            calls.append(item["tool"])
            args = item.get("arguments", {})
            call = dict(tool=item["tool"], arguments=args)
            trace.append(call)
            if question == "cs-no-callers":
                for block in (item.get("result") or {}).get("content", []):
                    if block.get("type") == "text":
                        try:
                            payload = json.loads(block["text"])
                        except ValueError:
                            continue
                        if not isinstance(payload, dict):
                            continue
                        if (item["tool"] == "find_usages" and args.get("symbol", "").split(".")[-1].lower() == "rewind"
                                and args.get("language") in (None, "cs")
                                and payload.get("totalMatches") == 0 and payload.get("results") == []):
                            call["emptyRewindUsages"] = True
                        if (item["tool"] == "get_source" and payload.get("source") and not payload.get("next")
                                and not any(arg in args for arg in ("range", "cursor", "part"))):
                            call["fullSource"] = payload.get("id")
        elif kind in ("mcp_tool_call", "command_execution", "web_search", "file_change"):
            other_tools.append(kind)
        elif kind == "agent_message":
            answers.append(item.get("text", ""))
    if run.returncode or errors or not answers:
        raise RuntimeError("Agent session failed: " + (" ".join(errors) or run.stderr[-600:]))
    answer = answers[-1]
    facts = all(re.search(fact, answer, re.I) for fact in required) and cited_lines_match(question, answer)
    return dict(case=question, backend=backend, run=repeat, calls=calls, trace=trace, other_tools=other_tools,
                complete=bool(calls) and not other_tools and facts and (question != "cs-no-callers" or verified_no_calls(trace)),
                answer=answer)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server", type=Path, default=ROOT / "Library.MCP/bin/Release/net10.0/Library.MCP.dll")
    parser.add_argument("--baseline", type=Path, help="Compare a frozen server with --server on identical fixtures.")
    parser.add_argument("--output", type=Path, help="Write the per-session JSONL traces for review.")
    parser.add_argument("--resume", action="store_true", help="Use completed sessions from --output and run remaining trials.")
    parser.add_argument("--merlin-project", type=Path, help="Verify the numeric-control case locally over stdio on this Merlin project.")
    parser.add_argument("--context-ranking", action="store_true",
                        help="Compare explicit context search with a mixed top-three ranking locally over stdio.")
    parser.add_argument("--case", choices=CASES, action="append")
    parser.add_argument("--backend", choices=("memory", "fts5"), action="append")
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--jobs", type=int, default=2)
    parser.add_argument("--model", help="Use the same model for every session.")
    args = parser.parse_args()
    executable = shutil.which("codex")
    if not args.server.is_file():
        parser.error("Build the server first.")
    if args.baseline and (not args.baseline.is_file() or not args.model or args.merlin_project):
        parser.error("A paired comparison requires an existing baseline, a pinned model and the portable fixtures.")
    if args.resume and (not args.output or not args.output.is_file()):
        parser.error("--resume requires an existing --output JSONL file.")
    if args.repeats < 1 or args.jobs < 1:
        parser.error("repeats and jobs must be positive.")
    backends = args.backend or (["fts5"] if args.baseline else ["memory", "fts5"])
    if args.context_ranking:
        for backend in backends:
            compare_context_ranking(args.server.resolve(), backend)
        return
    project = (args.merlin_project or FIXTURE).resolve()
    if not project.is_file():
        parser.error("Select a project file that exists.")
    if args.merlin_project:
        for backend in backends:
            verify_merlin(args.server.resolve(), project, backend)
        return
    if not executable:
        parser.error("The fixture agent comparison requires the Codex CLI.")
    builds = {"baseline": args.baseline, "candidate": args.server} if args.baseline else {"candidate": args.server}
    fingerprints = {build: hashlib.sha256(path.read_bytes()).hexdigest() for build, path in builds.items()}
    cases = args.case or list(CASES)
    tasks = [(case, backend, run, build) for run in range(1, args.repeats + 1) for case in cases
             for backend in (backends if run % 2 else list(reversed(backends)))
             for build in (list(builds) if run % 2 else list(reversed(builds)))]
    results = []
    # Check the first session before launching the rest so an unavailable runner fails promptly.
    def execute(task):
        case, backend, run, build = task
        result = replay(executable, builds[build].resolve(), LEDGER if case in LEDGER_CASES else FIXTURE,
                        CASES, case, backend, run, args.model)
        return dict(result, build=build, model=args.model, server_sha256=fingerprints[build])
    def record(row):
        results.append(row)
        if args.output:
            with args.output.open("a", encoding="utf-8") as output:
                print(json.dumps(row), file=output)
        print(json.dumps(row, ensure_ascii=True), flush=True)
    output_lock = lock_output(args.output) if args.output else None
    if args.resume:
        completed = set()
        for line in args.output.read_text(encoding="utf-8").splitlines():
            row = json.loads(line)
            key = (row["case"], row["backend"], row["run"], row["build"])
            if key not in tasks or key in completed or row["model"] != args.model:
                parser.error("Saved trials do not match the requested comparison.")
            if row.get("server_sha256", fingerprints[row["build"]]) != fingerprints[row["build"]]:
                parser.error("The server binary changed between runs.")
            completed.add(key)
            results.append(row)
        tasks = [task for task in tasks if task not in completed]
    elif args.output:
        args.output.touch(exist_ok=False)
    if tasks:
        record(execute(tasks[0]))
        with concurrent.futures.ThreadPoolExecutor(max_workers=args.jobs) as pool:
            remaining = iter(tasks[1:])
            active = {pool.submit(execute, task) for task in itertools.islice(remaining, args.jobs)}
            failure = None
            while active:
                done, active = concurrent.futures.wait(active, return_when=concurrent.futures.FIRST_COMPLETED)
                for future in done:
                    try:
                        record(future.result())
                    except (RuntimeError, OSError, subprocess.TimeoutExpired) as error:
                        print(error, file=sys.stderr, flush=True)
                        failure = error
                if failure is None:
                    active.update(pool.submit(execute, task) for task in itertools.islice(remaining, len(done)))
            if failure is not None:
                raise failure
    if output_lock:
        output_lock.close()
    for backend in backends:
        runs = [r for r in results if r["backend"] == backend]
        def complete_cases(build):
            return {case for case in cases if sum(r["complete"] for r in runs
                    if r["build"] == build and r["case"] == case) == args.repeats}
        baseline_cases = complete_cases("baseline")
        groups = {case: [case] for case in cases}
        groups.update(all=cases, cs=[c for c in cases if c.startswith("cs-")],
                      xaml=[c for c in cases if c.startswith("xaml-")])
        if args.baseline:
            comparable = [c for c in groups["cs"] if c in baseline_cases]
            groups["previously-answerable-cs"] = comparable
            def total_calls(build, subset):
                return sum(len(r["calls"]) for r in runs if r["build"] == build and r["case"] in subset)
            def correct_count(build, case):
                return sum(r["complete"] for r in runs if r["build"] == build and r["case"] == case)
            candidate_cases = complete_cases("candidate")
            report = dict(backend=backend, newly_consistent=sorted(candidate_cases - baseline_cases),
                          previously_unanswered=sorted(c for c in candidate_cases if correct_count("baseline", c) == 0),
                          lost_consistency=sorted(baseline_cases - candidate_cases))
            if set(cases) == set(CASES):
                checks = dict(correctness_preserved=all(correct_count("candidate", c) >= correct_count("baseline", c)
                                                       for c in cases),
                              fewer_comparable_cs_calls=bool(comparable) and
                                total_calls("candidate", comparable) < total_calls("baseline", comparable),
                              xaml_calls_held=total_calls("candidate", groups["xaml"]) <= total_calls("baseline", groups["xaml"]))
                report.update(criteria=checks, meets_acceptance=all(checks.values()))
            print(json.dumps(report))
        for build in builds:
            for group, subset in groups.items():
                rows = [r for r in runs if r["build"] == build and r["case"] in subset]
                if rows:
                    correct = [r for r in rows if r["complete"]]
                    print(json.dumps(dict(group=group, build=build, backend=backend, completed=len(correct),
                        total=len(rows), calls=sum(len(r["calls"]) for r in rows),
                        mean_per_correct=statistics.mean(len(r["calls"]) for r in correct) if correct else None)))


if __name__ == "__main__":
    main()
