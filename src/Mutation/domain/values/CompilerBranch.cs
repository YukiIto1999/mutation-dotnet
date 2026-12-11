using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>元の build が対象の compile に使った csc を、編集した文書だけが異なる同じ引数で新しい process として起動した結果</summary>
[Closed]
public abstract record CompilerBranch
{
    /// <summary>列挙した派生以外の結果を塞ぐ基底の構築</summary>
    private CompilerBranch()
    {
    }

    /// <summary>csc が編集を拒否し、全ての error が csc に渡した source の行を指す</summary>
    /// <param name="Detail">拒否した error の行</param>
    public sealed record Rejected(string Detail) : CompilerBranch;

    /// <summary>csc が編集を受け入れた。下流の build とテストは通常の SDK の build で確かめる</summary>
    public sealed record Compiled : CompilerBranch;

    /// <summary>分岐で拒否を確定できない。通常の SDK の build で確かめる</summary>
    /// <param name="Reason">確定できない理由</param>
    public sealed record Unavailable(string Reason) : CompilerBranch;
}
