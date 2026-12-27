using Mutation.Application;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using Mutation.Infrastructure.Snapshot;
using TypeModeling.Domain;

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

    /// <summary>基準経路の記録の置き場の占有。変異検査の走行とは置き場が別なので、同じ出力先でも並べて使える</summary>
    /// <param name="outputDirectory">基準経路の出力先の絶対 path。無ければ作る</param>
    /// <returns>基準経路の間だけ持ち、破棄すると手放す占有か、占有できない理由</returns>
    public static Result<IDisposable, PipelineFailure> OwnOutput(string outputDirectory) =>
        OutputOwnership.Acquire(ReferenceReports.DirectoryOf(outputDirectory));
}
