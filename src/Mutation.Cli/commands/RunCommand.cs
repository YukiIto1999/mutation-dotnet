using Mutation.Application;
using Mutation.Domain;
using Mutation.Composition;

namespace Mutation.Cli.Commands;

/// <summary>変異検査を実行する command</summary>
public static class RunCommand
{
    /// <summary>判定を確定できなかった変異が残って終わった走行の終了コード</summary>
    private const int UnjudgedRemain = 3;

    /// <summary>信号を受けずに取り消された走行の終了コード。SIGTERM の慣例に合わせる</summary>
    private const int InterruptedWithoutSignal = 143;

    /// <summary>対象 project の変異検査の、最初から最後までの実行</summary>
    /// <param name="project">-p, 変異対象 project の csproj の path。複数は `,` 区切り</param>
    /// <param name="testProject">-t, テスト project の csproj。対象と同数を同じ順で並べるか、一つの対象に複数のテストを指定する</param>
    /// <param name="solution">`.sln` か `.slnx`。テスト project と、それが直接参照する solution 内の非テスト project の全ての組を検査する。--project・--test-project とは併用しない</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="concurrency">同時に走らせる worker 数。0 なら論理コア数の半分</param>
    /// <param name="output">報告と中間物を置く directory</param>
    /// <param name="validateSurvivors">生存した変異の新規 process での再検証</param>
    /// <param name="mutate">-m, 変異対象に含めるファイルの glob。project directory 相対。先頭 `!` は除外。複数は `,` 区切り</param>
    /// <param name="since">差分運用の基点になる git の参照。変更ファイルだけが対象</param>
    /// <param name="changedLines">--since の変更行に重なる変異だけを生成するか</param>
    /// <param name="breakAt">この値を下回る mutation score で終了コード 2 にする。0〜100</param>
    /// <param name="ignoreOperators">除外する変異演算子の名前。複数は `,` 区切り</param>
    /// <param name="ignoreMethods">その呼び出しの中を変異させない method 名。複数は `,` 区切り</param>
    /// <param name="excludeStatic">static 初期化文脈の変異を Ignored にする。review ではテスト外での実行と初期化時の被覆も考慮する</param>
    /// <param name="withBaseline">前回実行の保存からの、変わっていない変異の判定の継承</param>
    /// <param name="detectionMatrix">前回の判定を継承せず変異ごとに被覆する全テストを実行する killedBy への全失敗の記録</param>
    /// <param name="evidence">要求したテスト ID と実際の worker 応答を報告の隣に保存するか</param>
    /// <param name="framework">-f, テスト project の target framework。複数は `,` 区切り</param>
    /// <param name="mode">strict は変異ごとに新しい process で全名簿を検証、review は被覆による選択と host 再利用を許す</param>
    /// <param name="priorKillersFirst">review でテスト間の独立性を利用者が保証し、前の検出テストを優先するか</param>
    /// <param name="checkpoint">中断時に明示的に再開できる走行の開始</param>
    /// <param name="resume">同じ引数で再開する未完了の走行の token。保存済みの判定は継承せず全件を再判定</param>
    /// <param name="operators">対象にする演算子名のカンマ区切りの列</param>
    /// <param name="keepWork">完了した走行の binlog や変異 assembly も出力先に保存する指定</param>
    /// <param name="strictConcurrency">strict で同時に検査する変異の数。テストがプロセスの外の資源を共有しないと表明するときだけ 1 より大きくする</param>
    /// <returns>成功なら 0、失敗なら 1、score が break-at 未満なら 2、判定を確定できなかった変異が残れば 3、取り消しで止まったなら 128 に信号番号を足した値</returns>
    public static async Task<int> Run(
        string[]? project = null,
        string[]? testProject = null,
        string? solution = null,
        string configuration = "Debug",
        int concurrency = 0,
        string output = ".mutation-output",
        bool validateSurvivors = false,
        string[]? mutate = null,
        string? since = null,
        bool changedLines = false,
        double breakAt = -1,
        string[]? ignoreOperators = null,
        string[]? ignoreMethods = null,
        bool excludeStatic = false,
        bool withBaseline = false,
        bool detectionMatrix = false,
        bool evidence = false,
        string[]? framework = null,
        string mode = "strict",
        bool priorKillersFirst = false,
        bool checkpoint = false,
        string? resume = null,
        string[]? operators = null,
        bool keepWork = false,
        int strictConcurrency = 1
    )
    {
        var (projects, tests, pairing) = await PairsAsync(project, testProject, solution).ConfigureAwait(false);
        if (pairing is not null || projects.Length == 0 || tests.Length == 0 || (projects.Length != 1 && projects.Length != tests.Length))
        {
            await Console.Error.WriteLineAsync(
                pairing ?? $"--project と --test-project は同数を同じ順で指定するか、--project を一件にする (project {projects.Length} 件、test-project {tests.Length} 件)"
            ).ConfigureAwait(false);
            return 1;
        }

        var resolved = concurrency > 0 ? concurrency : Math.Max(1, Environment.ProcessorCount / 2);
        if (mode is not ("strict" or "review") || (mode == "strict" && (priorKillersFirst || withBaseline)) || strictConcurrency < 1
            || (mode == "review" && strictConcurrency != 1))
        {
            await Console.Error.WriteLineAsync(
                "--mode は strict または review。--with-baseline と --prior-killers-first は --mode review 専用、--strict-concurrency は --mode strict 専用で 1 以上です。")
                .ConfigureAwait(false);
            return 1;
        }

        var optionError = OptionError(checkpoint, resume, withBaseline, operators);
        if (optionError is not null)
        {
            await Console.Error.WriteLineAsync(optionError).ConfigureAwait(false);
            return 1;
        }

        var verification = mode == "strict" ? VerificationMode.Strict : VerificationMode.Review;
        var targets = Targets(projects, tests, configuration, framework ?? []);
        var request = new RunRequest(
            targets,
            new MutationSelection(mutate ?? [], since, changedLines, ignoreOperators ?? [], ignoreMethods ?? []) { Operators = operators },
            new ExecutionSettings(resolved, validateSurvivors, excludeStatic, detectionMatrix, verification, priorKillersFirst) { StrictConcurrency = strictConcurrency },
            Path.GetFullPath(output),
            withBaseline
        ) { RecordEvidence = evidence };
        if (!keepWork && verification == VerificationMode.Strict && !evidence && since is null && !checkpoint && resume is null)
        {
            return await RunWithTemporaryWorkAsync(request, breakAt).ConfigureAwait(false);
        }
        return await ExecuteAsync(request, breakAt, checkpoint, resume).ConfigureAwait(false);
    }

    /// <summary>--solution か --project と --test-project からの、対象とテスト project の並び</summary>
    /// <param name="project">--project の値</param>
    /// <param name="testProject">--test-project の値</param>
    /// <param name="solution">--solution の値</param>
    /// <returns>同じ位置で組になる対象とテスト project の列か、組を作れない理由</returns>
    private static async Task<(string[] Projects, string[] Tests, string? Error)> PairsAsync(string[]? project, string[]? testProject, string? solution)
    {
        if (solution is null)
        {
            return (project ?? [], testProject ?? [], null);
        }

        if (project is { Length: > 0 } || testProject is { Length: > 0 })
        {
            return ([], [], "--solution は --project・--test-project と併用できません。");
        }

        var (pairs, error) = await BuildCore.SolutionTargetsAsync(solution, CancellationToken.None).ConfigureAwait(false);
        return error is not null ? ([], [], error) : ([.. pairs.Select(pair => pair.Project)], [.. pairs.Select(pair => pair.TestProject)], null);
    }

    private static string? OptionError(bool checkpoint, string? resume, bool withBaseline, string[]? operators) =>
        (checkpoint && resume is not null) || (withBaseline && (checkpoint || resume is not null))
            ? "--checkpoint、--resume TOKEN、--with-baseline は同時に指定できません。"
            : BuildCore.OperatorSelectionError(operators);

    /// <summary>報告の公開と終了判定に成功した場合だけ回収する作業領域での走行</summary>
    /// <param name="request">出力先を確定した strict 走行の入力</param>
    /// <param name="breakAt">終了判定に使う score の下限</param>
    /// <returns>報告を公開した走行の終了コード</returns>
    private static async Task<int> RunWithTemporaryWorkAsync(RunRequest request, double breakAt)
    {
        var path = Path.Combine(request.OutputDirectory, $"run-{Guid.NewGuid():N}");
        if (Path.Exists(path))
        {
            throw new IOException($"作業先が既に存在する: {path}");
        }

        var owned = Directory.CreateDirectory(path);
        var cleaned = false;
        try
        {
            var status = await ExecuteAsync(request with { ScratchDirectory = owned.FullName }, breakAt, false, null)
                .ConfigureAwait(false);
            if (status == 0)
            {
                owned.Delete(recursive: true);
                cleaned = true;
            }
            return status;
        }
        finally
        {
            if (!cleaned)
            {
                await Console.Error.WriteLineAsync($"診断用の作業先: {owned.FullName}").ConfigureAwait(false);
            }
        }
    }

    private static async Task<int> ExecuteAsync(RunRequest request, double breakAt, bool checkpoint, string? resume)
    {
        IRunCheckpoint? opened = null;
        if (checkpoint || resume is not null)
        {
            var opening = BuildCore.OpenCheckpoint(request, BitConverter.DoubleToInt64Bits(breakAt), resume);
            if (opening.IsFailed(out var unavailable, out opened))
            {
                await Console.Error.WriteLineAsync(FailureLines.Describe(unavailable.Failure)).ConfigureAwait(false);
                return 1;
            }

            request = request with { Checkpoint = opened };
        }

        using var runCheckpoint = opened;
        using var termination = new TerminationSignals();
        var outcome = await BuildCore
            .Create()
            .Run.ExecuteAsync(request, p => Console.Error.WriteLine(ProgressLines.Describe(p)), termination.Token)
            .ConfigureAwait(false);
        if (outcome.IsFailed(out var failed, out var result))
        {
            await Console.Error.WriteLineAsync(FailureLines.Describe(failed.Failure)).ConfigureAwait(false);
            return failed.Failure is PipelineFailure.Interrupted ? termination.ExitCode ?? InterruptedWithoutSignal : 1;
        }

        await Console.Out.WriteAsync(ConsoleSummary.Render(result)).ConfigureAwait(false);
        return await ExitCodeAsync(result, breakAt, termination.ExitCode).ConfigureAwait(false);
    }

    /// <summary>一つの対象と複数 suite、または一対一の対象と suite を、選ばれた各 framework で検査する指定</summary>
    private static TargetProjects[] Targets(string[] projects, string[] tests, string configuration, string[] frameworks)
    {
        string?[] selected = frameworks.Length == 0 ? new string?[1] : frameworks;
        return
        [
            .. tests.SelectMany((test, index) => selected.Select(tfm =>
                new TargetProjects(Path.GetFullPath(projects.Length == 1 ? projects[0] : projects[index]), Path.GetFullPath(test), configuration, tfm))),
        ];
    }

    /// <summary>取り消しと中断した対象と判定の残りと --break-at と score の突き合わせによる終了コードの決定</summary>
    private static async Task<int> ExitCodeAsync(MutationRunResult result, double breakAt, int? signalExit)
    {
        if (result.IsInterrupted)
        {
            await Console.Error.WriteLineAsync(
                $"取り消しを受けて途中で止まった。判定を確定できなかった変異 {result.UnjudgedCount} 件は Pending として報告に残した"
            ).ConfigureAwait(false);
            return signalExit ?? InterruptedWithoutSignal;
        }

        if (result.Failures.Any())
        {
            await Console.Error.WriteLineAsync(
                $"{result.Failures.Count()} 件の対象が中断した: {string.Join(", ", result.Failures.Select(f => f.Name))}"
            ).ConfigureAwait(false);
            return 1;
        }

        if (result.IncompleteSuites.Any() || result.IncompleteSuiteMatrices.Any())
        {
            var names = result.IncompleteSuites.Concat(result.IncompleteSuiteMatrices).Select(suite => suite.Name);
            await Console.Error.WriteLineAsync($"全ての判定・行列がそろわなかった対象: {string.Join(", ", names)}").ConfigureAwait(false);
            return UnjudgedRemain;
        }

        if (result.UnjudgedCount > 0)
        {
            var runnerFailures = result.RunnerFailureCount > 0
                ? $"。うち {result.RunnerFailureCount} 件は test runner の失敗で、検出には数えていない"
                : "";
            await Console.Error.WriteLineAsync(
                $"判定を確定できなかった変異 {result.UnjudgedCount} 件を Pending として報告に残した。全件の判定は確定していない{runnerFailures}"
            ).ConfigureAwait(false);
            return UnjudgedRemain;
        }

        if (breakAt < 0 || result.Score is not { } score || score * 100 >= breakAt)
        {
            return 0;
        }

        await Console.Error.WriteLineAsync(
            $"mutation score {score * 100:F2}% が --break-at {breakAt:F2} を下回った"
        ).ConfigureAwait(false);
        return 2;
    }
}
