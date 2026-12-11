using Mutation.Application;
using Mutation.Infrastructure.Reference;

namespace Mutation.Composition;

/// <summary>基準経路の公開 application 入口と外部依存の組み立て</summary>
public static class BuildReference
{
    /// <summary>基準経路の adapter の配線</summary>
    /// <returns>単体変異を source に当てて新規 process で判定する operation</returns>
    public static ReplayReference Create() =>
        new(
            new ReferenceWorkspaces(),
            new ReferenceBuilds(),
            new ReferenceMutants(),
            new NativeTestRuns(),
            new ReferenceReports()
        );
}
