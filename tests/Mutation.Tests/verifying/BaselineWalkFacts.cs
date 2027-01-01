using Mutation.Domain;
using Mutation.Infrastructure.Workers;
using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>strict の基準観測が直列の対照を証明付き共有実行の根拠として採るか採れない理由を残すかの検査</summary>
/// <remarks>
/// 発見・一括の対照・直列の対照に答える台本の worker
/// 根拠の単位は対照の名簿の連番で返却
/// </remarks>
public sealed class BaselineWalkFacts
{
    /// <summary>台本の worker が発見する名簿</summary>
    private static readonly string[] Roster = ["A", "B", "C"];

    /// <summary>名簿と違う順で名簿を一度ずつ覆う単位</summary>
    private const string ValidUnits = "B;C,A";

    /// <summary>名簿を一度ずつ記録した直列の結果</summary>
    private const string AllTests = "C,A,B";

    /// <summary>直列の対照に答える台本のキー(一括の対照で測った所要時間を名簿の順に添えたもの)</summary>
    private const string CostedKey = "serial-control:3,1,2";

    /// <summary>
    /// 一括の対照の所要時間を添えて一度だけ直列の対照を採りその単位を名簿の連番へ写して単位の外と共有するテストを保つこと
    /// 直列を求めなければ根拠も理由も残さないこと
    /// </summary>
    /// <param name="walk">直列の対照を求めるか</param>
    /// <param name="units">
    /// 期待する単位の連番(単位を ; で区切る形式)
    /// 根拠が無ければ空
    /// </param>
    /// <returns>worker の基準観測を含む非同期検査</returns>
    [Test]
    [Arguments(true, "1;2,0")]
    [Arguments(false, "")]
    public async Task Serial_units_become_roster_positions_of_the_control(bool walk, string units)
    {
        using var run = new ScriptedWorkerRun([
            .. Baseline,
            Serial(CostedKey, AllTests, ValidUnits),
        ]);

        var profile = await ObserveAsync(run, walk);

        await Assert.That(Units(profile.Walk)).IsEqualTo(units);
        await Assert
            .That(profile.Walk?.SharedFixture.Select(test => test.Value).Single() ?? -1)
            .IsEqualTo(walk ? 2 : -1);
        await Assert.That(profile.WalkAbsence).IsNull();
    }

    /// <summary>名簿と一対一に対応しない結果か名簿をちょうど一度ずつ覆わない単位は根拠にせず理由を残すこと</summary>
    /// <param name="tests">直列の結果に並べるテスト</param>
    /// <param name="units">
    /// 単位
    /// 単位を ; で区切り空の単位も書ける形式
    /// </param>
    /// <returns>worker の基準観測を含む非同期検査</returns>
    [Test]
    [Arguments("A,B", "A;B")]
    [Arguments("A,B,D", "A;B,C")]
    [Arguments("A,B,B", "A;B,C")]
    [Arguments("A,B,C", "A;;B,C")]
    [Arguments("A,B,C", "A,B")]
    [Arguments("A,B,C", "A,A;B")]
    [Arguments("A,B,C", "A,B;D")]
    public async Task Serial_answers_that_do_not_cover_the_roster_once_leave_a_reason_instead_of_a_walk(
        string tests,
        string units
    )
    {
        using var run = new ScriptedWorkerRun([
            .. Baseline,
            Serial("serial-control", tests, units),
        ]);

        var profile = await ObserveAsync(run, walk: true);

        await Assert.That(profile.Walk).IsNull();
        await Assert.That(profile.WalkAbsence).IsNotNullOrEmpty();
    }

    /// <summary>直列の対照の全件成功と共有範囲を確認できなければ証明付き実行を使わず理由を残すこと</summary>
    [Test]
    [Arguments("wrong-response", "直列の対照に応答がない")]
    [Arguments("failure", "成功")]
    [Arguments("unknown-fixture", "fixture")]
    public async Task A_serial_control_without_valid_evidence_cannot_certify_a_walk(
        string defect,
        string reason
    )
    {
        var serial = (WorkerResponse.SerialControlled)
            Serial("serial-control", AllTests, ValidUnits).Answer;
        WorkerResponse answer = defect switch
        {
            "failure" => serial with
            {
                Tests =
                [
                    Passed("A"),
                    Passed("B") with
                    {
                        Status = WorkerContract.StatusFailed,
                    },
                    Passed("C"),
                ],
            },
            "unknown-fixture" => serial with { SharedFixtureTests = ["C", "D"] },
            _ => new WorkerResponse.Done(),
        };
        using var run = new ScriptedWorkerRun([.. Baseline, ("serial-control", answer)]);

        var profile = await ObserveAsync(run, walk: true);

        await Assert.That(profile.Walk).IsNull();
        await Assert.That(profile.WalkAbsence).Contains(reason);
    }

    /// <summary>所要時間の順で成功しなければ名簿の順でもう一度だけ採りそれも成功しなければ理由を残すこと</summary>
    /// <param name="rosterOrderPasses">名簿の順の直列の対照が全テストの成功を返すか</param>
    /// <returns>worker の基準観測を含む非同期検査</returns>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_order_dependent_failure_is_retried_once_in_roster_order(
        bool rosterOrderPasses
    )
    {
        (string Key, WorkerResponse Answer)[] serial = rosterOrderPasses
            ?
            [
                (CostedKey, new WorkerResponse.Failed("order dependent")),
                Serial("serial-control", AllTests, ValidUnits),
            ]
            : [(CostedKey, new WorkerResponse.Failed("order dependent"))];
        using var run = new ScriptedWorkerRun([.. Baseline, .. serial]);

        var profile = await ObserveAsync(run, walk: true);

        await Assert.That(Units(profile.Walk)).IsEqualTo(rosterOrderPasses ? "1;2,0" : "");
        await Assert.That(profile.WalkAbsence is null).IsEqualTo(rosterOrderPasses);
    }

    /// <summary>発見と一括の対照の台本(一括の対照では全テストが成功)</summary>
    private static (string Key, WorkerResponse Answer)[] Baseline =>
        [
            ScriptedWorkerRun.DiscoverAnswer(new WorkerResponse.Discovered(Roster)),
            (
                ScriptedWorkerRun.BatchBaselineKey,
                new WorkerResponse.Baselined([.. Roster.Select(Passed)], [], 3)
            ),
        ];

    /// <summary>strict の基準観測</summary>
    /// <param name="run">台本の worker</param>
    /// <param name="walk">直列の対照を求めるか</param>
    /// <returns>成功した基準観測</returns>
    private static async Task<BaselineProfile> ObserveAsync(ScriptedWorkerRun run, bool walk)
    {
        var observed = await new WorkerRuns(run.Launch.Host).ObserveAsync(
            run.Launch,
            1,
            VerificationMode.Strict,
            walk,
            CancellationToken.None
        );
        return observed.IsFailed(out var failure, out var profile)
            ? throw new InvalidOperationException($"{failure}")
            : profile;
    }

    /// <summary>直列の対照の答え</summary>
    /// <param name="key">台本のキー</param>
    /// <param name="tests">結果に並べるテスト</param>
    /// <param name="units">単位(単位を ; で区切る形式)</param>
    /// <returns>単位の外と C を共有する直列の対照の台本の一件</returns>
    private static (string Key, WorkerResponse Answer) Serial(
        string key,
        string tests,
        string units
    ) =>
        (
            key,
            new WorkerResponse.SerialControlled(
                [.. tests.Split(',').Select(Passed)],
                [],
                [
                    .. units
                        .Split(';')
                        .Select(unit =>
                            (IReadOnlyList<string>)
                                unit.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        ),
                ],
                [Roster[2]]
            )
        );

    /// <summary>根拠の単位を連番で書いた文字列</summary>
    /// <param name="walk">根拠(無ければ空)</param>
    /// <returns>単位を ; で区切り単位の中を , で区切った連番</returns>
    private static string Units(WalkBasis? walk) =>
        walk is null
            ? ""
            : string.Join(
                ';',
                walk.Units.Select(unit => string.Join(',', unit.Select(test => test.Value)))
            );

    /// <summary>テストごとに異なる所要時間</summary>
    /// <param name="id">テストの識別子</param>
    /// <returns>ミリ秒単位の所要時間</returns>
    private static double Cost(string id) =>
        id switch
        {
            "A" => 3,
            "B" => 1,
            _ => 2,
        };

    /// <summary>成功した一テストの観測</summary>
    /// <param name="id">テストの識別子</param>
    /// <returns>被覆を持たない成功の観測</returns>
    private static WorkerTestResult Passed(string id) =>
        new(id, id, Cost(id), WorkerContract.StatusPassed, [], 0, []);
}
