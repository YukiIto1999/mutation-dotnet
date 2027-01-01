using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker の xunit v2 UID と VSTest の xunit adapter で全件実行したときの TRX にある testId の対応</summary>
/// <remarks>
/// UID は FluentResults 695e9189 の net8.0 で worker が発見した UID
/// testId は独立した `dotnet test` の native TRX に表れた値
/// </remarks>
public sealed class XunitVstestTestIdsFacts
{
    /// <summary>CheckReasonsTests.HasException_WithRootError の worker UID</summary>
    internal const string FirstUid = "a3fa99b5697228d49dbaf135807146153c0bf059";

    /// <summary>FirstUid の native TRX の testId</summary>
    internal const string FirstTrx = "f6ec6d1d-49fb-11ec-22e8-2f138f53c3b5";

    /// <summary>CheckReasonsTests.HasExceptionWithPredicate_WithRootError の worker UID</summary>
    internal const string SecondUid = "7cae535ddb127acb1b6cecc20d5f202984ea9da2";

    /// <summary>SecondUid の native TRX の testId</summary>
    internal const string SecondTrx = "2d243214-ce0f-0c05-4f42-b09f26eed8ee";

    /// <summary>source で確認した adapter の版</summary>
    internal const string Known = "2.4.5+1caef2f33e";

    /// <summary>.NET 向けの adapter の file 名</summary>
    internal const string CoreAdapter = "xunit.runner.visualstudio.dotnetcore.testadapter.dll";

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

    /// <summary>xunit v2 の UID と確認済みの adapter 一つだけが揃うという条件を満たさない出力は導出せず従来の別記録に残すこと</summary>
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

    /// <summary>テスト assembly の隣に置いた file だけを持つ一時的な出力 directory</summary>
    internal sealed class Deployment : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory(
            "xunit-vstest-ids-"
        );

        /// <summary>出力 directory の中のテスト assembly の path(file 自体の作成なし)</summary>
        public string TestAssembly => Path.Combine(directory.FullName, "Tests.dll");

        /// <summary>空の file を置き ProductVersion を持つ assembly も置いた出力</summary>
        /// <param name="files">file 名と ProductVersion(版が無ければ空の file)</param>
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
