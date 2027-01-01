using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Workers;

/// <summary>要求したテストの識別子の観測と run の応答を突き合わせた確定結果</summary>
/// <remarks>
/// 結末の値だけでの判定なし
/// worker が返した完了と失敗のテストの識別子が要求した名簿に帰属することによる裏付け
/// 生存の確定は要求した全テストがちょうど一度ずつ完了しどれも失敗しなかった場合に限定
/// 検出の確定に必要な条件は次の両方
/// 完了したと示されたテストのうち一件以上の失敗が識別子で示されていること
/// そのとき活性の変異へ到達していなかったと示されていないこと
/// 検出したテストは識別子で記載
/// 全失敗の記録を求めた run では検出でも要求した全テストの完了が要件
/// 最初の失敗で打ち切る run の検出で求めるのはそこまでに完了したテストのみ
/// 失敗したテストを示さない process の終了・未知の結末・裏付けの欠けた応答は検出にも生存にも数えず runner の失敗による未判定
/// 新規 host は事前活性化したまま run の中で活性を設定し直さないので到達の観測に含む範囲は host の起動から型の読み込みと static 初期化まで
/// 変異の下で名簿が変わったと worker が変異後の名簿を添えたときは変異後の名簿の全テストの観測に同じ規則を適用
/// 名簿の変化そのものは検出の対象外
/// この場合の検出に記すのは次の順で最初に該当するもの
/// 失敗したテストが要求した名簿にあればそのテスト
/// 要求したテストのうち変異後の名簿から消えた最初のテスト
/// どちらも無ければ失敗したテストの変異後の識別子
/// </remarks>
public static class RunEvidence
{
    /// <summary>変異を活性化した run の応答からの確定結果</summary>
    /// <param name="exchange">run 指示の応答と worker の出力</param>
    /// <param name="workerExited">応答を得た後に worker が終了していたか</param>
    /// <param name="expectation">
    /// run に求めたテスト
    /// 判定の解釈に要る run の条件
    /// </param>
    /// <returns>
    /// 期限か常駐メモリの上限の超過は TimedOut の候補
    /// probe 上限到達だけでは時間切れは未確定
    /// 裏付けのある検出はテストの識別子を持つ Killed
    /// 生存は Survived
    /// 基準実行でも新規 host でも到達しなかった生存は計画が許すときだけ NoCoverage
    /// それ以外は runner の失敗の未判定
    /// </returns>
    public static MutantVerdict Judge(
        WorkerExchange exchange,
        bool workerExited,
        RunExpectation expectation
    )
    {
        if (exchange.Completed is not { } completed)
        {
            return VerdictInterpretation.Unobserved(exchange, workerExited);
        }

        if (completed.MutatedRoster is { } mutated)
        {
            var verdict = Judge(
                exchange with
                {
                    Response = completed with { MutatedRoster = null },
                },
                workerExited,
                expectation with
                {
                    Requested = mutated,
                }
            );
            return verdict is MutantVerdict.Killed killed
                ? Witness(
                    killed with
                    {
                        KillerName = completed.KillerTest,
                    },
                    expectation.Requested,
                    mutated
                )
                : verdict;
        }

        if (Ambiguity(expectation.Requested) is { } ambiguity)
        {
            return Unwitnessed(ambiguity);
        }

        if (
            completed.Reached is null
            && completed.Outcome is WorkerContract.OutcomeSurvived or WorkerContract.OutcomeKilled
        )
        {
            return Unwitnessed("the worker did not report whether the active mutant was reached");
        }

        return completed.Outcome switch
        {
            WorkerContract.OutcomeSurvived => Survival(completed, expectation),
            WorkerContract.OutcomeKilled => Detection(completed, expectation),
            WorkerContract.OutcomeHitLimit => Unwitnessed(
                "the probe budget is not a confirmed timeout"
            ),
            var unknown => Unwitnessed($"the worker reported an unknown run outcome '{unknown}'"),
        };
    }

    /// <summary>要求した全テストを変異のない対照の run がちょうど一度ずつ完了させてどれも失敗させなかったかの確かめ</summary>
    /// <param name="completed">全失敗の記録を求めた対照の run の応答</param>
    /// <param name="requested">対照に実行を求めたテストの識別子の列</param>
    /// <returns>
    /// 全テストが成功したなら不在
    /// そうでなければ対照が runner の失敗である理由
    /// </returns>
    public static UnjudgedCause.RunnerFailure? ControlFailure(
        WorkerResponse.RunCompleted completed,
        IReadOnlyList<string> requested
    )
    {
        if (Ambiguity(requested) is { } ambiguity)
        {
            return new UnjudgedCause.RunnerFailure(ambiguity);
        }

        if (
            completed.Outcome != WorkerContract.OutcomeSurvived
            || completed.FailedTestIds is { Count: > 0 }
        )
        {
            return new UnjudgedCause.RunnerFailure(
                $"the unmutated control run ended with '{completed.Outcome}' instead of passing every requested test"
            );
        }

        return Observed(completed, requested, everyTest: true) is { } defect
            ? new UnjudgedCause.RunnerFailure($"the unmutated control run {defect}")
            : null;
    }

    /// <summary>生存の裏付けの確かめと基準実行でも新規 host でも到達しなかった変異の未被覆への分類</summary>
    private static MutantVerdict Survival(
        WorkerResponse.RunCompleted completed,
        RunExpectation expectation
    )
    {
        if (Observed(completed, expectation.Requested, everyTest: true) is { } defect)
        {
            return Unwitnessed($"the worker reported survival but {defect}");
        }

        if (completed.FailedTestIds is { Count: > 0 } failedIds)
        {
            return Unwitnessed(
                $"the worker reported survival but {failedIds.Count} requested test(s) failed"
            );
        }

        return expectation.NoCoverageIfUnreached && completed.Reached == false
            ? new MutantVerdict.NoCoverage()
            : new MutantVerdict.Survived();
    }

    /// <summary>
    /// 検出の裏付けの確かめ
    /// 失敗したと示されたテストが一件以上あり変異へ到達しなかったと示されていないこと
    /// </summary>
    private static MutantVerdict Detection(
        WorkerResponse.RunCompleted completed,
        RunExpectation expectation
    )
    {
        if (
            Observed(completed, expectation.Requested, everyTest: expectation.AllFailures) is
            { } defect
        )
        {
            return Unwitnessed($"the worker reported a detection but {defect}");
        }

        if (completed.FailedTestIds is not { Count: > 0 } failedIds)
        {
            return Unwitnessed(
                "the worker reported a detection without naming a failed requested test"
            );
        }

        var witness = failedIds[0];
        return completed.Reached == false
            ? Unwitnessed(
                $"'{witness}' failed although the active mutant was never reached, so the failure is not attributable to it"
            )
            : new MutantVerdict.Killed(witness);
    }

    /// <summary>
    /// 完了と失敗の識別子の列による裏付けに見られる欠陥の記述
    /// 完了は要求したテストに一度ずつ帰属すること
    /// 失敗は完了したテストに一度ずつ帰属すること
    /// everyTest なら要求した全テストの完了も要件
    /// 欠陥が無ければ不在
    /// </summary>
    private static string? Observed(
        WorkerResponse.RunCompleted completed,
        IReadOnlyList<string> requested,
        bool everyTest
    )
    {
        if (completed.CompletedTestIds is not { } done || completed.FailedTestIds is not { } failed)
        {
            return "did not report which requested tests completed and failed";
        }

        var expected = requested.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in done)
        {
            if (!expected.Contains(id))
            {
                return $"reported the completion of '{id}', which was not requested";
            }

            if (!seen.Add(id))
            {
                return $"reported the completion of '{id}' more than once";
            }
        }

        var failures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in failed)
        {
            if (!seen.Contains(id))
            {
                return $"reported a failure of '{id}', which was not a completed requested test";
            }

            if (!failures.Add(id))
            {
                return $"reported the failure of '{id}' more than once";
            }
        }

        return everyTest && seen.Count != expected.Count
            ? $"completed {seen.Count} of {expected.Count} requested tests"
            : null;
    }

    /// <summary>
    /// 要求したテストの識別子が重なるか一件も無いときの記述
    /// 観測をテストへ帰属できる名簿なら不在
    /// </summary>
    private static string? Ambiguity(IReadOnlyList<string> requested)
    {
        if (requested.Count == 0)
        {
            return "no test was requested, so nothing can witness the verdict";
        }

        return requested.Distinct(StringComparer.Ordinal).Count() != requested.Count
            ? "the requested tests share an identifier, so an observation cannot be attributed to one test"
            : null;
    }

    /// <summary>変異後の名簿での検出から要求した名簿での検出への写像</summary>
    /// <param name="killed">変異後の名簿で最初に失敗したテストによる検出</param>
    /// <param name="requested">run に求めた無変異の名簿の識別子</param>
    /// <param name="mutated">変異の下で発見した名簿の識別子</param>
    /// <returns>
    /// 失敗したテストが要求した名簿にあればそのテストを添えた検出
    /// 失敗したテストが要求した名簿になければ変異後の名簿から消えた最初の要求したテストを添えた検出
    /// 変異後の名簿から消えた要求したテストも無ければ失敗したテストの表示名を添えた検出
    /// </returns>
    private static MutantVerdict.Killed Witness(
        MutantVerdict.Killed killed,
        IReadOnlyList<string> requested,
        IReadOnlyList<string> mutated
    )
    {
        if (requested.Contains(killed.KillerTest, StringComparer.Ordinal))
        {
            return new MutantVerdict.Killed(killed.KillerTest);
        }

        var present = mutated.ToHashSet(StringComparer.Ordinal);
        return requested.FirstOrDefault(id => !present.Contains(id)) is { } vanished
            ? new MutantVerdict.Killed(vanished)
            : killed;
    }

    /// <summary>裏付けの無い run の判定を確かめられなかった未判定</summary>
    private static MutantVerdict.Unjudged Unwitnessed(string detail) =>
        new(new UnjudgedCause.RunnerFailure(detail));
}

/// <summary>
/// run に求めたテスト
/// 応答を判定へ解釈するのに要る run の条件
/// </summary>
/// <param name="Requested">run に実行を求めたテストの識別子の実行順の列</param>
/// <param name="AllFailures">
/// 最初の失敗で打ち切らず全テストの結果を求めたかを示す値
/// 真なら検出でも全テストの完了が要件
/// </param>
/// <param name="NoCoverageIfUnreached">
/// 到達しなかった生存を未被覆にしてよいかを示す値
/// 基準実行でも通らなかった変異の strict の計画だけが真
/// </param>
public sealed record RunExpectation(
    IReadOnlyList<string> Requested,
    bool AllFailures,
    bool NoCoverageIfUnreached
);
