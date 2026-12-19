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

    /// <summary>csc が編集を受け入れた</summary>
    /// <param name="Output">同じ compilation から書いた変異の assembly。書かなければ不在で、下流の build は通常の SDK の build で確かめる</param>
    /// <param name="Unemitted">出力を求めたのに書けなかった理由</param>
    public sealed record Compiled(CompiledAssembly? Output = null, string? Unemitted = null) : CompilerBranch;

    /// <summary>分岐で拒否を確定できない。通常の SDK の build で確かめる</summary>
    /// <param name="Reason">確定できない理由</param>
    public sealed record Unavailable(string Reason) : CompilerBranch;
}

/// <summary>編集を受け入れた compilation から、元の build の csc と同じ設定で書いた変異の assembly</summary>
/// <param name="Assembly">変異の assembly の絶対 path</param>
/// <param name="Symbols">変異の assembly の pdb の絶対 path。元の build が pdb を別の file に書かなければ不在</param>
/// <param name="ReferenceUnchanged">参照 assembly が元と byte 単位で同じか。同じなら、対象を参照する project の build の出力は変わらない</param>
public sealed record CompiledAssembly(string Assembly, string? Symbols, bool ReferenceUnchanged);
