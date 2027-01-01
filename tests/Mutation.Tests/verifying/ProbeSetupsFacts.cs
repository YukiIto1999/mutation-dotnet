using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using LoggedTask = Microsoft.Build.Logging.StructuredLogger.Task;

namespace Mutation.Tests;

/// <summary>build の記録から検査器に開かせる build を組み立てることの検査</summary>
public sealed class ProbeSetupsFacts
{
    /// <summary>対象の project</summary>
    private const string Subject = "/work/Subject/Subject.csproj";

    /// <summary>テストの project</summary>
    private const string Tests = "/work/Tests/Tests.csproj";

    /// <summary>テストから届き csc の記録が無い project</summary>
    private const string Middle = "/work/Middle/Middle.fsproj";

    /// <summary>途中の project が参照し csc の記録が無い project</summary>
    private const string Leaf = "/work/Leaf/Leaf.vbproj";

    /// <summary>テストから届かない project</summary>
    private const string Other = "/work/Other/Other.csproj";

    /// <summary>対象の csc として使う実在する assembly</summary>
    private static readonly string Compiler = typeof(ProbeSetupsFacts).Assembly.Location;

    /// <summary>
    /// ProjectReference
    /// テストが途中の project を経て対象に届く経路
    /// </summary>
    private static readonly Dictionary<string, IReadOnlySet<string>> References = new()
    {
        [Tests] = new HashSet<string> { Middle },
        [Middle] = new HashSet<string> { Leaf, Subject },
        [Other] = new HashSet<string> { Subject },
    };

    /// <summary>
    /// 全ての csc を起動の順に渡すこと
    /// テストの project が必要とする project を示すこと
    /// csc の記録が無い project が届く先を示すこと
    /// </summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async System.Threading.Tasks.Task Every_recorded_compile_is_handed_over_with_what_the_test_build_requires()
    {
        var setup = Read(Other, Subject, Tests)!;

        await Assert
            .That(setup.Compilations.Select(compile => (compile.Project, compile.Required)))
            .IsEquivalentTo([(Other, false), (Subject, true), (Tests, true)]);
        await Assert.That(setup.Target).IsEqualTo(1);
        await Assert
            .That(
                string.Join(
                    ' ',
                    setup.Unrecorded.Select(project =>
                        $"{project.Project}:{string.Join(',', project.References)}"
                    )
                )
            )
            .IsEqualTo($"{Leaf}: {Middle}:{Leaf},{Subject}");
    }

    /// <summary>対象と異なる csc で compile した project と csc の後で出力を書き換えうる project だけに検査器が使えない理由を添えること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async System.Threading.Tasks.Task Compiles_by_another_compiler_or_with_a_suspected_rewrite_carry_an_obstacle()
    {
        var recorded = new Build();
        var project = new Project { Name = "Subject.csproj", ProjectFile = Subject };
        project.AddChild(
            new LoggedTask
            {
                Name = "Csc",
                CommandLineArguments =
                    $"/target:library /out:{Path.ChangeExtension(Subject, ".dll")}",
            }
        );
        recorded.AddChild(project);

        var setup = Read(
            recorded,
            [
                Compilation(Other, typeof(TestAttribute).Assembly.Location),
                Compilation(Subject),
                Compilation(Tests),
            ]
        )!;

        await Assert.That(setup.Compilations[0].Obstacle).Contains("対象と異なる csc");
        await Assert.That(setup.Compilations[1].Obstacle).IsNull();
        await Assert
            .That(setup.Compilations[2].Obstacle)
            .IsNotNull()
            .And.DoesNotContain("対象と異なる csc");
    }

    /// <summary>対象の csc が記録に無ければ同じ project の別の出力の csc があっても build を組み立てないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async System.Threading.Tasks.Task A_target_without_a_recorded_compile_opens_nothing()
    {
        var other = Compilation(Subject);

        await Assert
            .That(
                Read(
                    new Build(),
                    [
                        other with
                        {
                            Invocation = other.Invocation with
                            {
                                OutputPath = "/work/Subject/other.dll",
                            },
                        },
                        Compilation(Tests),
                    ]
                )
            )
            .IsNull();
    }

    /// <summary>指定した project の csc だけを記録した build の組み立て</summary>
    private static Mutation.Protocol.ProbeSetup? Read(params string[] compiled) =>
        Read(new Build(), [.. compiled.Select(project => Compilation(project))]);

    /// <summary>csc の記録からの build の組み立て</summary>
    /// <param name="recorded">task の記録</param>
    /// <param name="compilations">csc の記録</param>
    private static Mutation.Protocol.ProbeSetup? Read(
        Build recorded,
        IReadOnlyList<RecordedCompilation> compilations
    )
    {
        var build = new RecordedBuild(
            compilations,
            new Dictionary<string, IReadOnlySet<string>>(),
            References
        );
        var site = new CompilerSite(
            Compiler,
            Compilation(Subject).Invocation,
            new HashSet<string>(),
            new Dictionary<string, string>()
        );
        return ProbeSetups.Read(
            build,
            site,
            Tests,
            "/work/Tests/bin",
            new AssemblyRewrites(recorded)
        );
    }

    /// <summary>project の csc の記録</summary>
    private static RecordedCompilation Compilation(string project, string? compiler = null) =>
        new(
            new CscInvocation(project, ["/target:library"], Path.ChangeExtension(project, ".dll")),
            "net10.0",
            null,
            null
        )
        {
            Compiler = compiler ?? Compiler,
        };
}
