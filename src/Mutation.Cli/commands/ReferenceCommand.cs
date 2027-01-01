using Mutation.Application;
using Mutation.Composition;
using Mutation.Domain;

namespace Mutation.Cli.Commands;

/// <summary>変異一件を元のソースへ直接当てて判定する基準経路の command</summary>
public static class ReferenceCommand
{
    /// <summary>
    /// 未検出の終了コード
    /// `changed-lines` の未検出と揃えた値
    /// </summary>
    private const int SurvivedExit = 2;

    /// <summary>
    /// 判定を確定できなかったときの終了コード
    /// `run` の未判定と揃えた値
    /// </summary>
    private const int UnjudgedExit = 3;

    /// <summary>変異を当てると compile できなかった終了コード</summary>
    private const int CompileErrorExit = 4;

    /// <summary>
    /// 信号を受けずに取り消された走行の終了コード
    /// SIGTERM の慣例に合わせた値
    /// </summary>
    private const int InterruptedWithoutSignal = 143;

    /// <summary>単体のソース変異を利用側の再ビルドと新規テストプロセスで照合する基準検査</summary>
    /// <param name="project">-p, 変異対象 project の csproj</param>
    /// <param name="testProject">-t, テスト project の csproj</param>
    /// <param name="list">単体変異の鍵と編集箇所の一覧を出力する指定</param>
    /// <param name="mutant">検査したい候補の referenceKey</param>
    /// <param name="configuration">build 構成の名前</param>
    /// <param name="framework">-f, テスト project の target framework</param>
    /// <param name="output">報告と実行記録の出力先</param>
    /// <param name="root">複写する git 作業木の root(複数はカンマ区切り)</param>
    /// <param name="workspace">この走行専用の未作成の作業 directory</param>
    /// <param name="testUid">MTP で選択する native test UID(複数はカンマ区切り)</param>
    /// <param name="timeout">子 process ごとの期限の秒数</param>
    /// <param name="keepWorkspace">走行後の作業 directory の保持</param>
    /// <param name="operators">列挙する演算子名のカンマ区切りの列</param>
    /// <param name="document">
    /// 候補を列挙する一つのソースファイル
    /// 相対パスの基点は変異対象 project の directory
    /// </param>
    /// <param name="omitIgnored">
    /// build とテストが読まない Git の無視対象の glob
    /// build の生成先と道具の出力先は宣言不要
    /// 現在の directory 相対(複数は `,` 区切り)
    /// </param>
    /// <returns>
    /// 一覧と検出は 0
    /// 未検出は 2
    /// 未判定は 3
    /// コンパイル不能は 4
    /// 不正な入力や準備失敗は 1
    /// </returns>
    public static async Task<int> Run(
        string project,
        string testProject,
        bool list = false,
        string? mutant = null,
        string configuration = "Debug",
        string? framework = null,
        string output = RunLayout.DefaultDirectory,
        string[]? root = null,
        string? workspace = null,
        string[]? testUid = null,
        int timeout = 600,
        bool keepWorkspace = false,
        string[]? operators = null,
        string? document = null,
        string[]? omitIgnored = null
    )
    {
        var problem = (list, mutant) switch
        {
            (true, not null) or (false, null) => "--list か --mutant のどちらか一方を指定する",
            (true, _) when testUid is { Length: > 0 } => "--test-uid は --mutant と併せて指定する",
            _ when framework is not null && !FrameworkNames.IsValid(framework) =>
                "target framework の名前が正しくない",
            _ when timeout <= 0 => "--timeout は正の整数の秒数を指定する",
            _ => BuildCore.OperatorSelectionError(operators)
                ?? IgnoredOmissions.Problem(omitIgnored),
        };
        if (problem is not null)
        {
            await Console.Error.WriteLineAsync(problem).ConfigureAwait(false);
            return 1;
        }

        var projectPath = Path.GetFullPath(project);
        return await ExecuteAsync(
                new ReferenceRequest(
                    new TargetProjects(
                        projectPath,
                        Path.GetFullPath(testProject),
                        configuration,
                        framework
                    ),
                    root is null ? [] : Array.ConvertAll(root, Path.GetFullPath),
                    workspace is null ? null : Path.GetFullPath(workspace),
                    Path.GetFullPath(output),
                    mutant,
                    testUid ?? [],
                    TimeSpan.FromSeconds(timeout),
                    keepWorkspace
                )
                {
                    Operators = operators,
                    SelectedDocument = document is null
                        ? null
                        : Path.GetFullPath(document, Path.GetDirectoryName(projectPath)!),
                    OmittedIgnored = IgnoredOmissions.From(
                        omitIgnored ?? [],
                        Environment.CurrentDirectory
                    ),
                }
            )
            .ConfigureAwait(false);
    }

    /// <summary>占有した出力先での基準経路の実行と結果の表示</summary>
    private static async Task<int> ExecuteAsync(ReferenceRequest request)
    {
        var owning = BuildReference.OwnOutput(request.Output);
        if (owning.IsFailed(out var refused, out var ownership))
        {
            await Console
                .Error.WriteLineAsync(FailureLines.Describe(refused.Failure))
                .ConfigureAwait(false);
            return 1;
        }

        using var owned = ownership;
        using var termination = new TerminationSignals();
        var outcome = await BuildReference
            .Create()
            .ExecuteAsync(request, line => Console.Error.WriteLine(line), termination.Token)
            .ConfigureAwait(false);
        if (outcome.IsFailed(out var failed, out var result))
        {
            await Console
                .Error.WriteLineAsync(
                    $"基準経路を進められない ({failed.Failure.Stage}): {failed.Failure.Detail}"
                )
                .ConfigureAwait(false);
            return termination.Token.IsCancellationRequested
                ? termination.ExitCode ?? InterruptedWithoutSignal
                : 1;
        }

        await Console.Out.WriteLineAsync(Describe(result)).ConfigureAwait(false);
        if (termination.ExitCode is { } signalled)
        {
            return signalled;
        }

        return result switch
        {
            ReferenceOutcome.Listed => 0,
            ReferenceOutcome.Judged judged => ExitCode(judged.Verdict),
        };
    }

    /// <summary>結果の一行の説明</summary>
    private static string Describe(ReferenceOutcome outcome) =>
        outcome switch
        {
            ReferenceOutcome.Listed listed =>
                $"候補 {listed.Count} 件(単体の source 編集で実行できるもの {listed.Executable} 件)を {listed.ReportPath} に書いた",
            ReferenceOutcome.Judged judged =>
                $"{Verdict(judged.Verdict)}。記録は {judged.ReportPath}",
        };

    /// <summary>判定の説明</summary>
    private static string Verdict(ReferenceVerdict verdict) =>
        verdict switch
        {
            ReferenceVerdict.Killed killed =>
                $"Killed: {string.Join(", ", killed.By.Select(test => $"{test.Name} [{test.TestId}]"))}",
            ReferenceVerdict.Survived survived =>
                $"Survived: 元と同じ {survived.Passed} 件のテストが全て成功した",
            ReferenceVerdict.CompileError =>
                "CompileError: 変異を当てた source の build が失敗した",
            ReferenceVerdict.Unjudged unjudged =>
                $"Unjudged ({unjudged.Reason}): {unjudged.Detail}",
        };

    /// <summary>判定の終了コード</summary>
    private static int ExitCode(ReferenceVerdict verdict) =>
        verdict switch
        {
            ReferenceVerdict.Killed => 0,
            ReferenceVerdict.Survived => SurvivedExit,
            ReferenceVerdict.Unjudged => UnjudgedExit,
            ReferenceVerdict.CompileError => CompileErrorExit,
        };
}
