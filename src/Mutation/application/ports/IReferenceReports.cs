namespace Mutation.Application;

/// <summary>基準経路の候補の一覧と判定の記録を書き出す port</summary>
public interface IReferenceReports
{
    /// <summary>候補の一覧の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="catalog">候補の一覧</param>
    /// <returns>書き出した file の path</returns>
    string WriteCandidates(string outputDirectory, ReferenceCatalog catalog);

    /// <summary>単体変異一件の判定の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="result">判定とその根拠となる観測</param>
    /// <returns>書き出した file の path</returns>
    string WriteResult(string outputDirectory, ReferenceResult result);

    /// <summary>compile の検査器が拒否を確定した変異一件の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="detail">拒否した error の行</param>
    /// <returns>書き出した file の path</returns>
    string WriteProbe(string outputDirectory, Domain.Mutant mutant, string detail);

    /// <summary>変異 assembly の差し替えで判定した変異一件の記録の書き出し</summary>
    /// <param name="outputDirectory">出力 directory</param>
    /// <param name="mutant">変異</param>
    /// <param name="assemblies">検査器が書きテスト出力で差し替えた全ての assembly(先頭が対象)</param>
    /// <param name="run">差し替えたテスト出力での全名簿の実行(最後に採った実行)</param>
    /// <param name="verdict">判定</param>
    /// <returns>書き出した file の path</returns>
    string WriteSwap(
        string outputDirectory,
        Domain.Mutant mutant,
        IReadOnlyList<Domain.CompiledAssembly> assemblies,
        Domain.NativeTestRun run,
        Domain.ReferenceVerdict verdict
    );
}
