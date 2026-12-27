using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker の xunit v2 UID と、VSTest の xunit adapter の全件実行の TRX の testId の対応</summary>
/// <remarks>UID と testId は FluentResults 695e9189 の net8.0 で worker が発見した UID と、独立した `dotnet test` の native TRX に表れた値</remarks>
public sealed class XunitVstestTestIdsFacts
{
    /// <summary>CheckReasonsTests.HasException_WithRootError の worker UID</summary>
    private const string FirstUid = "a3fa99b5697228d49dbaf135807146153c0bf059";

    /// <summary>FirstUid の native TRX の testId</summary>
    private const string FirstTrx = "f6ec6d1d-49fb-11ec-22e8-2f138f53c3b5";

    /// <summary>CheckReasonsTests.HasExceptionWithPredicate_WithRootError の worker UID</summary>
    private const string SecondUid = "7cae535ddb127acb1b6cecc20d5f202984ea9da2";

    /// <summary>SecondUid の native TRX の testId</summary>
    private const string SecondTrx = "2d243214-ce0f-0c05-4f42-b09f26eed8ee";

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

    /// <summary>source で確認した adapter の版</summary>
    private const string Known = "2.4.5+1caef2f33e";

    /// <summary>.NET 向けの adapter の file 名</summary>
    private const string CoreAdapter = "xunit.runner.visualstudio.dotnetcore.testadapter.dll";

    /// <summary>表示名に依存しない native TRX の識別子との一致</summary>
    [Test]
    public async Task Worker_uid_matches_the_saved_native_report()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        var result = XunitVstestTestIds.Map(deployment.TestAssembly, [FirstUid, SecondUid]);
        await Assert.That(result.HasValue).IsTrue();
        await Assert
            .That(
                result!.Value.Match(
                    ids => ids[FirstTrx] == 0 && ids[SecondTrx] == 1 && ids.Count == 2,
                    _ => false
                )
            )
            .IsTrue();
    }

    /// <summary>xunit v2 の UID と確認済みの adapter が一つだけ揃わない出力は導出せず、従来の別記録に残すこと</summary>
    [Test]
    public async Task Unverified_deployments_have_no_derivation()
    {
        (string, string?)[][] deployments =
        [
            [(CoreAdapter, Known)],
            [("xunit.core.dll", null)],
            [("xunit.core.dll", null), (CoreAdapter, "2.4.3+1b45f5407b")],
            [
                ("xunit.core.dll", null),
                ("xunit.runner.visualstudio.testadapter.dll", "2.5.8+bd6d97b49a"),
            ],
            [("xunit.core.dll", null), ("xunit.runner.visualstudio.uwp.testadapter.dll", Known)],
            [
                ("xunit.core.dll", null),
                (CoreAdapter, Known),
                ("xunit.runner.visualstudio.testadapter.dll", Known),
            ],
        ];
        foreach (var files in deployments)
        {
            using var deployment = Deployment.With(files);
            await Assert
                .That(XunitVstestTestIds.Map(deployment.TestAssembly, [FirstUid]).HasValue)
                .IsFalse();
        }
    }

    /// <summary>同じ testId になる UID の組を一件に畳まないこと</summary>
    [Test]
    public async Task Repeated_uid_has_no_proved_correspondence()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        var result = XunitVstestTestIds.Map(
            deployment.TestAssembly,
            [FirstUid, SecondUid, FirstUid]
        );
        await Assert
            .That(result!.Value.Match(_ => "accepted", failure => failure.Stage))
            .IsEqualTo("uid-evidence");
    }

    /// <summary>表示名が同じ別の UID を、記録順に関係なくそれぞれの worker のテストへ対応させること</summary>
    [Test]
    public async Task Same_named_tests_follow_their_own_uids()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        var problem = Correlate(deployment, [SecondTrx, FirstTrx], out var positions);
        await Assert.That(problem).IsNull();
        await Assert.That(positions![FirstTrx]).IsEqualTo(0);
        await Assert.That(positions[SecondTrx]).IsEqualTo(1);
    }

    /// <summary>別の build の adapter が付けた識別子や別のテストの記録を、件数と表示名が同じでも元の名簿に対応させないこと</summary>
    [Test]
    public async Task Mismatched_source_identity_stays_pending()
    {
        using var deployment = Deployment.With(("xunit.core.dll", null), (CoreAdapter, Known));
        string[][] recorded =
        [
            ["7aff8999-3900-7ab4-d040-96b985027aab", SecondTrx], // FirstUid を .NET Framework の executor で導出した値。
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

    /// <summary>導出を確認できない adapter では単体の結果を元の名簿へ対応させず、未判定にもしないこと</summary>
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

    /// <summary>導出した UID が一致しても、その UID の表示名が元の名簿と異なれば対応させず、異なる表示名を示して未判定にすること</summary>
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

    /// <summary>MTP の worker の名簿は server mode の結果の UID だけで対応させ、表示名の違いで未判定にしないこと</summary>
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

    /// <summary>同じ表示名の二件の worker の名簿と、同じ表示名を記録して全件成功した単体ビルドの TRX の照合</summary>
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

    /// <summary>worker の名簿と、全件成功した単体ビルドの TRX の照合</summary>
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

    /// <summary>テスト assembly の隣に置いた file だけを持つ一時的な出力 directory</summary>
    private sealed class Deployment : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory(
            "xunit-vstest-ids-"
        );

        /// <summary>出力 directory の中のテスト assembly の path。file 自体は作らない</summary>
        public string TestAssembly => Path.Combine(directory.FullName, "Tests.dll");

        /// <summary>空の file と、ProductVersion を持つ assembly を置いた出力</summary>
        /// <param name="files">file 名と ProductVersion。版が無ければ空の file</param>
        /// <returns>出力 directory</returns>
        public static Deployment With(params (string Name, string? Version)[] files)
        {
            var deployment = new Deployment();
            foreach (var (name, version) in files)
            {
                var path = Path.Combine(deployment.directory.FullName, name);
                if (version is null)
                {
                    File.WriteAllBytes(path, []);
                    continue;
                }

                var emitted = CSharpCompilation
                    .Create(
                        Path.GetFileNameWithoutExtension(name),
                        [
                            CSharpSyntaxTree.ParseText(
                                $"[assembly: System.Reflection.AssemblyInformationalVersion(\"{version}\")]"
                            ),
                        ],
                        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
                        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                    )
                    .Emit(path);
                if (!emitted.Success)
                {
                    throw new InvalidOperationException(string.Join("\n", emitted.Diagnostics));
                }
            }

            return deployment;
        }

        /// <inheritdoc />
        public void Dispose() => directory.Delete(recursive: true);
    }
}
