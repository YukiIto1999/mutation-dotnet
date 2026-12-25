# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/),
and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Changed

- The check that decides whether a mutant can be compiled into the shared assembly no longer runs every analyzer over the unmutated project first. It only asks the compiler whether every type and member resolves, which took 0.3 to 0.9 seconds instead of 15 to 43 seconds of concurrent work on a 611-file project. An analyzer error that already exists in the unmutated source now sends only the mutants in its scope to a separate build, not every mutant of the project.
- A mutant whose time budget expired is re-run under a budget measured on the machine as it is now. The engine runs the unmutated tests once in a fresh process, waiting up to five times the budget or five minutes, whichever is longer, and derives the budget of the second run from that time. Until now the control had to fit the original budget, and the engine waited 30, 60, 120 and 240 seconds in turn to measure it again; when the machine was simply slower than during the baseline, every expired mutant spent those 7.5 minutes and stayed `Pending`. `unjudgedBy.contendedTimeout` now counts only mutants whose control run did not finish at all.
- `run.failureReasons` keeps the whole failure text of a target instead of its first line and starts it with the kind of the failure, for example `WorkerFailed: …`. The first line of a failed baseline names the failing tests, and the console summary prints the reason of every target whose baseline failed.
- `run.unbuiltTargets` in `mutation-report.json` and `timings.json` is replaced by `run.emptyTargets`, which lists every target without a mutant, including those that were built. Each entry has `target`, `reason` and `built`; the reason is one of `no-changed-source`, `outside-mutate-scope`, `no-impact`, `no-mutant-on-changed-lines` and `no-mutable-code`. The console summary and the HTML report show the same reasons.
- Every run compiles all C# projects its tests depend on, in one build whose restore, reference resolution and copies stay incremental. Until now a warm run reused the compiler arguments of an earlier build when the recorded evaluation and file contents matched, and otherwise built a second time with `Clean` or `--no-incremental`. The binlog does not record the evaluation reliably under load, so that match failed at random and cost a full rebuild. A warm run without any change now pays for the compilation; a run that had to rebuild takes less than half the build time (70 and 101 against 181 and 223 seconds on a seven-project solution). Compiler arguments of earlier builds are no longer kept under the output directory.
- A strict run prints how many mutants of the serial walk were sent to a fresh process and why, for example which static field a covering test changed.
- The strict walk runs the shortest tests first, by the durations of the parallel control. A mutant is settled by the first covering unit that fails, so most kills no longer wait for a slow test that happens to be listed early. If a test depends on what an earlier one left behind and fails in that order, the serial control is taken again in the listed order.
- The strict walk tells the state of the production and test projects apart from the state of third-party libraries. A test that only fills a cache or an object pool of a library no longer sends every mutant it covers to a fresh process: mutants it kills are settled in the walk, and only the ones that survive are checked in a fresh process. A mutant that changes library state no unmutated test changes gets the worker replaced. One state comparison takes 20 to 60 ms instead of 130 ms on a test project that uses Roslyn.
- The strict walk gives an unmutated step the time limit of a control run instead of the limit of a mutant, so a busy machine no longer ends the walk and sends all remaining mutants to fresh processes.
- A mutant that the strict walk sends to a fresh process first meets the short tests that reach it, up to half the duration of the suite. If one fails and the same tests pass in a fresh process without a mutant, the mutant is killed; the whole roster runs only for the others. Suites shorter than five seconds still run whole.
- A replaced worker of the strict walk skips the units that left every compared state unchanged, instead of running all earlier tests again. If a later unmutated test fails because of that, the walk stops skipping. The walk no longer gives up after a fixed number of replaced workers.
- xUnit v2 tests that use a class or collection fixture are certified by the strict walk. The class or collection runs as one unit, so the fixture lives as long as in a normal run. Until now every mutant reached by such a test went to a fresh process with the full roster.

### Fixed

- The strict walk no longer reports a mutant as survived when the state it left behind is outside the state fingerprint but makes a later unmutated test fail. The survivals of that worker are withdrawn and checked in fresh processes. A unit that kills a mutant is run once more without a mutant, and if that run fails, for example because the test only works once per process, its mutants are checked in fresh processes instead of being reported as killed. Static fields of closed generic types that appear in the metadata of the production and test assemblies are now part of the fingerprint.
- An assembly under test whose name starts like a test framework, for example `NuGet.Example`, is no longer left out of the state fingerprint.
- The state fingerprint of the strict walk tells a shared object from an equal copy. Two static fields that hold the same object, two fields that hold the same string, and production objects that refer to each other only through a library no longer look the same as equal copies. A collection that production code reaches is compared as production state even when a library holds it too. An enumerator invalidated by a change to its collection counts as changed state even after the collection is changed back. When more than two million objects are reachable, the rest is no longer treated as unchanged: every comparison counts as a change, so survivors are checked in fresh processes.
- Reading several build logs at once could mix them up, because the reader library passed its result through a static field. `reference`, which reads the log of each rebuilt mutant in parallel, could then attribute a compiler error to another mutant, and a run could stop with an unresolved target framework. The logs are now read without shared state.
- A project whose build calls the compiler more than once, for example for satellite assemblies, is located by the call that produces its own assembly.
- A build log that ends early or cannot be read fails the run with the reason, `BuildRecordUnreadable`, instead of a missing compilation of some project.
- A target whose mutants all go through the single-source path took its time budget from per-test durations that this path does not have, so every mutant got the minimum budget. The duration of the whole original run is now the basis.
- Tests that read `TRUSTED_PLATFORM_ASSEMBLIES` from `AppContext`, typically to build Roslyn metadata references, see the assemblies of their own deployment. The worker exposed the list of its own `.deps.json`, so the test dependencies were missing and the original run of such a target failed. `APP_CONTEXT_DEPS_FILES` follows the test in the same way.
- The tool and its compiler probe run where only a newer .NET SDK than 10 is installed. The probe loaded the Roslyn of the SDK that built the target into a .NET 10 process, which failed for an SDK 11 Roslyn, so every source-only candidate fell back to an incremental build.

## [0.15.0] - 2026-12-23

### Changed

- A run with `--since` and `--changed-lines`, or with `--mutate`, no longer builds the test projects of targets that cannot produce a mutant. Before the build, each production project's `Compile` items are read by MSBuild evaluation; a target with no changed `.cs` among them or under its directory, or with none inside the `--mutate` globs, is left out of the build and reported in `run.unbuiltTargets` with its reason (`no-changed-source` or `outside-mutate-scope`) and in the console summary. Building every target at once had run a large solution out of memory when only one target had changed. A target whose evaluation fails is built as before, and a target left out keeps its saved verdicts for the next run that builds it.

## [0.14.0] - 2026-12-22

### Fixed

- The strict walk no longer sends a mutant to a fresh process just because its tests match a `Regex`. Matching fills the regex's internal runner cache, which the walk counted as a change of shared state. A `Regex` is now compared by identity, so only replacing the instance counts. In a 340-mutant slice of a recognition library, mutants run in fresh processes fell from 275 to 106 and their summed time from 19.3 to 7.5 minutes, with the same verdicts.
- A fresh process that hits its deadline or exits without answering no longer sets the memory one isolated process needs. A mutant that loops while allocating can grow its process far beyond a normal run, and that size held every later isolated process to one at a time: in one full run, a 6,525-mutant target fell from 15.3 to 6.5 verdicts a minute once that happened. Only processes that answer their run count; a runaway process still delays others while it runs, through the measured free memory.

## [0.13.0] - 2026-12-21

### Changed

- A mutant whose time budget expired is no longer left `Pending` by a single slow control run. When the unmutated tests do not fit the budget in a fresh process, the engine waits 30, 60, 120 and 240 seconds in turn and runs them again; the mutant stays `Pending` with `unjudgedBy.contendedTimeout` only when none of the five control runs fits. On a shared machine another job's load can last a few minutes: in one full run, a mutant's control took 5.1 seconds against a 3.6-second budget while another session's verification ran, and that single measurement left the run `unjudged`. Assembly swaps of source-only mutants re-measure their control the same way.

## [0.12.0] - 2026-12-21

### Changed

- Isolated mutant processes are no longer capped at two at a time: each lane of `--concurrency` or `--strict-concurrency` runs its own. Each process runs slower when they overlap, but the run finishes sooner. On a 24-core machine, a target with 725 tests and 178 isolated mutants took 14% less testing time with four lanes than four lanes under the old cap, and 19% less with eight, with the same verdicts.

## [0.11.0] - 2026-12-21

### Added

- `run` reports progress through the source stages: the compiler probe, assembly swaps and incremental builds each print `N/M` lines every twentieth of their candidates and on the last one. The probe checks candidates one at a time and can run for an hour on a large target with no other output.

### Changed

- A mutant whose worker exits without answering — for example a stack overflow from infinite recursion that takes down the test host — is no longer left `Pending` as a runner failure. A shared-worker exit is retried in a fresh process; if that also exits, the unmutated tests run once in a fresh process, and when they all pass, the tests are run under the mutant in halves, each in a fresh process, narrowing to the half that exits until one test remains. The mutant is `Killed` by that test. It stays `Pending` when the unmutated run fails, when neither half exits (the exit needs tests from both halves or does not recur), or when a single requested test does not exit again on a second run. Detection-matrix rows record the narrowed test as the only failure and the others as not run.

### Fixed

- Negating a type pattern on a nested type (`x is Outer.Nested` to `x is not Outer.Nested`) no longer fails to render the source edit, which left the mutant `Pending`. The negated pattern is reparsed, so `Outer.Nested` keeps the meaning the compiler gives it in that position.

## [0.10.0] - 2026-12-20

### Added

- `run --exclude-test-trait TRAITS` leaves tests carrying a matching trait out of the baseline, coverage, mutant runs and source trials, so a suite can be judged by its fast tests while slower ones (for example `[Category("Medium")]` tests that start containers) stay in the same assembly. `key` matches a trait key and `key=value` a key and value, case-sensitively, for TUnit and other Microsoft.Testing.Platform frameworks, xUnit v2 and VSTest adapters. The baseline line reports how many tests were left out. The conditions are part of the `--with-baseline` identity: verdicts saved without them, which an excluded test may have produced, are not inherited. Source trials of a VSTest project, which cannot select tests, end `Pending` while conditions are given.

### Fixed

- The package version, `--version` and the SARIF driver's `semanticVersion` report the release version, taken from the latest release heading of this changelog. Releases 0.6.0 to 0.9.0 reported `0.6.0-dev` and `1.0.0`.

## [0.9.0] - 2026-12-20

### Changed

- Source edits the compiler probe accepts without changing the target's reference assembly are judged by swapping the target assembly in a copy of the deployed test output and running the whole passing suite in a fresh worker, without a workspace copy or SDK build. This applies when the deployed target assembly matches the recorded `csc` output, the probe reproduces that output byte for byte (including the source generator output that `csc` embeds in the PDB, the checksum algorithm `csc` applies to generated text, and warnings that `csc` would raise to errors but a suppressor removes), and no later task of the target project receives the intermediate assembly. Swap lanes follow `--strict-concurrency`; evidence is `reference/result.json` with schema `mutation-assembly-swap/1`.
- After the compiler probe, `run` prints one line per target with the number of source candidates, how many the probe rejected, how many were swapped and how many went to the incremental build, followed by one line per reason an edit was not swapped, with its count.
- The remaining source edits of a target build incrementally in the shared workspace, one build at a time, instead of copying the workspace again for every edit. The separate rerun of the original build's `csc` before each SDK build is gone, along with the `compilerBranch` field of `reference/result.json`.
- The compiler probe also runs the target's analyzers and diagnostic suppressors with the project's severities, using the same loading and scoped checks as the switching preflight. An edit that gains an unsuppressed error — a default error, or a promoted warning such as `CS8602` or an analyzer rule such as `S1144` under `TreatWarningsAsErrors` — is a `CompileError` with proof `probe`, without a workspace copy or build.
- When the compiler probe cannot judge a source edit, the report's `statusReason` keeps why (`Compiler probe unavailable`), both for an edit then judged by the SDK build and for one left unjudged.
- Native runs of Microsoft.Testing.Platform applications — the deployed control, source trials and `reference` — start the test application in server mode and take each test's result from its own updates, identified by the test UID. A test project no longer needs the TRX extension, and any TRX extension version works: the source control, source verdicts and `reference --test-uid` no longer depend on the verified 2.2.3 and 2.5.1 reporters. These runs no longer write `results.trx`; `reference/result.json` and the source evidence record each test's UID and state. VSTest projects still run through `dotnet test` with the TRX logger.
- Admitting source edits into the switched assembly takes fewer compilations, with the same verdicts. Edits in a document that already holds a promoted warning a suppressor may remove are checked one per document inside a shared compilation instead of one compilation each. The whole-compilation check of identifier-removing edits puts every edit whose replacement does not overlap another into one compilation, and rechecks only the edits a failing diagnostic is attributed to, splitting them until one remains. Source generators are rerun only for edits no other check rejected.
- Coverage runs count probe calls in per-thread slots, and per-test attribution records hits in a lock-free bit table, so concurrent tests no longer contend on one counter or lock.
- The `run` process uses the server garbage collector. Checking source edits builds Roslyn compilations on every core at once, and the single-heap workstation collector serialized that work; collecting the mutants of a large project takes less than half as long.

### Fixed

- Admitting a source edit into the switched assembly no longer depends on the run. The edited region was found by diffing syntax trees, whose result varies with Roslyn's process-wide parser cache, so the same edit was sometimes checked in its member and sometimes in its whole document, and its route between `fast` and `source` changed from one run to the next. The region now comes from the text change the edit recorded.
- Analyzers with symbol actions are run on every declaration of the outermost type containing the edit, including `partial` declarations in other files. A type-level rule such as Sonar S3459 (unassigned auto-property) reports on a property outside the edited constructor, and that error, which fails the real build, was dropped, so removing the only assignment of such a property could be admitted and end `Killed` or `Survived` instead of being rebuilt from source.

## [0.8.0] - 2026-12-16

### Changed

- TUnit `[Explicit]` tests are left out of the test roster, as in a plain `dotnet test` run. Controls and mutant runs no longer execute them, so a mutant that only an explicit test detects is `Survived`, a failing explicit test no longer fails the run, and a suite of explicit tests alone fails as having no tests. An explicit test is recognized by `[Explicit]` on its test method or on its test class, including a base class. On TUnit versions whose pre-filter roster is verified, a disagreement with TUnit's own classification fails the run as a roster mismatch.

## [0.7.0] - 2026-12-15

### Added

- `run` and `reference` accept `--omit-ignored GLOBS`, declaring Git-ignored paths that the build and tests do not read. Source replay omits a matching ignored entry without regeneration proof instead of ending `Pending` with an `inputs` refusal; undeclared ignored paths are still refused. Globs are relative to the current directory and support `**` and `*`, so `.devenv,node_modules,**/bin,**/obj` covers a devenv checkout with many projects. The declaration is part of the `--with-baseline` identity and is recorded as `omittedIgnored` in `reference/result.json`.

### Fixed

- `BinaryOperatorMutator` parenthesizes an operand that would regroup under the stronger replacement operator, so `a || b || c` mutated at the outer `||` is shown and replayed as `(a || b) && c`. Such mutants previously had no single source edit and ended `Pending` whenever they needed source replay.

## [0.6.0] - 2026-12-15

### Added

- `run --checkpoint` issues a token for explicit continuation with `--resume TOKEN`. It verifies the invocation and captured inputs, rejects finished runs, and preserves interrupted attempt journals. Strict continuation runs fresh controls and rejudges all mutants; it does not inherit verdicts.
- `run` and `reference` accept `--operators NAMES`. The opt-in `CopyOmissionMutator` removes a single direct member copy while preserving construction and the other assignments.
- The opt-in `KeySelectorMutator` tests LINQ-to-Objects code that may confuse a dictionary key with a same-typed member of its value. It leaves element selectors and `IQueryable` queries unchanged.
- The opt-in `CancellationForwardingMutator` replaces a forwarded `CancellationToken` parameter with `CancellationToken.None` without changing the callee or evaluating a token getter.
- The opt-in `BranchBodyRemover` empties a compound `if` or `else` body without suppressing condition evaluation or running the opposite branch. It excludes unreachable branches, iterator yields and removals that break definite assignment or return flow.
- The default `BlockBodyRemover` empties a `for`, `foreach` or `catch` body that has at least two statements, keeping the loop header and the catch type and filter. It skips `while` and `do` bodies, `for` loops without a condition or incrementor or with a constant `true` condition, unreachable bodies, iterator yields, preprocessor directives and removals that break definite assignment or return flow.
- The default `StringEmptyMutator` follows Stryker.NET's string-empty mutations: `string.Empty` becomes `"MUTATED"`, `string.IsNullOrEmpty(x)` becomes `(x != null)` or `(x != "")`, and `string.IsNullOrWhiteSpace(x)` additionally becomes `(x.Trim() != "")`. Only members that resolve to `System.String` are mutated; constant or non-`string` arguments and replacements that do not bind in place are skipped.
- Reproducible mutants in `mutation-report.json` carry a `sourceEdit` with the input file's SHA-256, UTF-16 start and length, and untruncated insertion text. `location` and `replacement` remain display fields. Library users now import `SourcePatch` from `Mutation.Domain` instead of `Mutation.Infrastructure.Roslyn`.
- `NullCoalesceMutator` can reverse `left ?? right` when both operands have the same type and the right operand may be null. This exposes missing tests for which value wins when both are present. Repeating the same member access or call on both sides does not produce a priority mutant.
- Conditional LINQ and string method calls such as `items?.First()` and `holder?.Name.StartsWith("x")` can now produce method-pair mutants. The replacement must bind to the same declaring and return types; null short-circuiting is preserved.
- `InitializerMutator` can empty a declared array and omit an object initializer without dropping constructor arguments. `StatementRemover` can omit loop exits, iterator yields and standalone throws when the resulting control flow still compiles.
- `StatementRemover` also removes `continue` and valueless `return` statements when execution would reach a different statement or another loop iteration. A jump that already falls through to its target, such as a trailing `return;` in a method or lambda or a trailing `continue;` in a loop body, or one followed by the same exit, does not produce a mutant; removals that break definite assignment or switch fall-through are still rejected.
- `IsPatternNegationMutator` now negates a qualified constant pattern such as `standing is AssigneeStanding.Unknown` without treating the enum member as a type.
- Linux strict runs can use the MTP application's own dependency graph. Set `MUTATION_MTP_BWRAP` to the absolute path of `bwrap` to mount the selected target DLL at its original deployment path without writing to the test output. Declared MTP applications now use their own runtime configuration for worker execution and discovery.
- Static initialization tracking no longer moves an initializer's value into a delegate: the value is evaluated as an argument inside the original static constructor, so reflection during initialization retains the original containing method in every mode. Strict runs of MSBuild-identified MTP applications with `--detection-matrix` collect suite-wide reach without static instrumentation; strict MTP walks track static initialization like the other runners. Source replay no longer instruments static initialization merely to enumerate edit keys.
- `run --solution PATH` (`.sln` or `.slnx`) checks every pair of a test project and a non-test project of the solution that it references directly. Test projects are those MSBuild evaluates with `IsTestProject` or `IsTestingPlatformApplication` after restoring the solution; projects no test project references are not mutated. It cannot be combined with `--project` or `--test-project`.
- Every run also writes `reports/mutation-report.sarif` (SARIF 2.1.0). Survived and NoCoverage mutants are `warning` results and Pending mutants `note` results, located relative to the `PROJECTROOT` base URI; killed, timed-out, compile-error and ignored mutants are omitted.
- `run --recheck` judges every executed mutant a second time in a fresh, pre-activated process with the roster reversed. A mutant detected in one run and not the other becomes `Pending` with an unstable reason (`run.unjudgedBy.unstable`); a recheck that does not settle also leaves it `Pending`.
- `run.selection` in `mutation-report.json` and `timings.json` records, per target of a `--since` run, the scope (`full-production`, `changed-lines`, `no-impact`), the relations that decided it, and the relations an explicit `--changed-lines` subset left unanalysed.
  The console summary prints one line per target, and `changed-lines` prints the unanalysed relations after its verdict, so a per-change pass is not read as an analysis of the affected scope.
  `ChangedLines.Deleted`, `ChangedLineVerdicts.Unanalysed` and `RecordedReport.Unanalysed` carry the new information to library callers.
- `tests/e2e/medium/reuse/verify-reuse.sh` and `tests/e2e/medium/impact/verify-impact.sh`, part of `verify-push`, exercise reuse invalidation by environment, build settings, another source, tests and execution options, plus test-only, configuration, deleted-file and unknown-input selection with and without `--changed-lines`.

### Changed

- Runs with `--mutate`, `--operators`, `--ignore-operators` or `--ignore-methods` keep their snapshot and mutated assemblies under `selections/<key>/` of the output directory, keyed by those options. Switching between option sets no longer overwrites the other run's snapshot, so `--with-baseline` reuses verdicts for each set.
- A target for which no mutant was generated no longer runs its baseline tests; it is reported with no mutants and no test results.
- `--validate-survivors` is rejected in strict mode: strict survivors are already certified by the walk or judged in a fresh process, and `--recheck` covers instability. Review keeps it.
- Each mutant in `mutation-report.json` records `proof`: `walk`, `isolated`, `shared` (review's unproven shared worker), `probe`, `source`, `compiler`, `coverage` or `inherited`, naming how its verdict was established.
- `--with-baseline` now works in strict mode. Strict still runs both controls and the serial walk control, inherits per-mutant verdicts only when the input closure and the covering tests of the walk control match, reruns a random tenth of the inherited executed verdicts (at least one), and runs every inherited mutant if one disagrees.
- `strict` settles xUnit v2 mutants in one resident worker instead of a fresh process per mutant. After the two controls it runs every test serially and inactive to record the order and per-test coverage, then walks that order: each covering test runs from the same prior state, a failure is a kill, and a pass counts only if the process state — static fields of the target, the test assembly and third-party assemblies the target can use, environment, culture, the test directory and a private temporary directory — returns to where it was. Covering tests that change state, static or out-of-test hits, shared class or collection fixtures, and failed steps send the mutant to the previous full-roster isolation; a failing inactive test stops the walk. Mutants that neither control reaches are `NoCoverage` without a run. On FluentResults the verdicts of all 508 mutants matched the previous strict run while the strict run took 51 s instead of 555 s. Workers accept a new `step` request and report `supportsStep`; library callers pass the `BaselineProfile` to `IWorkerRuns.ExecuteAsync` instead of its roster.
- `--detection-matrix` returns exit 3 if any target lacks requested test outcomes, even for a single suite with a confirmed `Timeout`. The verdict and score remain available; `run.complete` no longer implies success for an incomplete matrix. Library callers set `MutationRunResult.DetectionMatrixRequested` rather than passing a separate flag to `SuiteAggregation.Merge`.
- On supported TUnit versions, a strict full-roster detection matrix retains test outcomes received before an isolated worker stops. The optional `interruptedMatrixRuns` report field lists `passedTestIds` and `failedTestIds` separately for each `runId`. These observations neither turn a timeout into a test kill nor complete a matrix across retries.
- Full-roster xUnit v2 controls and isolated runs honor the deployed test assembly's collection parallelism. Per-test coverage, certified shared runs, and hit-budget runs remain serial.
- With a single lane, the next fresh-process worker starts and discovers its tests while the previous mutant runs; tests of two mutants still never run at once. Theory data enumerated during discovery can run alongside the previous mutant's tests.
- The certified walk also covers NUnit and MSTest through the VSTest adapter and Microsoft.Testing.Platform applications. It walks one test class at a time — TUnit sessions run with `--maximum-parallel-tests 1`, other MTP frameworks one test per session — so class fixtures, `OneTimeSetUp` and `ClassInitialize` keep their batch lifetime. Tests under an NUnit `SetUpFixture`, in assemblies with MSTest `AssemblyInitialize` or TUnit assembly or session hooks, and in classes with shared `ClassDataSource` or `DependsOn` keep full-roster isolation. On TypeModeling's `Unit.cs` and `Result.cs` (TUnit) the verdicts of all 54 mutants matched fresh-process strict, and the 37 switched mutants took 3.6 s instead of 641 s. Workers report `walkUnits` instead of `executionOrder`, and `step` carries `testIds`.
- `run --strict-concurrency N` lets strict check N mutants at once: N certified walkers split the mutants and each walks every unit, and fresh-process checks use N lanes. Use it only when the tests share no fixed files, ports or databases; the default stays 1.
- Source edits of one target share the original build and test control in strict mode too, as review already did; strict's switched mutants already used one control per target. Before any edited build, the original build's own `csc` reruns as a fresh process with the recorded arguments and working directory for each edit; an edit it rejects with errors on lines of its sources is a `CompileError` without an SDK build. Accepted edits, failures without a source position, and documents whose file name appears in any other target or task of the original build log (except a few SDK tasks and items that only pass names) keep the SDK build. On TypeModeling's `Unit.cs` and `Result.cs` all 15 compile errors were settled this way, the strict run took 146 s instead of 681 s, and all 54 verdicts matched fresh-process strict. A source edit's `result.json` records `compilerBranch`.
- Before the shared original build, source edits go to a compiler probe: a separate process that loads the Roslyn next to the recorded `csc`, opens the recorded compilation, applies the edit to the user's tree and reruns source generators. An edit whose document gains an error that no diagnostic suppressor of the target can remove and whose ID appears in no source text — a default error or a promoted warning such as `CS8602` under `TreatWarningsAsErrors` — is a `CompileError` without a workspace copy or build; its evidence is `reference/probe.json` and its proof `probe`. The probe does not run analyzers, so analyzer-only rejections still use the compiler branch. When every source edit is settled this way, the original build and test control are skipped.
- Strict runs with `--detection-matrix` skip the serial walk control, which the matrix never uses.
- Workers use the deployed suite's runtime configuration, including for xUnit v2 and VSTest assemblies. The CLI still needs .NET 10; the worker can execute on .NET 8. MTP in-process execution additionally requires `Assembly.SetEntryAssembly`.
- Before switching an edit at runtime, `run` checks its effective compiler and analyzer diagnostics, including project suppressors, additional files and per-file severity. If diagnostics reject the edit, generator output changes, or a compiler extension fails to load, the same edit goes to the ordinary SDK build. The preflight does not itself establish a compile verdict.
- The preflight no longer analyzes the whole project for every edit. It runs only analyzers whose diagnostics can become errors under the project's settings, on the edited member or document; analyzers with compilation-end or symbol-end actions and compiler warnings for unused fields run on the whole compilation only for edits that remove an identifier. The unmutated whole-project check runs once, alongside the per-edit checks. On FluentResults, Tec and Tcs.Ocr the routing of every edit matched the previous full check, while mutant generation on two CPUs took 12.7–12.8 s instead of 85.6–91.8 s, 29–30 s instead of 57–73 s, and 97–100 s instead of 342–472 s.
- Edits confined to a member are now preflighted together: one compilation holds one edit per member, and each member's own diagnostics route its edit. Edits whose member shows a diagnostic outside its span or a suppressible error are rechecked alone, and generator output is still compared per edit. On FluentResults the routing of all 521 edits was unchanged and mutant generation on two CPUs took 9.7–10.6 s instead of 12.2–12.6 s.
- Replacing the last read of a variable no longer forces a clean SDK build merely because the read disappeared. The actual project's compiler, suppressors, generators and analyzers determine whether the edit can take the switching path.
- Library callers now await `WorkerClient.StartAsync` instead of calling `WorkerClient.Start`. On Linux, mounted MTP workers retain parent-death protection without being killed when a thread pool thread retires.
- For source-only MTP targets with verified TRX reporters, the worker discovers the original UIDs but no longer executes the baseline tests. The deployed test application supplies the control; a failed or incomplete control stops source builds. The report retains the original runtime UIDs for replay.
- Source replays through xunit.runner.visualstudio 2.4.5 reuse the matching xUnit v2 test IDs rather than reporting a second test roster. A changed name at a matched ID or a duplicate TRX ID leaves the replay unjudged.
- Score policy 2 distinguishes a failing baseline or worker crash from a mutant killed by an identified test. The report correlates runner test IDs with `testFiles`; use `plannedTestIds` rather than `coveredBy` for requested matrix tests.
- `run` defaults to `--mode strict`: original and inactive controls, then certified shared runs for xUnit v2 and fresh full-roster workers for anything uncertified; a detection matrix always retains the full roster. Use `--mode review` for uncertified coverage selection or `--with-baseline`. The earlier static proof that let verified stateless xUnit 2.9.3 integer tests share a worker is removed; the certified walk covers those suites.
- A full-roster isolated run refuses to report survival or lack of coverage when a mutant changes which test cases are discovered, including additional theory rows.
- Strict runs on supported TUnit versions check the pre-filter roster in the active worker before accepting a first failure or a complete matrix. Unsupported runners keep independent discovery. When ordinary and explicit tests are mixed, the worker requests the missing explicit UIDs separately rather than treating absent results as passes.
- In `review`, supported TUnit runners attribute coverage by asynchronous test ID. They verify the original roster before filtering in the inactive session, without rediscovering and splitting ordinary tests across workers. Missing explicit tests still require a separate request. Hits without a test context retain full-roster isolation. Strict test selection is unchanged.
- On Unix, worker-based discovery and execution of an MSBuild-identified MTP application can use a private socket directory under `XDG_RUNTIME_DIR` when the default temporary path is too long. An explicit `TESTINGPLATFORM_PIPE_DIRECTORY` and `TMPDIR` are left unchanged.
- An MSBuild-declared MTP test executable is also the managed entry assembly during worker discovery and execution. MSTest applications no longer appear to contain zero tests just because they ran inside the worker. Discovery uses the run's configured results directory.
- Strict runs no longer start multiple unknown mutants' tests against the same external resources at once.
- Source-only candidates and schemata emit failures use a single source edit and rebuild the consumer. `reference --list` and `reference --mutant KEY` expose that path directly, including native baseline and mutant test results.
- Single-source replay leaves a mutant unjudged if an extra native test runs, even when a test from the original roster also fails. Such a run cannot establish a complete detection matrix.
- `reference --test-uid` accepts textual MTP test IDs with the verified 2.2.3 and 2.5.1 TRX reporters, without matching tests by display name.
- When `run` sends a single edit to source replay, it re-enumerates only the selected document and operator. It still verifies the exact candidate key and rebuilds all consumer dependencies; `reference --list` remains a full catalog.
- `run --mode review` builds and tests the original once for multiple source-only edits of one target. Each edited build still starts from pristine sources in the original working path, without retaining outputs or test state from another mutant.
- When `run` also has a worker baseline, a source replay with a different native baseline count cannot establish a verdict. With MTP the verified TRX reporter must also establish equality of the test IDs; a missing or unrecognized mapping leaves the mutant pending.
- Instrumentation preserves compilation order across partial types. Source generators see the SDK's global and per-file analyzer options, including metadata on additional files.
- Source replay reads MSBuild evaluation events instead of constructing a second full binlog tree to verify ignored inputs. Truncated or ambiguous output-path evidence cannot authorize an omission.
- For a successful single-source SDK build, `reference` and `run` select the target and test assemblies from evaluation and compiler events without loading the entire build log into memory. Both builds and their native tests still run; a missing successful build end is not evidence of a usable assembly.
- `reference --list` and `reference --mutant KEY` accept `--document PATH` to enumerate candidates in just one copied target source file, without restricting compilation or test execution.
- A failed emit now preserves compiler diagnostics and unnamed syntax trees in `failed-sources` instead of attempting to overwrite the directory.
- Test projects can be paired with an explicit target framework or combined into suites for the same subject. The aggregate counts each identified fault once; use the companion suite reports for raw test IDs and source evidence.
- Explicit target framework selection runs inside the SDK build rather than starting a separate `dotnet msbuild` for each suite.
- Interrupting an SDK build stops its process tree rather than waiting for compilation to finish. The run reports an interruption, not a killed mutant.
- Explicit selection leaves a single-target project's own framework in place, so it does not force a test framework onto an analyzer-only reference. For native source replay, call `IReferenceBuilds.BuildAsync` rather than the removed `ReferenceBuilds.BuildArguments` helper.
- Source replay now takes the native runner and test assembly path from the build that produced the assembly. Projects whose next evaluation changes the assembly name no longer lose a valid MTP target. Library callers should use `IReferenceBuilds.BuildAsync` and its `ReferenceBuild.Launch` result instead of `ReferenceBuilds.ParseProperties`.
- A successful normal build can supply compiler inputs for later incremental builds. An unrecognized evaluation, changed input or mismatched output falls back to a rebuild; this cache does not reuse verdicts.
  Build capture refuses non-SDK analyzers even if they supply no generator. A capture for one evaluation of a referenced project cannot stand in for a missing capture for a different configuration of that project.
- For a single suite, an incremental build can use SDK `Clean` on a known missing reference and then rebuild from the original entry point. The new binlog must confirm every requested compiler invocation. Custom build steps and unconfirmed recovery retain full rebuild. `IBinlogBuilds` adds `RefreshAsync`; `ILocateTargets.FromBuild` returns a `BuildInspection`.
- Added semantic LINQ substitutions, pattern negation and combinator mutations, checked-expression removal, and regex literal mutations.
- Added null-coalescing assignment, shift and bitwise directions, signed unary operators and complement removal. A valid edit that changes the expression type can use a source build without changing overload resolution in the original program.
- The CLI and isolated worker payload can be installed together as one local .NET tool. No registry publication is implied.
- On success, ordinary strict runs reclaim their private intermediate files. Use `--keep-work` for the previous diagnostic layout. Extensions implementing `IMutantSource` receive a `RunLayout` and cancellation token; `INativeTestRuns` also receives the optional directory for published native results.
- `html --report PATH` renders a saved mutation report as a self-contained HTML document on stdout. It needs neither a network connection nor a test host.
- Development verification entries are split by purpose: `verify` is the in-progress check, `verify-push` is acceptance, run once per candidate on the `HEAD` commit in a dedicated worktree next to the repository, and `mutation-select` and `mutation-full` are analyses run at low priority. `regression-full` and `verify-full` are removed, because acceptance already runs every check without selecting by change. `tiergate.json` is removed; each entry carries its run limit in its command in `devenv.nix`. `mutation-full` now takes the question it answers as its one argument, runs only on a commit with a clean working tree, and stops at 5 hours.
- `mutation-select` no longer falls back to the merge-base with the default branch when it has neither a record of a completed analysis nor an upstream. It uses the HEAD at that moment as the base and records it in `.mutation-output/select/analyzed-commit`, so later runs measure from that commit even if the first run does not finish. Going back to the default branch made the first run analyse every change since the branch point instead of the changes since the previous analysis. `selection.json` states in `baseSource` and in the first entry of `unanalyzed` that source before that HEAD is out of scope of the selected analysis; a question that needs it is answered with `mutation-full`. A base that could not be decided no longer fails the run, because HEAD is always the last choice; `diff-failed` remains for a diff that cannot be read.
- Breaking for scripts that call `run --since REF` without `--changed-lines`: it used to mutate only the files whose content changed. It now selects the whole production scope of every target that a change reaches (a production source, the paired tests, a referenced project, a build input, a deletion, or an unknown input anywhere in the repository) and nothing for a target that no change reaches, so such a run mutates more files and takes longer. Use `--changed-lines` for the explicit subset of changed lines of changed production files, which does not widen and records the relations it leaves unanalysed under `run.selection[].unanalysed`, or `--mutate` globs to narrow the scope by hand. `run.selection` and the console line that starts with `選別` report the scope that was chosen.
- Breaking library API: generation and judgement now belong to one core context, with `Mutation.Domain`, `Mutation.Application` and `Mutation.Infrastructure` namespaces instead of two coupled contexts and shared business types.
  `BuildCore.Create()` returns `MutationApi`; call `Run.ExecuteAsync(RunRequest, ...)` or `ChangedLines.Execute(...)`.
  The forwarding `MutationTesting` facade, flat `MutationRunOptions`, duplicate target/selection carriers and caller-supplied fingerprint string are removed.
  `PreparedTarget` owns its generation input; preparing the same project again no longer overwrites an earlier target's selection.

### Fixed

- Tests that use a package's runtime-specific assets, such as a native library under `runtimes/<rid>/native` (for example Microsoft.ML.LightGbm), no longer fail the baseline in the worker. The worker resolves managed and native dependencies from the test's `deps.json`, as the test's own run does, and falls back to the test output directory only for assemblies the file does not list.
- A mutation run no longer leaves files in the temporary directory for the workers it stops. A worker that has answered is asked to exit by closing its request pipe and is killed only when it has child processes or has not ended within 5 seconds, so exit-time cleanup of the tests (`AppDomain.ProcessExit` handlers) runs; Microsoft.Testing.Platform discovery likewise asks the test executable to exit instead of killing it. Workers, the builds that a cancelled run stops, the dotnet commands that `reference` runs, the compiler probe and their descendants start with `DOTNET_EnableDiagnostics_IPC=0` and `DOTNET_EnableDiagnostics_Debugger=0`, so a process killed at its deadline or on cancellation leaves no `dotnet-diagnostic-*` socket or `clr-debug-pipe-*` pipes in `$TMPDIR`. A debugger, `dotnet-trace` or `dotnet-dump` attaches to them only when those variables are set in the environment of the run.
- The compiler branch no longer falls back to an SDK build when csc prints more than the captured output tail, for example the `info SP0001` lines that diagnostic suppressors report for every suppression. Error lines are now collected in full, up to 10,000. On Tcs.Ocr all three compile errors had fallen back this way.
- MSTest walks no longer send every mutant to full-roster isolation: the VSTest adapter's results directory, which MSTest creates on its first run, now lives in a worker directory outside the compared temporary directory.
- TUnit walks no longer send every mutant to full-roster isolation because the first session replaced the console writers and trace listeners: each walk worker first runs a session that requests no test. In the serial control, hits outside a test's execution context, such as data source enumeration that TUnit performs once per process, send the mutant to isolation.
- `review` activates mutants reached during static initialization before loading the target, even if ordinary calls also cover them. Detection matrices no longer attribute failures from an already-initialized host to those mutants. Expression-bodied static constructors and void module initializers are tracked like block bodies. Use `MutantExecution.Isolated` instead of `ResidentThenIsolated`; matrix rows come from one execution, not `DetectionRows.Merge`.
- `review --validate-survivors` now confirms a shared-host survivor against every baseline-passing test in a fresh worker, not just tests that reached the mutant. These confirmations run one mutant at a time. This can take longer and can expose failures in tests that observe state left by another test.
- A literal replacement that erases the last read of a local or query range variable goes through the project's ordinary single-source build. The unused variable is visible to project analyzers there; a failing test in the instrumented program alone no longer counts as a kill for that edit.
- Before using a switched mutant, `run` checks the ordinary edit under the captured C# diagnostic options. A source error routes the same edit to the project's native build, including when the instrumented site would have had no coverage. This check is not a replacement for project analyzers or build targets.
- A source edit rejected by the project's own analyzer policy is now `CompileError` rather than unjudged (`Pending` in `run`, exit 3 in `reference`; `reference` now exits 4). Examples include an unused-parameter rule escalated by `TreatWarningsAsErrors`. Every error must be recorded by `Csc` at a line of a source passed to that compiler, and its compiler arguments must match the successful unmutated build. The error code is not consulted. A `CS` code without a source location, such as a missing reference (`CS0006`) or a generator failure (`CS8785`), now leaves the mutant unjudged instead of `CompileError`, as do an analyzer exception (`AD0001`), a task-located error, any error outside the compiler, or one such error beside source errors. Implementations of `IReferenceBuilds.BuildAsync` receive the unmutated build's binlog as `control`.
- On Unix, target selection no longer treats compiler reference paths that differ by case as the same DLL. A project built alongside the test but not referenced by it can no longer receive another assembly's kills through that path match.
- `run` no longer reports kills from replacing a different implementation deployed by a custom build step. It verifies the deployed subject against the compiler output before instrumentation; use `reference` to exercise the build step with a single source edit.
- Source generators can load dependencies listed later in the compiler arguments, including DLLs in other directories. Previously a normal SDK build could succeed while mutation compilation failed on a type supplied by the generator.
- `StatementRemover` deletes statements from a block or switch section instead of inserting an empty block that analyzers can reject. Embedded statements retain a block to preserve `else` binding. Reference keys for list deletions change; generate them again with `reference --list`.

- The native source oracle refuses to judge when a Git-ignored fixture or other ignored input cannot be accounted for. An ignored path under `bin` or `obj` is not assumed to be generated: it must be reproduced at an evaluated output location by the clean baseline build.
- A failed worker, unknown outcome, failed host initialization or lost response without an attributable test failure leaves the mutant `Pending` with `unjudgedBy.runnerFailure` and a `statusReason`. Pending mutants do not enter the score. The CLI exits with 3 for an otherwise successful but unjudged run; `changed-lines` does not pass a pending changed-line mutant. An identified test failure can still establish `Killed`, and a confirmed deadline can establish `Timeout`. Cancellation discards the in-flight result.
  Library callers handling all `UnjudgedCause` cases must handle `RunnerFailure`; `TargetResult.RunnerFailureCount` and `MutationRunResult.RunnerFailureCount` report the affected counts.
- A run in which a target failed before judgement (build, target location, generation or baseline failure) is no longer reported as complete. `run.state` is the new value `failed`, `run.complete` is false, and `run.failedTargets` names the targets, even when no mutant is `Pending`; a cancellation still takes precedence (`interrupted`). The exit status was already 1. Scripts that read `run.state` must accept `failed`. Library callers see `MutationRunResult.FailedTargets`.
- Both whole-result reconstruction and per-mutant inheritance require the same `ReuseIdentity`: compiler inputs, referenced assemblies, generators, resources, test runtime assets, dotnet host, the complete worker deployment, engine/compiler assemblies, runtime/environment description and structured settings.
  Worker runtimeconfig, deps and dependency files are included, as are test files under `TestResults`.
  Only the engine-owned work directory is excluded; if it contains the test assembly, reuse is disabled.
  The host is captured once per run and used for actual worker launches; common identity inputs are refreshed for every run rather than cached for the process lifetime.
  JSON preserves settings-array element boundaries, avoiding collisions between one comma-containing item and two items.
  Missing inputs disable both reuse paths. Snapshots with unsettled mutants keep the closure identity, but no whole-result fingerprint.
  Library ports use `IFingerprints.Capture` and `Compute`; prepared targets, verification and snapshot requests carry the paired `ReuseIdentity`, while persisted snapshots retain `ClosureIdentity`.
- Reuse identity also includes the process environment, working directory, runtime identifier and OS version. Environment names and values are hashed, not stored as plaintext. Tests depending on uncaptured external files, network state or time must run without `--with-baseline`.
- The current `CompileError`, `NoCoverage` and `Ignored` classification now wins over an inherited verdict. An inherited verdict could overwrite it, and the inherited count included mutants that were not run.
- `--since` no longer treats a diff without production sources as no change.
  Tests, build inputs, referenced projects, deletions and unknown input relations select the target's whole production scope.
  Files outside known compiler inputs are not assumed unrelated: external imports and runtime fixtures may live there.
  Unknown files under `bin` or `obj` are treated the same way; directory names do not prove absence of runtime inputs.
  Unchanged callers cannot be selected at a finer grain, so a production change also selects the whole target.
- Project dependencies come from StructuredLogger's evaluated MSBuild `ProjectReferenceGraph`, including transitive references, rather than assembly names or guessed output layouts. Referenced projects whose compilation was skipped are recovered by a `--no-incremental` build. Library callers see `TargetGraph.UnbuiltProjects`, `LocatedTarget` as the result of `ILocateTargets.Locate` and `PreparedProject.Graph`; binlog parsing is now internal to the target-location implementation.
- Untracked files are collected from the repository root rather than the production project's directory, so new tests, shared inputs and runtime fixtures outside that directory participate in `--since` selection.
- A global build failure replaces stale successful reports with `failed`, `complete: false` and all failed target names before returning the original failure; cancellation still takes precedence.
- The changed-line gate refuses explicitly failed or interrupted runs even when no mutant was generated, rejects unknown run states, and retains omitted-impact diagnostics on failure.
- Direct apphost launches resolve a shared dotnet host for both MSBuild and workers rather than recursively launching the CLI.
  The existing verdict-category E2E now starts the apphost with `DOTNET_HOST_PATH` unset.
- Snapshot-reuse regression cases now change compiler settings and the process environment separately, so either invalidation path must work independently.

## [0.5.0] - 2026-11-16

### Added

- Versioned maintainer documentation under `docs/`, describing the current architecture, limitations and performance measurement procedure. Plans, investigations and experiment results belong in the ignored `work/` directory instead.
- `run --detection-matrix` runs every covering test of each mutant instead of stopping at the first failing test, and records the detection matrix in `mutation-report.json`: every failing test in `killedBy`, the tests the mutant ran in `coveredBy`, and the number of observed results in `testsCompleted`. A mutant covered both by ordinary tests and by static or ambient execution also runs its isolated tests after the shared run detects it, so `killedBy` and `coveredBy` include the tests that detect it only in a fresh process. When a timeout or crash loses results, `statusReason` names the tests that did not run. Verdicts are still decided by the first failure, and runs without the option write the same report as before. The option disables `--with-baseline` inheritance, because previous verdicts carry no matrix. Library callers set `MutationRunOptions.DetectionMatrix`, which defaults to `false`.
- `mutation-report.json` and `timings.json` carry a `run` object (`state`, `complete`, `unjudged`, `unjudgedBy`, `interruptedTargets`) that tells whether the run settled every mutant. A mutant with no verdict is reported as `Pending` with a `statusReason`; it counts neither as detected nor as undetected, so the mutation score and `--break-at` ignore it, and `changed-lines` exits 1 instead of 0 when a changed-line mutant is `Pending` and none is undetected. Reports without `Pending` mutants differ from before only by the added `run` object. Library callers see the new `MutantVerdict.Unjudged` case and `PipelineFailure.Interrupted` and `PipelineFailure.UnjudgedOnChangedLines` failures.
- Every settled verdict is appended to `<output>/work/<target>/snapshot.verdicts.jsonl` as it is settled, and the snapshot is written at the end of the run and replaces that file. When a run is killed before it finishes, `--with-baseline` inherits the verdicts it had settled and runs only the mutants without one. A snapshot that still has mutants without a verdict carries no input fingerprint, so it is never reused as a whole result. Detection-matrix runs do not inherit, so they cannot continue this way.
- `run` handles `SIGINT`, `SIGTERM` and `SIGHUP`: the first signal stops workers, starts no further mutant, writes settled verdicts with `run.state: interrupted`, and exits with 128 plus the signal number.
  A second signal ends the process at once; build and generation finish their current work before cancellation takes effect.
  Library callers pass a `CancellationToken` to `RunMutationTesting.ExecuteAsync`; cancellation returns an interrupted result rather than throwing.
- `tests/e2e/medium/interruption/verify-interruption.sh`, part of `verify-push` and `regression-full`, sends `SIGTERM` and `SIGKILL` to a run of a fixture with slow tests and checks that the settled verdicts stay in the report and the journal, that they equal the verdicts of an uninterrupted run, and that the same command with `--with-baseline` tests only the remaining mutants.
- A mutant that exceeds its time budget is no longer counted as detected when the machine was merely slow. After the deadline expires, the engine runs the same tests without the mutant in a fresh process. If that control run does not fit the mutant's budget (or does not finish), the mutant is reported as `Pending` (`unjudgedBy.contendedTimeout`, `statusReason` with the control and budget times), counts neither as detected nor as undetected, and `run` exits with 3 (`run.state` is `unjudged`; the `mutation-select` entry records it as incomplete). If the control run fits, the mutant runs once more in a fresh process and only a second expiry is a `Timeout`; a finished re-run supplies its own verdict. A probe-count `Timeout` and the response-deadline kill are unchanged otherwise, and a worker killed at its deadline is a `Timeout` even if the process had already exited. Library callers construct `TestingOrchestrator` and `IsolationRuns` with `RunDeadlines`, whose `Standard` is the former fixed five-second grace.

### Changed

- Breaking for scripts that call `run`: its exit status has new values. Before, `run` exited only with 0, 1 or 2. It now exits with 3 when it finished but some mutants have no verdict (`run.state` is `unjudged`, for example a mutant whose time budget expired while the machine was contended, which used to be counted as detected). It exits with 128 plus the signal number when `SIGHUP`, `SIGINT` or `SIGTERM` stops it (129, 130, 143) after writing a partial report, where such a signal used to kill the process and leave no report. A script that treats every status other than 1 and 2 as success, or that handles only 0, 1 and 2, must handle 3 and 143 (and 129 and 130): 3 means the verdicts are incomplete, not that the run succeeded or that the score is below `--break-at`, and 143 means a partial report exists in the output directory with `run.state` set to `interrupted`, not that none was written. Status 3 takes precedence over 2, because the score ignores the mutants without a verdict.
- Library callers that implement the engine ports must follow three changes: `ISnapshots.Save` is replaced by `ISnapshots.Begin`, which returns an `IVerdictJournal`; `IWorkerRuns.ObserveAsync` takes a `CancellationToken`; and `IWorkerRuns.ExecuteAsync` takes an `ExecutionControl` that carries the settled-verdict callback and the cancellation. `TestingOrchestrator.ExecuteAsync` takes the same `ExecutionControl`.
- `mutation-select` records the report's `run` object as `reportRun` in `.mutation-output/select/selection.json`, so an analysis stopped at its limit shows how many mutants it had judged. The partial report of a stopped analysis stays under `.mutation-output/select/runs/<UTC time>-<HEAD>/reports/`.
- `verify-full` appends its backlog to `work/backlog.md` instead of `docs/backlog.md`, and the manual medium benchmark writes to `work/performance/medium/` instead of `tests/performance/medium/work/`. Preserve existing local records under `work/` before rerunning the benchmark, which recreates its target and results directories.
- `verify-push` no longer runs changed-line mutation or the `changed-lines` gate on the engine itself, so no mutation result decides a push. `verify-full` now runs the new `regression-full` entry (`verify` and the end-to-end checks, without narrowing them to a change) and then the new `mutation-full` entry (whole-engine mutation, recorded in `work/backlog.md` as before) as two separate runs, and exits with the status of `regression-full`.
- `verify-full` now runs the new `mutation-select` entry instead of `mutation-full`. It runs `run --since <base> --changed-lines --with-baseline`, which generates only the mutants on changed lines, where the base is the commit of the last completed analysis (or, without a record, the merge-base with the upstream or the default branch). It records the base, the changed files as a reference only, the mutated files, and the unanalysed scope under `.mutation-output/select/`, records the `changed-lines` judgement with its raw exit status apart from analysis failures, and distinguishes a diff failure, no change, zero mutants, and a run stopped at its limit. Each analysis is kept under `.mutation-output/select/runs/<UTC time>-<HEAD>/` with its base, HEAD, raw report, and an `undetected.json` that lists each undetected mutant, whether `changed-lines` reported it on a changed line, and empty cause, evidence, and severity fields for later classification. `regression-full` and `mutation-select` now stop at the limits declared in `tiergate.json` (900 and 1800 seconds) and keep the raw timeout status of an incomplete run. `mutation-full` remains an explicit entry for whole-engine analysis.
- Engine results now use TypeModeling's union-struct `Result` API, and closed hierarchies use `[Closed]`. Consumers of `BuildCore.RunAsync` and `BuildCore.OnChangedLines` must replace references to the removed nested `Succeeded` and `Failed` case types; `IsFailed` extracts the failure or success value without boxing.
- The `verify` and `verify-push` time budgets are declared in `tiergate.json` at the repository root. The declaration file was renamed and its keys are unchanged.

### Fixed

- Resident-worker outcomes are retried in a fresh process when the active mutant branch was never reached, whether the tests passed or failed. A failed resident run in this state discards the worker; a replacement starts only when the next shared run needs one.
- Unexpected worker replies during test discovery are identified in the failure diagnostic instead of being reported as a missing reply.
- The existing 15-minute `verify-push` budget is declared in `tiergate.json` so the managed pre-push hook can resolve and execute the repository's verification entry.

## [0.4.1] - 2026-10-02

### Fixed

- `run --since`, `--changed-lines`, and the `changed-lines` gate treat a file moved or renamed since `REF` as deleted and added, so every line at its new path counts as changed. Git's rename detection used to leave a pure move with no changed lines and a move with edits with only its edited hunks, so both mutant generation and the gate skipped them. This reverses the 0.3.0 change that stopped selecting pure renames.
- `run --since REF --with-baseline` resolves `REF` and its diff before reusing the previous run, and the reuse key includes the changed lines of the target's sources. When `REF` moves, the run no longer returns results for the old changed lines, and when `REF` no longer resolves, the target fails instead of succeeding from the saved snapshot.
- `--since` runs keep their snapshot and mutated assembly under `since/` in the output directory, apart from whole runs. They no longer overwrite the whole-run snapshot, so the next whole `--with-baseline` run in the same output directory can still reuse it.

## [0.4.0] - 2026-10-02

### Added

- `run --since REF --changed-lines` generates and executes only mutants whose reported source span intersects a changed line. Untracked files remain fully selected, and a change with no eligible mutants succeeds without executing unrelated mutants.

### Changed

- `--since` resolves its base to a commit before diffing, so invalid refs and Git options supplied as refs fail instead of silently changing the selection.
- The pre-push verification runs changed-line generation before applying the existing `changed-lines` report gate; whole-project mutation remains a separate, non-gating release check.

## [0.3.1] - 2026-10-01

### Fixed

- Schemata compilation no longer expands nested boolean expressions exponentially by copying mutated descendants into every alternative. Analyzer projects with long boolean chains can now be mutated without overflowing Roslyn syntax spans.
- Failed-source dumps retain the rewritten source text and its original trivia rather than normalizing the syntax tree, so diagnostics remain available when compilation fails.

## [0.3.0] - 2026-10-01

### Added

- `changed-lines` command: reads the `mutation-report.json` of a `run --since REF`, selects the mutants whose line range overlaps a line changed since `REF`, prints the undetected ones (Survived or NoCoverage), and exits with 0 when there are none, 2 when there are, and 1 when the report or the diff cannot be read.

### Changed

- `--since` reads the changed files from one `git diff -U0` of the working tree against the ref, so files whose content did not change (pure renames, mode changes) are no longer selected, and a failure to list untracked files now fails the run instead of being ignored.
- Self-applied verification is split by time budget into `devenv shell verify` (build with cognitive complexity S3776 at threshold 15 as an error, and unit tests), `verify-push` (end-to-end checks and the changed-line gate on the engine) and `verify-full` (whole-engine mutation whose new failures and undetected mutants are appended to a backlog). The score-floor gate and `--exclude-static` are no longer used.

### Fixed

- `--since` now selects untracked files of a project that lives below the repository root; their paths were resolved against the wrong directory.
- `--since` and `changed-lines` read the repository that contains the project or the report even inside a git hook, which exports `GIT_DIR` and related variables for the calling repository; they used to read that repository and treat the working directory as its work tree.

## [0.2.0] - 2026-09-21

### Added

- Multi-target runs: `--project` and `--test-project` accept comma-separated pairs, the build runs once through a generated solution, per-target artifacts live under `work/<target>/` and `mutated/<target>/`, and one merged report covers every target.
- Relational pattern mutations (`> x` and its family in `is` patterns, switch expression arms, switch statement labels and property patterns), guarded against replacements that break exhaustiveness or subsume an earlier arm.
- Negation mutants for conditions that declare `out` or pattern variables, woven as `(condition) ^ IsActive(id)` so definite assignment survives.

### Changed

- A failing target no longer aborts the run. The target is recorded as abandoned with its reason and elapsed time, the remaining targets are still verified, and the exit code becomes 1.
- Only targets whose compiler arguments are missing from the binlog are rebuilt, instead of rebuilding every target.

### Fixed

- Rewritten sources are written to `mutated/failed-sources/` when the rollback retry limit is reached, matching the other compile-failure paths.

## [0.1.0] - 2026-08-25

### Added

- Mutation testing pipeline: csc-argument replay from a single MSBuild binlog, semantic-aware mutant generation, single schemata compilation, resident in-process workers with per-test coverage and fail-fast, a mutation-testing-schema report and per-phase timings.
- Test framework hosts: xunit v2 (in-process front controller), TUnit / xunit v3 on Microsoft.Testing.Platform 1.x / 2.x (test discovery via server mode), NUnit / MSTest (VSTest adapters run in process), with runtime tracking of static-initialization mutants.
- Selection options `--mutate`, `--since`, `--ignore-operators`, `--ignore-methods`, the CI gate `--break-at`, survivor re-verification `--validate-survivors`, `--exclude-static`, and `--with-baseline` snapshot inheritance with a full-match short circuit.
- Mutation operators covering arithmetic, comparison, logical, literal, LINQ, string and Math method pairs, initializer clearing, and statement removal for simple assignments and increments.
- Self-applied verification: the engine mutates itself in `devenv shell verify` and fails below the recorded score floor.
