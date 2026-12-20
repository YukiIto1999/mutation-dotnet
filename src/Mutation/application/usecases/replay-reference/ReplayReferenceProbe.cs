using Mutation.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>対象を compile した build の csc と同じ compiler の検査器での、変異の編集の compile の失敗の確認</summary>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <param name="mutants">source の編集で表せる変異</param>
    /// <param name="emitDirectory">受け入れた変異の assembly を書く directory。書かせなければ不在</param>
    /// <param name="probed">検査器が変異一件を調べ終えるたびに呼ぶ通知先</param>
    /// <param name="timeout">検査器の応答一つを待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>mutants と同じ順の、拒否、受け入れ、確定できない理由のいずれか</returns>
    internal Task<IReadOnlyList<CompilerBranch>> ProbeAsync(
        string binlogPath, CscInvocation sut, IReadOnlyList<Mutant> mutants, string? emitDirectory, Action probed, TimeSpan timeout, CancellationToken cancellation) =>
        builds.ProbeAsync(binlogPath, sut, mutants, emitDirectory, probed, timeout, cancellation);

    /// <summary>対象の csc の後に obj の assembly を書き換え得る task の表示</summary>
    /// <param name="binlogPath">対象を compile した build の binlog</param>
    /// <param name="sut">対象の csc の呼出し</param>
    /// <returns>書き換え得る task の表示か、写すだけと確かめられれば不在</returns>
    internal string? AssemblyRewrite(string binlogPath, CscInvocation sut) => builds.AssemblyRewrite(binlogPath, sut);

    /// <summary>compile の検査器が拒否を確定した変異の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="rejected">検査器の拒否</param>
    /// <returns>書き出した file の path</returns>
    internal string WriteProbe(string outputDirectory, Mutant mutant, CompilerBranch.Rejected rejected) =>
        reports.WriteProbe(outputDirectory, mutant, rejected.Detail);

    /// <summary>配備済みのテスト出力の対象 assembly を差し替えて判定した変異の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="assembly">検査器が書いた変異の assembly</param>
    /// <param name="run">差し替えたテスト出力での全テストの実行</param>
    /// <param name="verdict">判定</param>
    /// <returns>書き出した file の path</returns>
    internal string WriteSwap(string outputDirectory, Mutant mutant, CompiledAssembly assembly, NativeTestRun run, ReferenceVerdict verdict) =>
        reports.WriteSwap(outputDirectory, mutant, assembly, run, verdict);
}
