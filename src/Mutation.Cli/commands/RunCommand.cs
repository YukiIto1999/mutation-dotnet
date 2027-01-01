using Mutation.Application;
using Mutation.Composition;
using Mutation.Domain;

namespace Mutation.Cli.Commands;

/// <summary>変異検査を実行する command</summary>
public static partial class RunCommand
{
    /// <summary>対象 project の変異検査の最初から最後までの実行</summary>
    /// <param name="project">-p, 変異対象 project の csproj の path(複数は `,` 区切り)</param>
    /// <param name="testProject">
    /// -t, テスト project の csproj
    /// 対象と同数を同じ順で並べるか一つの対象に複数のテストを指定する形式
    /// </param>
    /// <param name="solution">
    /// `.sln` か `.slnx`
    /// 検査対象はテスト project とそれが直接参照する solution 内の非テスト project の全ての組
    /// --project・--test-project とは併用しない指定
    /// </param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="concurrency">同時に走らせる worker 数(0 なら論理コア数の半分)</param>
    /// <param name="output">報告と中間物を置く directory</param>
    /// <param name="validateSurvivors">生存した変異の新規 process での再検証</param>
    /// <param name="mutate">
    /// -m, 変異対象に含めるファイルの glob
    /// project directory 相対
    /// 先頭 `!` は除外
    /// 複数は `,` 区切り
    /// </param>
    /// <param name="since">差分運用の基点になる git の参照(変更ファイルだけが対象)</param>
    /// <param name="changedLines">--since の変更行に重なる変異だけを生成するか</param>
    /// <param name="breakAt">
    /// mutation score がこの値を下回るときの終了コードは 2
    /// 値の範囲は 0〜100
    /// </param>
    /// <param name="ignoreOperators">除外する変異演算子の名前(複数は `,` 区切り)</param>
    /// <param name="ignoreMethods">その呼び出しの中を変異させない method 名(複数は `,` 区切り)</param>
    /// <param name="excludeStatic">
    /// static 初期化文脈の変異を Ignored にする指定
    /// review ではテスト外での実行と初期化時の被覆も考慮
    /// </param>
    /// <param name="withBaseline">
    /// 入力の閉包が変わっていない変異について前回実行の保存から判定を継承
    /// strict では継承した判定の一部を実行し直して照合
    /// </param>
    /// <param name="detectionMatrix">前回の判定を継承せず変異ごとに被覆する全テストを実行する killedBy への全失敗の記録</param>
    /// <param name="evidence">要求したテスト ID と実際の worker 応答を報告の隣に保存するか</param>
    /// <param name="framework">-f, テスト project の target framework(複数は `,` 区切り)</param>
    /// <param name="mode">
    /// strict は変異ごとに新しい process で全名簿を検証
    /// review は被覆による選択と host 再利用を許可
    /// </param>
    /// <param name="priorKillersFirst">review でテスト間の独立性を利用者が保証して前の検出テストを優先するかの指定</param>
    /// <param name="checkpoint">中断時に明示的に再開できる走行の開始</param>
    /// <param name="resume">
    /// 同じ引数で再開する未完了の走行の token
    /// 保存済みの判定は継承せず全件を再判定
    /// </param>
    /// <param name="operators">対象にする演算子名のカンマ区切りの列</param>
    /// <param name="keepWork">完了した走行の binlog や変異 assembly も出力先に保存する指定</param>
    /// <param name="strictConcurrency">
    /// strict で同時に検査する変異の数
    /// テストがプロセスの外の資源を共有しないと表明するときに限り 1 より大きい値を指定
    /// </param>
    /// <param name="recheck">実行で判定した変異について全名簿を逆の順に並べた新規 process で判定し直して揺れた判定を Pending にするかの指定</param>
    /// <param name="omitIgnored">
    /// 単体の source の判定で build とテストが読まない Git の無視対象の glob
    /// build の生成先と道具の出力先は宣言不要
    /// 現在の directory 相対(複数は `,` 区切り)
    /// </param>
    /// <param name="excludeTestTrait">
    /// 判定に使わないテストの trait
    /// `key` は key の一致で除外
    /// `key=value` は key と value の一致で除外
    /// 大文字と小文字を区別
    /// 複数は `,` 区切り
    /// </param>
    /// <returns>
    /// 成功なら 0
    /// 失敗なら 1
    /// score が break-at 未満なら 2
    /// 判定を確定できなかった変異が残れば 3
    /// 取り消しで止まったなら 128 に信号番号を足した値
    /// </returns>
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
        var optionError =
            ModeError(mode, priorKillersFirst, validateSurvivors, strictConcurrency)
            ?? TargetsError(project ?? [], testProject ?? [], solution)
            ?? OptionError(checkpoint, resume, withBaseline, operators)
            ?? IgnoredOmissions.Problem(omitIgnored)
            ?? TestTraitExclusion.Problem(excludeTestTrait);
        if (optionError is not null)
        {
            await Console.Error.WriteLineAsync(optionError).ConfigureAwait(false);
            return 1;
        }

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
            Selection(mutate, since, changedLines, ignoreOperators, ignoreMethods, operators),
            Settings(
                concurrency,
                mode,
                validateSurvivors,
                excludeStatic,
                detectionMatrix,
                priorKillersFirst
            ) with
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
        return await StartAsync(request, breakAt, keepWork, checkpoint, resume, termination)
            .ConfigureAwait(false);
    }

    /// <summary>--mode と mode 専用の指定の組み合わせが成り立たない理由(成り立てば不在)</summary>
    /// <param name="mode">--mode の値</param>
    /// <param name="priorKillersFirst">--prior-killers-first の指定</param>
    /// <param name="validateSurvivors">--validate-survivors の指定</param>
    /// <param name="strictConcurrency">--strict-concurrency の値</param>
    private static string? ModeError(
        string mode,
        bool priorKillersFirst,
        bool validateSurvivors,
        int strictConcurrency
    ) =>
        mode is not ("strict" or "review")
        || (mode == "strict" && (priorKillersFirst || validateSurvivors))
        || strictConcurrency < 1
        || (mode == "review" && strictConcurrency != 1)
            ? "--mode は strict または review。--prior-killers-first と --validate-survivors は --mode review 専用 (strict の生存は証明付き共有実行か新規 process で確かめ、判定の揺れは --recheck で確かめる)、"
                + "--strict-concurrency は --mode strict 専用で 1 以上です。"
            : null;

    /// <summary>--checkpoint・--resume・--with-baseline の組み合わせか演算子の選択が成り立たない理由(成り立てば不在)</summary>
    private static string? OptionError(
        bool checkpoint,
        string? resume,
        bool withBaseline,
        string[]? operators
    ) =>
        (checkpoint && resume is not null) || (withBaseline && (checkpoint || resume is not null))
            ? "--checkpoint、--resume TOKEN、--with-baseline は同時に指定できません。"
            : BuildCore.OperatorSelectionError(operators);

    /// <summary>worker 数(0 は論理コア数の半分に解決)と判定の厳密さ(--mode の名前から決定)による実行と判定の制御</summary>
    private static ExecutionSettings Settings(
        int concurrency,
        string mode,
        bool validateSurvivors,
        bool excludeStatic,
        bool detectionMatrix,
        bool priorKillersFirst
    ) =>
        new(
            concurrency > 0 ? concurrency : Math.Max(1, Environment.ProcessorCount / 2),
            validateSurvivors,
            excludeStatic,
            detectionMatrix,
            mode == "strict" ? VerificationMode.Strict : VerificationMode.Review,
            priorKillersFirst
        );

    /// <summary>未指定を空として扱う変異対象の選別の入力</summary>
    private static MutationSelection Selection(
        string[]? mutate,
        string? since,
        bool changedLines,
        string[]? ignoreOperators,
        string[]? ignoreMethods,
        string[]? operators
    ) =>
        new(mutate ?? [], since, changedLines, ignoreOperators ?? [], ignoreMethods ?? [])
        {
            Operators = operators,
        };
}
