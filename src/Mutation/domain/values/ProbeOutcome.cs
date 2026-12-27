using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>compiler の検査器が、元の build の csc と同じ Roslyn と引数で変異一件の編集を調べた結果</summary>
[Closed]
public abstract record ProbeOutcome
{
    /// <summary>列挙した派生以外の結果を塞ぐ基底の構築</summary>
    private ProbeOutcome() { }

    /// <summary>対象か、テストの実行に届く利用側の csc が編集を拒む</summary>
    /// <param name="Detail">拒否した error の行</param>
    public sealed record Rejected(string Detail) : ProbeOutcome;

    /// <summary>編集を受け入れたが、変異で変わる assembly の全てを書いてはいない。通常の SDK の build で確かめる</summary>
    /// <param name="Incomplete">変わる assembly の全ては書けなかった理由</param>
    public sealed record Accepted(string Incomplete) : ProbeOutcome;

    /// <summary>csc が編集を受け入れ、変異で変わる全ての assembly を元の build の csc と同じ設定で書いた</summary>
    /// <param name="Outputs">変わる assembly。先頭が対象で、残りは参照用の形の変化で作り直した利用側</param>
    public sealed record Emitted(IReadOnlyList<CompiledAssembly> Outputs) : ProbeOutcome;

    /// <summary>受け入れるか拒むかを決められない。通常の SDK の build で確かめる</summary>
    /// <param name="Reason">決められない理由</param>
    public sealed record Unavailable(string Reason) : ProbeOutcome;
}

/// <summary>編集を受け入れた compilation から、元の build の csc と同じ設定で書いた assembly 一つ</summary>
/// <param name="Assembly">書いた assembly の絶対 path</param>
/// <param name="Symbols">書いた assembly の pdb の絶対 path。元の build が pdb を別の file に書かなければ不在</param>
/// <param name="Deployed">配備済みのテスト出力のうち、元の build のこの assembly と同じ内容の file の絶対 path。配備していなければ空</param>
public sealed record CompiledAssembly(
    string Assembly,
    string? Symbols,
    IReadOnlyList<string> Deployed
);

/// <summary>compiler の検査器にかける build と、その build が対象とテストを compile した記録</summary>
/// <param name="BinlogPath">対象を compile した build の binlog</param>
/// <param name="Sut">対象の csc の呼出し</param>
/// <param name="TestProject">テスト project の絶対 path</param>
/// <param name="TestAssembly">配備済みのテスト assembly の絶対 path</param>
public sealed record ProbeSubject(
    string BinlogPath,
    CscInvocation Sut,
    string TestProject,
    string TestAssembly
);
