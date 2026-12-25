using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>build の記録から、検査器に開かせる build を組み立てることの検査</summary>
public sealed class ProbeSetupsFacts
{
    /// <summary>対象の project</summary>
    private const string Subject = "/work/Subject/Subject.csproj";

    /// <summary>テストの project</summary>
    private const string Tests = "/work/Tests/Tests.csproj";

    /// <summary>テストから届き、csc の記録が無い project</summary>
    private const string Middle = "/work/Middle/Middle.fsproj";

    /// <summary>テストから届かない project</summary>
    private const string Other = "/work/Other/Other.csproj";

    /// <summary>ProjectReference。テストは途中の project を経て対象に届く</summary>
    private static readonly Dictionary<string, IReadOnlySet<string>> References = new()
    {
        [Tests] = new HashSet<string> { Middle },
        [Middle] = new HashSet<string> { Subject },
        [Other] = new HashSet<string> { Subject },
    };

    /// <summary>全ての csc を起動の順に渡し、テストの project が必要とする project と、csc の記録が無い project が届く先を示すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async System.Threading.Tasks.Task Every_recorded_compile_is_handed_over_with_what_the_test_build_requires()
    {
        var setup = Read(Other, Subject, Tests)!;

        await Assert.That(setup.Compilations.Select(compile => (compile.Project, compile.Required))).IsEquivalentTo([(Other, false), (Subject, true), (Tests, true)]);
        await Assert.That(setup.Target).IsEqualTo(1);
        await Assert.That(setup.Unrecorded.Select(project => project.Project)).IsEquivalentTo([Middle]);
        await Assert.That(setup.Unrecorded[0].References).IsEquivalentTo([Subject]);
    }

    /// <summary>対象の csc が記録に無ければ、build を組み立てないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async System.Threading.Tasks.Task A_target_without_a_recorded_compile_opens_nothing() => await Assert.That(Read(Other, Tests)).IsNull();

    /// <summary>指定した project の csc だけを記録した build の組み立て</summary>
    private static Mutation.Protocol.ProbeSetup? Read(params string[] compiled)
    {
        var build = new RecordedBuild([.. compiled.Select(Compilation)], new Dictionary<string, IReadOnlySet<string>>(), References);
        var site = new CompilerSite("/sdk/csc.dll", Compilation(Subject).Invocation, new HashSet<string>(), new Dictionary<string, string>());
        return ProbeSetups.Read(build, site, Tests, "/work/Tests/bin", new AssemblyRewrites(new Build()));
    }

    /// <summary>project の csc の記録</summary>
    private static RecordedCompilation Compilation(string project) =>
        new(new CscInvocation(project, ["/target:library"], Path.ChangeExtension(project, ".dll")), "net10.0", null, null);
}
