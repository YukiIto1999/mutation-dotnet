using Mutation.Domain;

namespace Mutation.Application;

/// <summary>元の build が成功して単体の source 変異が選ばれた試行</summary>
/// <param name="Request">操作の入力</param>
/// <param name="Layout">作業領域の配置</param>
/// <param name="Projects">作業領域での対象とテストの project</param>
/// <param name="Mutant">実行する候補</param>
/// <param name="Launch">元の build のテストの起動の特定</param>
/// <param name="Control">
/// 元の build の binlog
/// 変異の build の失敗を source の拒否に帰属させる対照
/// </param>
internal sealed record ReferenceTrial(
    ReferenceRequest Request,
    ReferenceLayout Layout,
    TargetProjects Projects,
    ReferenceMutant Mutant,
    NativeTestLaunch Launch,
    string Control
)
{
    /// <summary>試行で実際に得た観測と判定の記録</summary>
    /// <param name="baseline">元の build のテスト実行</param>
    /// <param name="mutated">変異の build のテスト実行</param>
    /// <param name="buildFailure">変異の build の失敗</param>
    /// <param name="verdict">観測から確定できた判定</param>
    /// <returns>判定と根拠の観測</returns>
    public ReferenceResult Recorded(
        NativeTestRun baseline,
        NativeTestRun? mutated,
        ReferenceFailure? buildFailure,
        ReferenceVerdict verdict
    ) =>
        new(
            Request.Projects,
            Layout,
            Mutant,
            Launch,
            Request.TestUids,
            baseline,
            mutated,
            buildFailure,
            verdict
        );
}
