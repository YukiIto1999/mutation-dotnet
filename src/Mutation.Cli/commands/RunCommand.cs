using Mutation.Application;
using Mutation.Composition;
using Mutation.Domain;

namespace Mutation.Cli.Commands;

/// <summary>変異検査を実行する command</summary>
public static partial class RunCommand
{
    /// <summary>判定を確定できなかった変異が残って終わった走行の終了コード</summary>
    private const int UnjudgedRemain = 3;

    /// <summary>信号を受けずに取り消された走行の終了コード。SIGTERM の慣例に合わせる</summary>
    private const int InterruptedWithoutSignal = 143;

    /// <summary>全件の判定を終え、score が --break-at を下回った走行の終了コード</summary>
    private const int BelowBreakAt = 2;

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
    /// <param name="withBaseline">前回実行の保存からの、入力の閉包が変わっていない変異の判定の継承。strict では継承した判定の一部を実行し直して照合する</param>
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
    /// <param name="recheck">実行で判定した変異を全名簿を逆の順に並べた新規 process で判定し直し、揺れた判定を Pending にするか</param>
    /// <param name="omitIgnored">単体の source の判定で、build とテストが読まない Git の無視対象の glob。build の生成先と道具の出力先は宣言しなくてよい。現在の directory 相対。複数は `,` 区切り</param>
    /// <param name="excludeTestTrait">判定に使わないテストの trait。`key` は key の一致、`key=value` は key と value の一致で除く。大文字と小文字を区別する。複数は `,` 区切り</param>
    /// <returns>成功なら 0、失敗なら 1、score が break-at 未満なら 2、判定を確定できなかった変異が残れば 3、取り消しで止まったなら 128 に信号番号を足した値</returns>
    public static async Task<int> Run(
        string[]? project = null,
        string[]? testProject = null,
        string? solution = null,
        string configuration = "Debug",
        int concurrency = 0,
        string output = RunLayout.DefaultDirectory,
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
        int strictConcurrency = 1,
        bool recheck = false,
        string[]? omitIgnored = null,
        string[]? excludeTestTrait = null
    )
    {
        var resolved = concurrency > 0 ? concurrency : Math.Max(1, Environment.ProcessorCount / 2);
        if (
            mode is not ("strict" or "review")
            || (mode == "strict" && (priorKillersFirst || validateSurvivors))
            || strictConcurrency < 1
            || (mode == "review" && strictConcurrency != 1)
        )
        {
            await Console
                .Error.WriteLineAsync(
                    "--mode は strict または review。--prior-killers-first と --validate-survivors は --mode review 専用 (strict の生存は証明付き共有実行か新規 process で確かめ、判定の揺れは --recheck で確かめる)、"
                        + "--strict-concurrency は --mode strict 専用で 1 以上です。"
                )
                .ConfigureAwait(false);
            return 1;
        }

        var optionError =
            TargetsError(project ?? [], testProject ?? [], solution)
            ?? OptionError(checkpoint, resume, withBaseline, operators)
            ?? IgnoredOmissions.Problem(omitIgnored)
            ?? TestTraitExclusion.Problem(excludeTestTrait);
        if (optionError is not null)
        {
            await Console.Error.WriteLineAsync(optionError).ConfigureAwait(false);
            return 1;
        }

        var verification = mode == "strict" ? VerificationMode.Strict : VerificationMode.Review;
        using var termination = new TerminationSignals();
        var targeting = await TargetsAsync(
                project ?? [],
                testProject ?? [],
                solution,
                configuration,
                framework ?? [],
                termination.Token
            )
            .ConfigureAwait(false);
        if (targeting.IsFailed(out var untargeted, out var targets))
        {
            return await FailAsync(untargeted.Failure, termination).ConfigureAwait(false);
        }

        var request = new RunRequest(
            targets,
            new MutationSelection(
                mutate ?? [],
                since,
                changedLines,
                ignoreOperators ?? [],
                ignoreMethods ?? []
            )
            {
                Operators = operators,
            },
            new ExecutionSettings(
                resolved,
                validateSurvivors,
                excludeStatic,
                detectionMatrix,
                verification,
                priorKillersFirst
            )
            {
                StrictConcurrency = strictConcurrency,
                Recheck = recheck,
                OmittedIgnored = IgnoredOmissions.From(
                    omitIgnored ?? [],
                    Environment.CurrentDirectory
                ),
                ExcludedTestTraits = TestTraitExclusion.From(excludeTestTrait ?? []),
            },
            Path.GetFullPath(output),
            withBaseline
        )
        {
            RecordEvidence = evidence,
        };
        if (!keepWork && !evidence && !checkpoint && resume is null)
        {
            return await RunWithTemporaryWorkAsync(request, breakAt, termination)
                .ConfigureAwait(false);
        }
        return await ExecuteAsync(request, breakAt, checkpoint, resume, termination)
            .ConfigureAwait(false);
    }

    private static string? OptionError(
        bool checkpoint,
        string? resume,
        bool withBaseline,
        string[]? operators
    ) =>
        (checkpoint && resume is not null) || (withBaseline && (checkpoint || resume is not null))
            ? "--checkpoint、--resume TOKEN、--with-baseline は同時に指定できません。"
            : BuildCore.OperatorSelectionError(operators);

    /// <summary>全件の判定を終えて報告を公開した場合だけ回収する作業領域での走行</summary>
    /// <param name="request">出力先を確定した走行の入力</param>
    /// <param name="breakAt">終了判定に使う score の下限</param>
    /// <param name="termination">走行を止める信号</param>
    /// <returns>報告を公開した走行の終了コード</returns>
    private static async Task<int> RunWithTemporaryWorkAsync(
        RunRequest request,
        double breakAt,
        TerminationSignals termination
    )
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
            var status = await ExecuteAsync(
                    request with
                    {
                        ScratchDirectory = owned.FullName,
                    },
                    breakAt,
                    false,
                    null,
                    termination
                )
                .ConfigureAwait(false);

            // 報告は公開し終えているので、作業先を消せなくても走行の結果は変えない
            cleaned =
                status is 0 or BelowBreakAt && TestLeftovers.TryDiscard(owned.FullName) is null;
            return status;
        }
        finally
        {
            if (!cleaned)
            {
                await Console
                    .Error.WriteLineAsync($"診断用の作業先: {owned.FullName}")
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task<int> ExecuteAsync(
        RunRequest request,
        double breakAt,
        bool checkpoint,
        string? resume,
        TerminationSignals termination
    )
    {
        IRunCheckpoint? opened = null;
        if (checkpoint || resume is not null)
        {
            var opening = BuildCore.OpenCheckpoint(
                request,
                BitConverter.DoubleToInt64Bits(breakAt),
                resume
            );
            if (opening.IsFailed(out var unavailable, out opened))
            {
                return await FailAsync(unavailable.Failure, termination).ConfigureAwait(false);
            }

            request = request with { Checkpoint = opened };
        }

        using var runCheckpoint = opened;
        var outcome = await BuildCore
            .Create()
            .Run.ExecuteAsync(
                request,
                p => Console.Error.WriteLine(ProgressLines.Describe(p)),
                termination.Token
            )
            .ConfigureAwait(false);
        if (outcome.IsFailed(out var failed, out var result))
        {
            return await FailAsync(failed.Failure, termination).ConfigureAwait(false);
        }

        await Console.Out.WriteAsync(ConsoleSummary.Render(result)).ConfigureAwait(false);
        return await ExitCodeAsync(result, breakAt, termination.ExitCode).ConfigureAwait(false);
    }

    /// <summary>走行を終えさせた失敗の説明と、その終了コード</summary>
    private static async Task<int> FailAsync(
        PipelineFailure failure,
        TerminationSignals termination
    )
    {
        await Console.Error.WriteLineAsync(FailureLines.Describe(failure)).ConfigureAwait(false);
        return failure is PipelineFailure.Interrupted
            ? termination.ExitCode ?? InterruptedWithoutSignal
            : 1;
    }

    /// <summary>取り消しと中断した対象と判定の残りと --break-at と score の突き合わせによる終了コードの決定</summary>
    private static async Task<int> ExitCodeAsync(
        MutationRunResult result,
        double breakAt,
        int? signalExit
    )
    {
        if (result.IsInterrupted)
        {
            await Console
                .Error.WriteLineAsync(
                    $"取り消しを受けて途中で止まった。判定を確定できなかった変異 {result.UnjudgedCount} 件は Pending として報告に残した"
                )
                .ConfigureAwait(false);
            return signalExit ?? InterruptedWithoutSignal;
        }

        if (result.Failures.Any())
        {
            await Console
                .Error.WriteLineAsync(
                    $"{result.Failures.Count()} 件の対象が中断した: {string.Join(", ", result.Failures.Select(f => f.Name))}"
                )
                .ConfigureAwait(false);
            return 1;
        }

        if (result.IncompleteSuites.Any() || result.IncompleteSuiteMatrices.Any())
        {
            var names = result
                .IncompleteSuites.Concat(result.IncompleteSuiteMatrices)
                .Select(suite => suite.Name);
            await Console
                .Error.WriteLineAsync(
                    $"全ての判定・行列がそろわなかった対象: {string.Join(", ", names)}"
                )
                .ConfigureAwait(false);
            return UnjudgedRemain;
        }

        if (result.UnjudgedCount > 0)
        {
            var runnerFailures =
                result.RunnerFailureCount > 0
                    ? $"。うち {result.RunnerFailureCount} 件は test runner の失敗で、検出には数えていない"
                    : "";
            await Console
                .Error.WriteLineAsync(
                    $"判定を確定できなかった変異 {result.UnjudgedCount} 件を Pending として報告に残した。全件の判定は確定していない{runnerFailures}"
                )
                .ConfigureAwait(false);
            return UnjudgedRemain;
        }

        if (breakAt < 0 || result.Score is not { } score || score * 100 >= breakAt)
        {
            return 0;
        }

        await Console
            .Error.WriteLineAsync(
                $"mutation score {score * 100:F2}% が --break-at {breakAt:F2} を下回った"
            )
            .ConfigureAwait(false);
        return BelowBreakAt;
    }
}
