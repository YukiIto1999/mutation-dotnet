using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using static Mutation.Tests.XunitVstestTestIdsFacts;

namespace Mutation.Tests;

/// <summary>worker の名簿と全件成功した単体ビルドの TRX の testId を対応させる照合の検査</summary>
/// <remarks>
/// UID は FluentResults 695e9189 の net8.0 で worker が発見した UID
/// testId は独立した `dotnet test` の native TRX に表れた値
/// </remarks>
public sealed class XunitVstestTestIdsCorrelationFacts
{
    /// <summary>CheckReasonsTests.HasExceptionInNestedError_WithRootError の native TRX の testId</summary>
    private const string ThirdTrx = "aad410bd-e438-e6dd-98e2-3334e777f569";

    /// <summary>FirstUid の worker と native TRX が記録した表示名</summary>
    private const string FirstName =
        "FluentResults.Test.CheckReasonsTests.HasException_WithRootError";

    /// <summary>SecondUid の worker と native TRX が記録した表示名</summary>
    private const string SecondName =
        "FluentResults.Test.CheckReasonsTests.HasExceptionWithPredicate_WithRootError";

    /// <summary>Tec の独立した native 実行で発見した MTP の UID</summary>
    private const string MtpUid =
        "Tec.Core.Assigning.Tests.OrderAssigning.1.1.Handing_an_order_to_a_member_stacks_who_holds_it_and_the_day_it_was_handed.1.1.0";

    /// <summary>表示名が同じ別の UID を記録順に関係なくそれぞれの worker のテストへ対応させること</summary>
    [Test]
    public async Task Same_named_tests_follow_their_own_uids()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        var problem = Correlate(deployment, [SecondTrx, FirstTrx], out var positions);
        await Assert.That(problem).IsNull();
        await Assert.That(positions![FirstTrx]).IsEqualTo(0);
        await Assert.That(positions[SecondTrx]).IsEqualTo(1);
    }

    /// <summary>別の build の adapter が付けた識別子や別のテストの記録を件数と表示名が同じでも元の名簿に対応させないこと</summary>
    [Test]
    public async Task Mismatched_source_identity_stays_pending()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        string[][] recorded =
        [
            ["7aff8999-3900-7ab4-d040-96b985027aab", SecondTrx], // FirstUid を .NET Framework の executor で導出した値
            [FirstTrx, ThirdTrx],
        ];
        foreach (var ids in recorded)
        {
            var problem = Correlate(deployment, ids, out var positions);
            await Assert.That(problem?.Reason).IsEqualTo("worker-baseline-mismatch");
            await Assert.That(positions).IsNull();
        }
        var duplicate = Correlate(deployment, [FirstTrx, FirstTrx], out var duplicatePositions);
        await Assert.That(duplicate?.Reason).IsEqualTo("baseline-duplicate-test-id");
        await Assert.That(duplicatePositions).IsNull();
    }

    /// <summary>導出を確認できない adapter では単体の結果を元の名簿へ対応させず未判定にもしないこと</summary>
    [Test]
    public async Task Unverified_adapter_keeps_the_separate_roster()
    {
        using var deployment = Deployment.With(
            ("xunit.core.dll", null),
            (CoreAdapter, "2.4.3+1b45f5407b")
        );
        var problem = Correlate(deployment, [SecondTrx, FirstTrx], out var positions);
        await Assert.That(problem).IsNull();
        await Assert.That(positions).IsNull();
    }

    /// <summary>導出した UID が一致してもその UID の表示名が元の名簿と異なれば対応させず異なる表示名を示して未判定にすること</summary>
    [Test]
    public async Task Changed_display_name_at_a_matching_uid_stays_pending()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        var problem = Correlate(
            Vstest(deployment),
            [(FirstUid, FirstName), (SecondUid, SecondName)],
            [
                (
                    SecondTrx,
                    "FluentResults.Test.CheckReasonsTests.HasExceptionWithPredicate_WithoutRootError"
                ),
                (FirstTrx, FirstName),
            ],
            out var positions
        );
        await Assert.That(problem?.Reason).IsEqualTo("worker-baseline-mismatch");
        await Assert.That(problem!.Detail).Contains(SecondTrx);
        await Assert.That(problem.Detail).Contains(SecondName);
        await Assert.That(positions).IsNull();
    }

    /// <summary>MTP の worker の名簿は server mode の結果の UID だけで対応させ表示名の違いで未判定にしないこと</summary>
    [Test]
    public async Task Mtp_worker_roster_keeps_matching_by_identifier()
    {
        var launch = new NativeTestLaunch(
            NativeRunner.TestingPlatformApplication,
            "Tests.csproj",
            typeof(XunitVstestTestIdsFacts).Assembly.Location,
            "Release"
        );
        var problem = Correlate(
            launch,
            [(MtpUid, "worker の表示名")],
            [(MtpUid, "実行体の表示名")],
            out var positions
        );
        await Assert.That(problem).IsNull();
        await Assert.That(positions![MtpUid]).IsEqualTo(0);
    }

    /// <summary>表示名が同じ二件からなる worker の名簿とその表示名を記録して全件成功した単体ビルドの TRX の照合</summary>
    private static ReferenceVerdict.Unjudged? Correlate(
        Deployment deployment,
        string[] recorded,
        out IReadOnlyDictionary<string, int>? positions
    ) =>
        Correlate(
            Vstest(deployment),
            [(FirstUid, "SameName"), (SecondUid, "SameName")],
            [.. recorded.Select(id => (id, "SameName"))],
            out positions
        );

    /// <summary>worker の名簿と全件成功した単体ビルドの TRX の照合</summary>
    /// <param name="launch">単体ビルドのテストの起動の特定</param>
    /// <param name="observed">worker が観測した UID と表示名の発見順の列</param>
    /// <param name="recorded">TRX が記録した testId と表示名の列</param>
    /// <param name="positions">対応を確認した testId から worker の名簿の位置への対応</param>
    /// <returns>未判定の理由か不在</returns>
    private static ReferenceVerdict.Unjudged? Correlate(
        NativeTestLaunch launch,
        (string Uid, string Name)[] observed,
        (string Id, string Name)[] recorded,
        out IReadOnlyDictionary<string, int>? positions
    )
    {
        var roster = observed
            .Select((test, index) => new TestCaseInfo(new TestIndex(index), test.Name, 1, test.Uid))
            .ToArray();
        var baseline = new NativeTestRun(
            new NativeTestCompletion.Passed(),
            [
                .. recorded.Select(test => new NativeTestResult(
                    test.Id,
                    test.Name,
                    NativeTestOutcome.Passed,
                    "Passed"
                )),
            ],
            0,
            [],
            null,
            "",
            0
        );
        return ReplayReference.BaselineProblem(
            new NativeTestRuns(),
            roster,
            launch,
            baseline,
            null,
            out positions
        );
    }

    /// <summary>出力 directory のテスト assembly を VSTest で起動する特定</summary>
    private static NativeTestLaunch Vstest(Deployment deployment) =>
        new(NativeRunner.Vstest, "Tests.csproj", deployment.TestAssembly, "Release");
}
