using Mutation.Domain;

namespace Mutation.Application;

public sealed partial class ReplayReference
{
    /// <summary>対象を compile した build の csc と同じ compiler の検査器での、変異の編集の compile の失敗の確認と、受け入れた変異の assembly の書き出し</summary>
    /// <param name="subject">対象を compile した build と配備済みのテスト</param>
    /// <param name="mutants">source の編集で表せる変異</param>
    /// <param name="emitDirectory">受け入れた変異で変わる assembly を書く directory</param>
    /// <param name="probed">検査器が変異一件を調べ終えるたびに、その変異と結果を渡す通知先</param>
    /// <param name="timeout">検査器の応答一つを待つ上限</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>mutants と同じ順の結果</returns>
    internal Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
        ProbeSubject subject,
        IReadOnlyList<Mutant> mutants,
        string emitDirectory,
        Action<Mutant, ProbeOutcome> probed,
        TimeSpan timeout,
        CancellationToken cancellation
    ) => builds.ProbeAsync(subject, mutants, emitDirectory, probed, timeout, cancellation);

    /// <summary>compile の検査器が拒否を確定した変異の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="rejected">検査器の拒否</param>
    /// <returns>書き出した file の path</returns>
    internal string WriteProbe(
        string outputDirectory,
        Mutant mutant,
        ProbeOutcome.Rejected rejected
    ) => reports.WriteProbe(outputDirectory, mutant, rejected.Detail);

    /// <summary>配備済みのテスト出力の assembly を差し替えて判定した変異の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="assemblies">検査器が書いた、変異で変わる全ての assembly</param>
    /// <param name="run">差し替えたテスト出力での全テストの実行</param>
    /// <param name="verdict">判定</param>
    /// <returns>書き出した file の path</returns>
    internal string WriteSwap(
        string outputDirectory,
        Mutant mutant,
        IReadOnlyList<CompiledAssembly> assemblies,
        NativeTestRun run,
        ReferenceVerdict verdict
    ) => reports.WriteSwap(outputDirectory, mutant, assemblies, run, verdict);
}
