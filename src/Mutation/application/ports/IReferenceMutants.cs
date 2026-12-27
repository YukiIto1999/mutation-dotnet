using Mutation.Domain;

namespace Mutation.Application;

/// <summary>build の compiler 呼出しから、単体の source 編集で実行する候補を列挙する port</summary>
public interface IReferenceMutants
{
    /// <summary>対象の全候補の列挙。schemata が注入しない候補も除かない</summary>
    /// <param name="sut">作業領域で build した対象 project の csc 呼び出し</param>
    /// <param name="documents">変異させてよい文書の絶対 path の集合</param>
    /// <param name="operators">候補を列挙する演算子の名前の列</param>
    /// <returns>文書順と演算子順の候補</returns>
    IReadOnlyList<ReferenceMutant> Enumerate(
        CscInvocation sut,
        IReadOnlySet<string> documents,
        IReadOnlyList<string>? operators = null
    );
}
