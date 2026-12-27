[English](README.md) | [日本語](README.ja.md)

# mutation-dotnet

mutation-dotnet tests C# / .NET projects by introducing changes and checking which tests detect them. Ordinary expressions share a compilation; mutations that require a separate build are applied directly to the source.

## Why mutation-dotnet

Mutation testing can spend time compiling mutants, starting test hosts, and running unrelated tests. mutation-dotnet uses the following mechanisms to reduce repeated work:

- **Two compilation paths** — ordinary expressions share a Roslyn compilation and switch at run time. Source-only candidates such as public constants, and candidates rejected by schemata emit, are judged one source edit at a time.
  Both modes share the original build and test results across the source edits of one target. Before that build, a compiler probe loads the Roslyn next to the original build's `csc`, applies each edit to the recorded compilation with the target's source generators, analyzers and suppressors, and settles an edit as `CompileError` when it gains an error that would fail the build. When the probe reproduces the recorded `csc` output byte for byte, the probe also rebuilds the projects between the target and the tests whose output the edit changes, for example the callers of a changed default argument, and the edit is judged by swapping those assemblies into a copy beside the deployed test output, without a workspace copy or SDK build. There is one copy per `--strict-concurrency`, and the unmutated tests first run in all of them at once. If they do not all pass, for example because a test depends on the name of its output directory or on a fixed port, the edits are built instead. Edits it cannot follow to every changed assembly build incrementally in one workspace per target, and each edited document is written back before the next edit. For each target the console then prints one line with the number of source candidates, how many the probe rejected, how many were swapped and how many went to the incremental build, followed by one line per reason an edit was not swapped, with its count.
- **Two execution modes** — strict runs both the original and inactive controls. It then runs the suite once more, serially and inactive, one unit at a time and shortest first — a test, a few short tests of one class, or the whole class or collection that shares a fixture or class hook — to record the order and per-test coverage, and settles mutants in one resident worker: each covering unit runs from the same prior state as in that order, a failure is a kill, and a pass counts only if the process state returns to where it was. A covering unit that changes state even without a mutant is not run with one, but a failure in any other covering unit still is a kill. Mutants it cannot certify this way — no kill while such a unit remains, static or out-of-unit hits, fixtures or hooks shared beyond a unit — use fresh processes and the full roster. A requested detection matrix always runs every test. Review mode may use coverage and share workers without this proof.
  Strict checks one mutant at a time unless you pass `--strict-concurrency N`: a fresh process still shares files and services with its peers. The next fresh process is started and discovers its tests while the previous one runs.
- **RelationalPatternMutator** — swaps relational pattern operators and asks the compiler which swaps compile, keep a `switch` expression exhaustive and can change a result.
- **Snapshot inheritance** — previous verdicts are reused only when the whole input closure matches: the compiler arguments, every source, the referenced assemblies, analyzers and generators, additional files, analyzer config, resources, the test directory, the engine and compiler versions, and the settings. In review, a full match skips generation, baseline and mutant execution after build and target preparation; any difference re-judges the mutants. Verdicts from separate source builds also require the test project and every referenced project to be unchanged. Strict reruns its controls and a random tenth of the inherited verdicts before trusting the rest. [docs/limitations.md](docs/limitations.md) lists what the closure leaves out.

Measured in August 2026 on earlier revisions, a full run over 2,921 mutants of a real 21-module project finished in 4 minutes 21 seconds with zero compile-error mutants, and an unchanged re-run of an 18,000-mutant project short-circuited through snapshot inheritance in 32 seconds. These figures were not re-measured on the current revision. [docs/performance.md](docs/performance.md) describes how to measure.

## Requirements

- .NET SDK 10 or newer (`devenv shell` in this repository provides SDK 10). With a newer SDK alone, the tool runs on that SDK's runtime.
- On Linux the tool requires `setsid`, `/bin/sh`, and `/proc`. The build of the targets and the test processes of the single-source path run in a private process group each. Cleanup covers descendants remaining in the private process group, not processes that create a different group or session.
- Only when **building the tool from source**: a sibling checkout of [typemodeling-dotnet](../typemodeling-dotnet). Tool consumers do not need either checkout.
- Target projects: SDK-style .NET projects (verified on net8.0 and net10.0; .NET Framework is out of scope because the worker is a .NET process of net8.0 or newer)
- Test frameworks: xunit v2 (in-process front controller), TUnit / xunit v3 (Microsoft.Testing.Platform 1.x / 2.x), NUnit / MSTest (VSTest adapter run in process)

## Getting started

```bash
dotnet build Mutation.slnx
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll run \
  --project path/to/Target.csproj \
  --test-project path/to/Target.Tests.csproj \
  --output .mutation-output
```

To use a locally packed build in another repository, run `dotnet pack src/Mutation.Cli -c Release -o <feed>` in the source checkout. In the consumer, create a local tool manifest (`dotnet new tool-manifest` if none exists), run `dotnet tool install --local mutation-dotnet --source <feed>`, then `dotnet mutation run --project ... --test-project ...`. `--source` replaces every configured package source, so a package of the same name on another feed is never picked up. The package contains the engine and private `worker/` and `compiler/` payloads; no service is installed.

For a repository split into per-module projects, pass the pairs as comma-separated lists. The targets share one build and the reports are merged. A `--changed-lines` or `--mutate` run first evaluates each production project without building it and leaves out of that build the targets that cannot produce a mutant; see [Selecting by change](#selecting-by-change).

```bash
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll run \
  --project core/a/A.csproj,core/b/B.csproj \
  --test-project core/a/tests/A.Tests.csproj,core/b/tests/B.Tests.csproj \
  --output .mutation-output
```

A target that fails does not stop the others. Abandoned targets appear in the summary and in `timings.json`, and the exit code becomes 1.

## Options

| Option | Meaning |
|---|---|
| `--project PATHS` | Projects to mutate. `,` separates several |
| `--solution PATH` | A `.sln` or `.slnx`. Checks each test project against every non-test project of the solution it references directly; replaces `--project` and `--test-project`. With `--framework`, each test project is checked at those of the frameworks it has |
| `--test-project PATHS` | One test project per `--project`, in the same order, or several suites for a single subject. A detected fault counts once across suites; the separate suite reports retain their evidence |
| `--framework TFMS` | Test target frameworks, comma separated. Required for a multi-target test project. Limits compilation, not the SDK restore graph |
| `--mode strict\|review` | Default `strict`: two controls, a serial control and certified shared runs of small test units, and full-roster isolation for anything uncertified. `review` permits coverage-based selection, host sharing and explicit reuse |
| `--prior-killers-first` | Review only. Prioritize a previous killing test when the caller can attest that tests are order-independent |
| `--concurrency N` | Review worker lanes; defaults to half the logical cores. Up to N + 1 isolated mutant processes run at once: one per lane plus one started ahead. On Linux fewer run at once while the free memory does not hold that many test processes |
| `--strict-concurrency N` | Strict only. Check N mutants at once (default 1). Use it only when the tests share no fixed files, ports or databases; the engine does not verify this |
| `--configuration NAME` | Build configuration. Defaults to Debug |
| `--output DIR` | Directory for the reports, the saved verdicts and the intermediate files. Defaults to `.mutation-output`. It serves one `run` at a time: a second `run` with the same directory stops with exit code 1 before it builds, so give parallel runs a directory each |
| `--mutate GLOBS` | Globs of files to mutate, relative to the project directory. `!` excludes, `,` separates |
| `--since REF` | Select candidates from what changed since the given git ref (working tree against `REF`, plus untracked files, deletions and moves). A change that reaches the target selects the whole production scope of that target; a change that reaches nothing selects nothing. See [Selecting by change](#selecting-by-change) |
| `--changed-lines` | With `--since REF`, an explicit subset: generate only mutants whose reported line range intersects changed lines of changed production files, and record every other relation the change reaches as unanalysed. It is not an impact analysis. A diff failure fails the run; zero generated mutants pass a per-change run |
| `--break-at SCORE` | Exit with code 2 when the mutation score is below this value |
| `--operators NAMES` | Run only the named operators; also available on `reference`. `CopyOmissionMutator` omits a member copy in an initializer. `KeySelectorMutator` substitutes a dictionary entry's key for a same-typed member of its value in a LINQ key selector. Both are opt-in. |
| `--ignore-operators NAMES` | Exclude mutation operators (for example `LiteralMutator`). `,` separates |
| `--ignore-methods NAMES` | Do not mutate calls to these methods or anything in their arguments (for example `LogInformation`). `,` separates. The receiver of such a call is still mutated, and an awaited call chain is left out only when every call in it is named: `WaitAsync` alone does not hide `await SaveAsync(x).WaitAsync(token)` |
| `--validate-survivors` | Review only. Re-verify mutants that survived in a shared worker in a fresh process. Strict already certifies survivors by the walk or a fresh process; use `--recheck` there |
| `--exclude-static` | In `strict`, ignore mutants in a source-level static initialization context. In `review`, also exclude mutants observed outside tests or during initialization |
| `--with-baseline` | Reuse settled verdicts of the previous run with the same output directory, finished or interrupted, when captured inputs and settings match. This includes the verdicts of mutants judged from a separate source build. Strict still runs its controls, reruns a random tenth of the inherited verdicts (at least one), and runs everything if one disagrees. Reports from older score policies are not inherited |
| `--recheck` | Judge every executed mutant again in a fresh process with the roster reversed; a mutant whose detection flips becomes `Pending` with an "unstable" reason and leaves the score |
| `--exclude-test-trait TRAITS` | Leave out tests carrying a matching trait: from the baseline, coverage, every mutant run and the source trials. `key` matches a trait key (TUnit `[Category("Medium")]` reports the key `Medium`), `key=value` matches a key and its value (TUnit `[Property("Size","Large")]`, xUnit `[Trait("Size","Large")]`, VSTest adapter traits); matching is case-sensitive and `,` separates conditions. A mutant that only an excluded test detects is judged without it. The conditions are part of the `--with-baseline` identity, so verdicts saved with other conditions are not inherited. Source trials of a VSTest project cannot select tests and end `Pending` |
| `--omit-ignored GLOBS` | For source replay, declare Git-ignored paths that the build and tests do not read; also available on `reference`. Build outputs and the tool's own output directory need no declaration. Globs are relative to the current directory: `**` matches any number of segments, `*` stays within one, and `,` separates. An ignored entry is omitted when it or one of its ancestors matches. The engine does not verify the declaration. Example: `.devenv,.direnv,node_modules,reports` |
| `--checkpoint` | Start a run with an explicit continuation token once the inputs have been captured |
| `--resume TOKEN` | Reopen an interrupted checkpointed run with the same arguments and captured inputs; rejudge every mutant without inheriting verdicts |
| `--detection-matrix` | Run without stopping at the first failure. Record failing, planned and missing test IDs, without inheriting previous verdicts |
| `--evidence` | Write the protocol requests, worker responses and stop reasons to per-worker JSON Lines files under `reports/evidence/`. The `run.evidencePath` value selects this invocation. Includes local paths and test IDs: review before sharing. |
| `--keep-work` | Keep the build log, instrumented assembly and test-host output of a finished run. Otherwise only the reports, their linked evidence and the saved verdicts remain. A run that failed or left mutants without a verdict keeps its work and prints the directory. Checkpoint and evidence runs always keep their work. |

Reuse assumes that tests depend only on the captured compilation, test output and execution environment, with installed runtimes held fixed. Copy runtime fixture files into test output; omit `--with-baseline` for tests that read uncaptured external files, network state or time. Environment variables and the working directory participate in the identity as a hash, not as stored plaintext. Variables that only name the session a command was started from, such as `INVOCATION_ID`, `SSH_CONNECTION` and `SHLVL`, are neither passed to the tests nor part of the identity. A run that inherits nothing says whether there was no earlier save, the environment or settings differ, or the sources or tests differ. Worker assets and test data, including files under `TestResults`, participate; only the engine-owned work directory is excluded. If that exclusion would hide the test assembly, reuse is disabled.

## Reports

The run writes a console summary and three files under `<output>/reports/`:

- `mutation-report.json` — the mutation-testing report schema, viewable with mutation-testing-elements
- `mutation-report.sarif` — SARIF 2.1.0 for code-scanning tools: survived and uncovered mutants as warnings, Pending mutants as notes
- `timings.json` — per-phase and per-mutant timings for bottleneck analysis

Open an offline copy with `mutation html --report <output>/reports/mutation-report.json > report.html`. The viewer reads the saved JSON; it does not run tests or contact a server.

`engine: source` marks candidates that cannot safely be switched in the compiled assembly, including expressions in consumer-inlined constants. The run rebuilds the consumer in an isolated copy and compares original and mutated native test results. `coveredBy` is omitted when no probe exists. Missing evidence produces `Pending`, not a fabricated coverage result.
If all edits require source builds, `run` skips the inactive host. For an MTP test application the worker only discovers UIDs. The deployed test application then runs outside the worker in server mode and must report every discovered UID exactly once, passing. The unmodified control of the source trials must reproduce those UIDs and names. If the deployed control fails or omits a test, the target fails and no source builds start. Other runners retain the worker control.
Native runs of MTP applications (the deployed control, source trials and `reference`) start the test application in server mode and read each test's state from its own updates, so the test project needs no TRX extension. VSTest projects still run through `dotnet test --no-build` with the TRX logger.

The isolated copy includes tracked and non-ignored untracked files from the selected Git roots. An ignored path is not copied. It needs no declaration when it lies in an output directory MSBuild evaluated, in the `bin`, `obj` or `TestResults` of a project directory, in the directory given by `--output`, or in a directory named `.mutation-output`: a clean checkout loses those anyway. A fixture placed there by hand is not copied either. For any other ignored path the command lists it and refuses judgement. It also refuses when only the original build reads a setting above the roots, such as `Directory.Build.props`, `nuget.config` or `.editorconfig`; an outer file does not matter when the same file in the root ends the search (`root = true` in `.editorconfig`). Untracked files below `--output` are not copied even when they are not ignored. Unignore non-sensitive fixtures; declare ignored paths that the build and tests never read with `--omit-ignored` (for example `.devenv,node_modules`); move other ignored data or reports outside the source roots, or use a clean worktree. The engine takes a declaration on your word: a declared path the tests do read makes the verdict unreliable. `reference/result.json` records them as `omittedIgnored`, and they are part of the `--with-baseline` identity. When an unmatched ignored directory may contain a matching path, its entries are checked one by one, so the refusal can name a path inside it. This check does not sandbox tests or prove independence from files outside the selected roots.

To replay a candidate, use `dotnet mutation reference --project Target.csproj --test-project Tests.csproj --list`, then replace `--list` with `--mutant '<referenceKey>'`. The key identifies the document bytes and exact edit, not just a line number. `reference/result.json` records the baseline and mutated native results. See `dotnet mutation reference --help` for explicit roots and runner-specific test UID selection.
For a large project, add `--document path/to/File.cs` to either command. The path is relative to the target project directory, not the shell's working directory. Only candidate enumeration is restricted: the native build, test project and selected test roster are unchanged. Without `--document`, the catalog still covers all copied target source files.
For `reference --test-uid`, use the MTP `runtimeId` from the run report, not the display name. The original and edited test runs must both return the exact requested set of UIDs.
For `engine: source`, `sourceEvidence` points to the native result: MTP UIDs, or TRX identifiers for VSTest. When the results match the discovered roster one-to-one, `testFiles`, `killedBy`, and the detection matrix use the runtime UIDs. Equal display names do not merge tests. Source results without a verified mapping keep their `reference/trx/` IDs.

`killedBy` and `coveredBy` contain runner test IDs; `testFiles` maps them to display names. `coveredBy` is omitted if a whole-suite control reached the mutant but could not attribute that observation to a test. An empty list means no test coverage was observed, not that no tests were requested. With `--detection-matrix`, `plannedTestIds` names the requested tests, `notRunTestIds` the missing results, and `testsCompleted` the number observed.

Both files carry a `run` object that tells whether the run settled every mutant. `state` is `completed` when every target reached judgement and every mutant has a verdict, and `interrupted`, `failed` or `unjudged` otherwise (in that order of precedence): `interrupted` after a cancellation, `failed` when a target did not reach judgement for another reason (build, target location, generation or baseline failure), `unjudged` when some mutants have no verdict. `complete` is true only for `completed`; `unjudged` counts the mutants without a verdict and `unjudgedBy` splits them by cause (`notRun`, `interrupted`, `contendedTimeout`, `runnerFailure`, `unstable`, `inputsChanged`); `interruptedTargets` names the targets a cancellation stopped, `failedTargets` the targets that failed before judgement (`failureReasons` maps each to the kind of failure and its details), and `emptyTargets` the targets that reached judgement without a single mutant. Zero mutants is not a passing result, so each entry carries `built` and a `reason`: `no-changed-source` or `outside-mutate-scope` for a target left out of the build, `no-impact` when nothing changed since `--since`, `no-mutant-on-changed-lines` when the changed lines hold nothing to mutate, and `no-mutable-code` when the target, after `--mutate`, `--ignore-operators` and `--ignore-methods`, holds nothing to mutate. A mutant without a verdict has the status `Pending` and a `statusReason`. The `statusReason` of a `CompileError` mutant is the diagnostic that failed the build. It counts neither as detected nor as undetected, so it stays out of the mutation score.

Do not rebuild or clean the tested projects while a run is going. The run compares its inputs with the content it started from: the deployed test output before every verdict, and also the sources and references when it builds a mutant from source. Verdicts settled before a file was replaced stay; every later mutant is `Pending` with `unjudgedBy.inputsChanged` and the names of the replaced files, and a target whose inputs were replaced before its first verdict fails with `InputsChanged`. Editing a source file after the mutants were generated does not affect the mutants compiled into the shared assembly, and rewriting a file with the same content changes nothing. Start the run again when the files are final.

A build failure also replaces the previous report with a failed run; an earlier successful report is not left as the result of the new invocation.

Score policy 2 (`run.scorePolicyVersion`) requires passing original and inactive controls with matching test identities before a schemata mutant can be judged. If a test does not pass in either control, the target fails and none of its mutants is judged, including those that need a separate source build: a failure under a mutant could not be told from one that was there before. `failureReasons` names the tests that did not pass. Each source build also runs its own native control. A lost response or a failure without an identified test is not evidence of detection: the mutant is `Pending`, `unjudgedBy.runnerFailure` increases and an unjudged run exits with 3. A worker that exits without answering counts as detection only when the unmutated tests all pass in a fresh process and running the tests under the mutant in halves narrows the exit to one test; the mutant is then `Killed` by that test, and otherwise it stays `Pending` as a runner failure. Do not combine these scores with reports using the old policy that counted any worker exit as a kill without identifying a test.

A mutant reached while a data source is enumerated (`MemberData`, `TestCaseSource`, `DynamicData`, `MethodDataSource` and the like) can change the test identities or the number of tests. When the tests discovered under the mutant no longer contain the requested ones, or a run that requests every test finds a different number of tests, the mutant is judged again in a fresh process that runs every test discovered under the mutant. A failure there is a kill, reported under the failing test when it was requested, otherwise under the original test the mutant renamed or removed, otherwise under the failing test the mutant added (`testFiles` then lists that test too, without a `runtimeId`); a changed roster alone is not. Source edits follow the same rule. In TUnit, a hit inside a hook that runs outside a test body, such as `[Before(Class)]`, belongs to no test, even though TUnit already exposes the first test's context there; such a mutant is checked with the full roster in a fresh process, also in `review`.

For a `--since` run, `run.selection` has one entry per target: its `scope` (`full-production`, `changed-lines` or `no-impact`), the `reasons` (relation and files) that decided it, and the `unanalysed` relations an explicit `--changed-lines` subset left out.
See [Selecting by change](#selecting-by-change).

## Stopping a run

`run` handles `SIGINT`, `SIGTERM` and `SIGHUP`. The first signal cancels the run: the running workers are stopped, no further mutant is started, and the verdicts settled so far are written to `mutation-report.json` and `timings.json` with `run.state` set to `interrupted`. The mutant that was being tested when the signal arrived and the mutants that were never started are `Pending` (`statusReason` tells which), and a target that was never reached is listed in `run.interruptedTargets`. A second signal ends the process at once. Signals that arrive within one second of the first count as the same request, because `timeout` and similar supervisors deliver one stop twice. The build and the mutant generation run to their end before a cancellation takes effect.

Start with `--checkpoint` if you may need to resume. Save the `checkpoint token:` printed after build and input capture. After a signal or abrupt process termination, use the same command and output directory, replacing `--checkpoint` with `--resume TOKEN`. A missing or changed input fingerprint, different arguments, an unknown token, or a run that still holds the output directory or already finished is rejected. A process stopped before input capture does not have a usable token.

`resume: fresh-recheck` means the run kept its identity, not its verdicts. The tool cannot prove that external state such as clocks, files outside the captured inputs, or services is identical. In `strict`, it runs fresh original and inactive controls, discovers the current test roster, and tests all eligible mutants, including ones previously judged. The interrupted attempt's verdict journal or partial snapshot stays under `<output>/work/continuations/<token>/attempt-*/work/`; each attempt writes to a new directory.

`--with-baseline` is the separate way to continue without giving up what was settled. Every run saves its verdicts as they are settled, so the same command with `--with-baseline` added inherits them and tests the rest, also after an interrupted or killed run that was not started with `--checkpoint`. In `strict` a tenth of them is tested again. It cannot be combined with `--checkpoint` or `--resume`, and full-matrix runs do not inherit verdicts.

| Exit code of `run` | Meaning |
|---|---|
| 0 | Every mutant has a verdict, no target failed, and the score meets `--break-at` |
| 1 | A target failed, or the arguments or the build are wrong |
| 2 | The mutation score is below `--break-at` |
| 129, 130, 143 | The run was stopped by `SIGHUP`, `SIGINT` or `SIGTERM` (128 plus the signal number) and wrote a partial report |
| 3 | The run finished, but some mutants have no verdict (`run.state` is `unjudged`) |

A mutant whose tests exceed their time budget is not counted as detected at once. The budget is fixed from the baseline durations (twice the covering tests, or twice the whole baseline run when the tests ran in parallel and that is shorter, plus two seconds, and five seconds of grace), so a machine busier than the baseline also exceeds it. After an expiry the engine runs the same tests without the mutant in a fresh process to measure how long they take on the machine now. It derives a new budget from that time and runs the mutant once more in a fresh process; its verdict is taken if it finishes, and only a second expiry is a `Timeout`. When the control run does not finish within five times the first budget or five minutes, whichever is longer, the mutant is `Pending` with `unjudgedBy.contendedTimeout` instead of `Timeout`. On Linux the test process under a mutant also has a memory limit: twice the peak resident memory of the unmutated tests plus 1 GiB, counted as the sum of the peaks of the process and its running child processes. It stops a mutant that allocates without end. It is checked every 250 ms and is not a reservation: when the machine has less free memory than the limit, the kernel may stop a process first. Exceeding it is checked in the same way, and a second time counts as a `Timeout` whose `statusReason` names the limit. A probe-count limit is independent of time and stays a `Timeout`. Stryker.NET, StrykerJS and PIT keep the fixed deadline and leave a busy machine to a larger constant tuned by hand.

## Selecting by change

With `--since REF`, the engine classifies every changed file against the compiler inputs of the target and the paired test project. Known relations include production sources, tests, referenced projects and build inputs. A file outside those inputs is not proof of no impact: an external import or runtime fixture can still affect the tests. Unknown files and deletions therefore select the whole target, including unknown files under `bin` or `obj`.

| What changed | Selection |
|---|---|
| No changes | `no-impact`: no candidates |
| A production source, test, referenced project, build input, deleted file or file of unknown relation | `full-production`: every production file of the target that `--mutate` allows. Unchanged callers and unknown input relations cannot justify a finer scope. `run.selection[].reasons` lists the relations and files |
| The same changes with `--changed-lines` | `changed-lines`: only mutants on changed lines of changed production files, as an explicit subset. Tests, build inputs, referenced projects, deletions and unchanged callers are recorded under `run.selection[].unanalysed`, the console summary prints them, and `changed-lines` prints them after its verdict |

Before the build, a run with `--since` and `--changed-lines`, or with `--mutate`, evaluates each production project's `Compile` items with MSBuild, without building. With `--changed-lines`, a target whose `Compile` items and directory contain no changed, surviving `.cs` file is left out of the build as `no-changed-source`. With `--mutate`, a target with no `Compile` item inside the globs is left out as `outside-mutate-scope`. With both, a target stays only when it meets both conditions. A target left out is still reported, with no mutants, in `run.emptyTargets` and in the console summary, and its `run.selection` entry is computed from the evaluated `Compile` items of the target and its test project. A target whose evaluation fails is built as before. When every target is left out, nothing is built and the run ends like a run without mutants.

Selection is reported per target. An unknown file can broaden every supplied target, including when it looks like documentation. Project references come from MSBuild's evaluated `ProjectReference` graph through StructuredLogger, including transitive references, rather than assembly names or output-directory guesses. Selection participates in whole-result reuse identity. [docs/limitations.md](docs/limitations.md) lists what the classification does not see.

## Changed-line gate

`run --since REF --changed-lines` generates only mutants whose reported line range overlaps a changed line. `changed-lines` judges that report against the same `REF`: changes include the new side of the working-tree diff, all lines of untracked files, and moved or renamed files treated as deleted and added.

Changed-line mutants with `Survived` or `NoCoverage` make the gate exit 2. With none undetected, a changed-line `Pending` mutant or an explicitly `failed` or `interrupted` run makes it exit 1, even when no mutant was generated. Unknown run states are unreadable; legacy reports without `run` retain their previous interpretation.

A completed per-change run with zero generated mutants passes only for that subset; a whole-project run with zero generated mutants fails the full verification gate. Omitted impact is printed on both normal verdicts and judgement failures, so the result does not imply that unanalysed relations were covered.

For a pre-push check, pass the point where the pushed range starts, for example the merge base with the upstream branch:

```bash
base=$(git merge-base HEAD '@{upstream}' 2>/dev/null || git merge-base HEAD origin/develop)
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll run \
  --project path/to/Target.csproj \
  --test-project path/to/Target.Tests.csproj \
  --since "$base" --changed-lines --output .mutation-output/push
dotnet src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll changed-lines \
  --report .mutation-output/push/reports/mutation-report.json --since "$base"
```

| Exit code | Meaning |
|---|---|
| 0 | No mutant on a changed line is undetected, including when no mutant lies on a changed line |
| 1 | The report or diff is unreadable, or no changed-line mutant is undetected but a mutant is `Pending` or the reported run failed or was interrupted |
| 2 | At least one mutant on a changed line is undetected. Each is printed as `path:line:column status mutator: replacement` |

## Limitations

- Linux is the measured platform; Windows and macOS are not yet verified.
- In `review`, static or ambient mutants may first run in a shared worker; survivors of this pass are rechecked in a fresh process. In `strict`, such mutants start in a fresh process.
- More limits, each with its source location, are in [docs/limitations.md](docs/limitations.md).

## Contributing and security

Development conventions are in [CONTRIBUTING.md](CONTRIBUTING.md) (Japanese), and released changes in [CHANGELOG.md](CHANGELOG.md).
The documents for maintainers (Japanese) are listed in [docs/README.md](docs/README.md).
Report vulnerabilities as described in [SECURITY.md](SECURITY.md), not in public issues.

### Threat model

mutation-dotnet is not a sandbox: it builds your project and runs your tests, many times and with your permissions, as `dotnet test` does once.
It holds no secrets of its own. It protects these assets:

- The correctness of the verdicts: which mutants the report calls killed, survived, or undecided.
- Your source tree and your machine: the files, credentials, and network that a build or a test process can reach.
- The released source: the commit that each `vX.Y.Z` tag on `main` names.

It assumes these attackers: anyone who can push to this repository or move its tags, a compromised NuGet package that the tool depends on, another user of the same machine, and a project or a report file that you did not write.

| Trust boundary | Path across it | Threat | Treatment |
|---|---|---|---|
| This repository to your checkout | You check out a `vX.Y.Z` tag | A moved tag or a pushed commit that the owner did not make | Published tags never move, and a compromised version is withdrawn at once ([CONTRIBUTING](CONTRIBUTING.md), in Japanese); if you need more, pin the commit |
| NuGet to the tool | Restore resolves the dependencies when you build the tool | A dependency with a known vulnerability or replaced content | Restore checks the content hashes in `packages.lock.json`, `scan-dependencies` compares the lock files with OSV before each release, and a weekly GitHub Actions workflow scans the latest tag with read-only permissions |
| The project under test to your machine | The tool runs the MSBuild targets, source generators, analyzers, and tests of the project, some of them with mutated code | A project that runs harmful code, or a mutant that makes a test delete or overwrite the wrong files | Accepted for harmful code, because the build and the tests of that project already run with your permissions; run a project you do not trust in a container or a virtual machine. A mutant can skip the check that protects a path, so run tests that delete files or write to shared services only where the loss is acceptable |
| The test processes to the tool | A worker process reports test results over a Unix domain socket | Another user of the machine who reads or forges results | The socket and the copy of the source tree are created in directories with random names that only you can open |
| The tool to the programs it starts | It starts `/bin/sh`, and `dotnet`, `git`, and `setsid` as found through `DOTNET_HOST_PATH` and `PATH` | A replaced program on `PATH` | Accepted: whoever controls your `PATH` can already replace `dotnet` itself |
| A report to its reader | `mutation html` turns a report into a page that shows source text and test names | Markup in them that runs as script in the browser | Every value is HTML-encoded, and the page forbids scripts and external requests with a Content Security Policy |
| A report to whoever you share it with | Reports hold source fragments, file paths, and test names; `--evidence` also holds requests and responses | Disclosure of source or local paths | Environment variables and the working directory are stored only as hashes; read a report before you share it |

Out of scope, until the distribution or the system properties below change:

- An attacker who already controls your account, SDK, or compiler, because each of them can replace the tool and the tests.
- Isolation of the tests from the network, services, and files outside the build output, because the tool cannot tell which of them a test needs.
- Signed tags and reproducible builds, because the tool is used as a source checkout, not as a published binary.

## Architecture standard

The architecture standard is [architecture-standard](https://github.com/YukiIto1999/architecture-standard) (Japanese).
Conformance is always judged against the current text of the standard.
Application follows the section 適用のしかた (how to apply) in the standard's README.
The current contracts and reader-facing documents start at this README.

### System properties

The values use the vocabulary of the standard's README.

- 利用者: 不特定多数
- 権限の差: なし
- UI: ターミナル / GUI
- ロケール: 一つ
- 配布: する
- アクセス元: 同じマシン
- 呼び出し元: 同じプロセスだけ
- 実行形態: 都度起動
- 永続データ: 作り直せる
- 正本の所在: システム外
- 保存義務: なし
- 個人情報: なし
- 法令や契約の要求: なし
- 外部の利用者: いる
- 可用性の合意: なし
- 同時更新: なし
- 寿命: 継続する
- AI モデル: なし
- 金額: 扱わない
- 在庫: 扱わない

mutation-dotnet is a command-line tool that is started for one run and distributed as release tags of this public repository.
The GUI is the offline HTML page that `mutation html` writes.
The state it works on is the source tree of the target. The reports and the saved verdicts can be recreated by another run, and one run at a time owns an output directory.
Having no service and no customers to separate, it has no value for 計画停止 and テナント.

### Deviations from the standard

The reasons below were written by a coding agent and have not been confirmed by the owner.

| Default | Replacement | Reason | Review when |
|---|---|---|---|
| [ArchUnitNET](https://github.com/TNG/ArchUnitNET) checks the direction of dependencies | The project's own checks in `ArchitectureFacts`, run by `verify` | They read the source through the compiler's semantic model, so they also see `nameof`, constants, and `using` directives that leave no trace in an assembly, and they compare namespaces with directories | ArchUnitNET reads source, or the own checks miss a violation that ArchUnitNET reports |
| EffectSystem describes side effects | Ports in `application/`, implemented in `infrastructure/`, with `Result` for expected failures and `using` for release | The worker must run on the runtime of the target from .NET 8 on, and EffectSystem targets only .NET 10; the engine alone would leave two styles for the same process handling | EffectSystem targets a runtime the worker supports, or retries and compensation spread beyond the process handling |

## License

[MIT](LICENSE)
