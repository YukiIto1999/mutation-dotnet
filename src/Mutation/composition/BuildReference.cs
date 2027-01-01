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

    /// <summary>
    /// 基準経路の記録の置き場の占有
    /// 置き場が別なので同じ出力先でも変異検査の走行と併用可能
    /// </summary>
    /// <param name="outputDirectory">基準経路の出力先の絶対 path(無ければ作成)</param>
    /// <returns>基準経路の間だけ持って破棄すると手放す占有か占有できない理由</returns>
    public static Result<IDisposable, PipelineFailure> OwnOutput(string outputDirectory) =>
        OutputOwnership.Acquire(ReferenceReports.DirectoryOf(outputDirectory));
}
