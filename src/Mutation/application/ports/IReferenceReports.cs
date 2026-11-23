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
    /// <param name="result">判定と、その根拠の観測</param>
    /// <returns>書き出した file の path</returns>
    string WriteResult(string outputDirectory, ReferenceResult result);
}
