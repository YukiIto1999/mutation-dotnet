
namespace Mutation.Domain;

/// <summary>worker の起動と初期化に要る情報一式</summary>
/// <param name="Host">worker を起動する host 実行体と worker assembly</param>
/// <param name="TestAssemblyPath">テスト assembly の絶対 path</param>
/// <param name="MutatedDirectory">変異 assembly の置き場</param>
/// <param name="TargetAssemblyName">差し替え対象 assembly の単純名</param>
/// <param name="ResultsDirectory">worker 内のテスト実行体が成果物を書く directory</param>
/// <param name="Original">切替コードを持たない元の成果物での対照実行の指定</param>
public sealed record WorkerLaunchPlan(
    WorkerHost Host,
    string TestAssemblyPath,
    string MutatedDirectory,
    string TargetAssemblyName,
    string ResultsDirectory,
    bool Original = false
)
{
    /// <summary>テスト実行体に固有の起動環境を選ぶビルド時の起動方式</summary>
    internal NativeRunner? TestRunner { get; init; }

    /// <summary>テスト実行体と同じ配備環境を要求できる、結果を継承しない厳密走行</summary>
    internal bool Strict { get; init; }

    /// <summary>worker が発見した名簿から除くテストの trait の条件</summary>
    internal TestTraitExclusion ExcludedTraits { get; init; } = TestTraitExclusion.None;

    /// <summary>worker の応答を待つ時計。指定しなければ実時間を測る</summary>
    internal WorkerTiming Timing { get; init; } = WorkerTiming.System;
}
