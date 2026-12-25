using Microsoft.Build.Logging.StructuredLogger;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>対象の参照用の形が変わったときに作り直す csc の特定の検査</summary>
public sealed class CompilerDependentsFacts
{
    /// <summary>対象の project</summary>
    private const string Subject = "/work/Subject/Subject.csproj";

    /// <summary>対象を参照するテストの project</summary>
    private const string Tests = "/work/Tests/Tests.csproj";

    /// <summary>テストから届くほかの project</summary>
    private const string Middle = "/work/Middle/Middle.fsproj";

    /// <summary>テストから対象へ届く途中の project に csc の記録が無ければ、作り直しを追えないこと</summary>
    /// <param name="middle">途中の project が参照する project</param>
    /// <param name="traceable">作り直しを全て追えるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(Subject, false)]
    [Arguments("/work/Other/Other.csproj", true)]
    public async System.Threading.Tasks.Task A_dependent_without_a_recorded_csc_is_an_obstacle(string middle, bool traceable)
    {
        var subject = Compilation(Subject);
        var tests = Compilation(Tests);
        var build = new RecordedBuild([subject, tests], new Dictionary<string, IReadOnlySet<string>>(), new Dictionary<string, IReadOnlySet<string>>
        {
            [Tests] = new HashSet<string> { Middle },
            [Middle] = new HashSet<string> { middle },
        });
        var site = new CompilerSite("/sdk/csc.dll", subject.Invocation, new HashSet<string>(), new Dictionary<string, string>());

        var (dependents, obstacle) = CompilerDependents.Read(build, site, Tests, new AssemblyRewrites(new Build()));

        await Assert.That(dependents.Select(dependent => dependent.Project)).IsEquivalentTo([Tests]);
        await Assert.That(obstacle is null).IsEqualTo(traceable);
        if (!traceable)
        {
            await Assert.That(obstacle!).Contains("Middle.fsproj");
        }
    }

    /// <summary>project の csc の記録</summary>
    private static RecordedCompilation Compilation(string project) =>
        new(new CscInvocation(project, ["/target:library"], Path.ChangeExtension(project, ".dll")), "net10.0", null, null);
}
