using System.Text.Json;

namespace Mutation.Protocol;

/// <summary>CLI と compiler の検査器の間で一行に一つずつ送る JSON の書式</summary>
/// <remarks>
/// 検査器は記録された csc と同じ directory の Roslyn を読み込んだ別の process で動作
/// 最初の要求で compilation を開き以後の要求で編集を一件ずつ調査
/// この file は検査器の project にも compile され使用するのは BCL だけ
/// </remarks>
public static class CompilerProbeContract
{
    /// <summary>要求と応答の JSON の書式</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// 検査器への要求一件
/// 最初の要求が持つのは開く build で以後の要求が持つのは調べる編集
/// </summary>
/// <param name="Open">開く build の記録</param>
/// <param name="Check">調べる編集</param>
public sealed record ProbeRequest(ProbeSetup? Open = null, ProbeCheck? Check = null);

/// <summary>一回の build の記録とその build が配備したテスト出力</summary>
/// <param name="Compilations">
/// 全ての csc の記録
/// csc を起動した順なので参照する側は後
/// </param>
/// <param name="Target"><paramref name="Compilations"/> の中で対象の csc が占める位置</param>
/// <param name="TestOutput">配備済みのテスト出力の directory</param>
/// <param name="Unrecorded">テストの project から ProjectReference で届くのに csc の記録が無い project</param>
public sealed record ProbeSetup(
    IReadOnlyList<ProbeCompilation> Compilations,
    int Target,
    string TestOutput,
    IReadOnlyList<ProbeUnrecorded> Unrecorded
);

/// <summary>csc の記録一件</summary>
/// <param name="Project">
/// project の絶対 path
/// csc の作業 directory はその directory
/// </param>
/// <param name="Arguments">記録された csc の引数</param>
/// <param name="Obstacle">この compile の出力を検査器で作り直せない理由(作り直せれば不在)</param>
/// <param name="Required">
/// テストの project から ProjectReference で届く project かどうかを示す値
/// 届く場合はその build が失敗するとテストの build も失敗
/// </param>
public sealed record ProbeCompilation(
    string Project,
    IReadOnlyList<string> Arguments,
    string? Obstacle,
    bool Required
);

/// <summary>csc の記録が無い project (F# や VB) 一つ</summary>
/// <param name="Project">project の絶対 path</param>
/// <param name="References">ProjectReference で直接か間接に届く全ての project の絶対 path</param>
public sealed record ProbeUnrecorded(string Project, IReadOnlyList<string> References);

/// <summary>編集一件の検査の要求</summary>
/// <param name="Edit">一か所の編集</param>
/// <param name="Emit">変わる assembly を編集の受け入れ時に書く directory</param>
public sealed record ProbeCheck(ProbeEdit Edit, string Emit);

/// <summary>compilation の source の一つの文書への一か所の編集</summary>
/// <param name="Document">文書の絶対 path</param>
/// <param name="DocumentSha256">編集を作った文書の byte 列の SHA-256 の 16 進小文字</param>
/// <param name="Start">
/// 置き換えの開始位置
/// BOM を除いて復号した文書の UTF-16 位置
/// </param>
/// <param name="Length">置き換える長さ(UTF-16 の単位)</param>
/// <param name="Text">挿入する text</param>
public sealed record ProbeEdit(
    string Document,
    string DocumentSha256,
    int Start,
    int Length,
    string Text
);

/// <summary>
/// csc が報告する抑止されない error 一件
/// 含まれる診断は compiler と analyzer の両方の診断
/// </summary>
/// <param name="Id">診断の ID</param>
/// <param name="Document">文書の絶対 path(位置の無い診断では不在)</param>
/// <param name="Line">1 始まりの行(位置の無い診断では 0)</param>
/// <param name="Column">1 始まりの桁(位置の無い診断では 0)</param>
/// <param name="Message">不変 culture の本文</param>
public sealed record ProbeDiagnostic(
    string Id,
    string? Document,
    int Line,
    int Column,
    string Message
);

/// <summary>編集を受け入れた compilation から書いた assembly 一つ</summary>
/// <param name="Assembly">書いた assembly の絶対 path</param>
/// <param name="Symbols">
/// 書いた assembly の pdb の絶対 path
/// 元の build が pdb を別の file に書かなければ不在
/// </param>
/// <param name="Deployed">テスト出力のうち元の build のこの assembly と同じ内容の file の絶対 path(配備していなければ空)</param>
public sealed record ProbeOutput(string Assembly, string? Symbols, IReadOnlyList<string> Deployed);

/// <summary>検査器の応答一件</summary>
/// <param name="Failure">要求に答えられなかった理由(答えられれば不在)</param>
/// <param name="Compiler">読み込んだ compiler の版(持つのは開く要求の応答だけ)</param>
/// <param name="Analyzers">読み込んだ analyzer と抑止器の数(持つのは開く要求の応答だけ)</param>
/// <param name="Fidelity">
/// 元の compilation の出力が記録された出力の file と byte 単位で一致しない理由(一致すれば不在)
/// この理由を持つのは開く要求の応答だけ
/// </param>
/// <param name="Errors">
/// 編集を当てた compilation で csc が build を失敗させる診断のうち最初に見つけた一件(無ければ空)
/// この診断を持つのは調べる要求の応答だけ
/// </param>
/// <param name="Scope">
/// 診断を探した範囲
/// generator の出力が変わらず編集の及ぶ範囲だけなら `edit`
/// compilation 全体なら `compilation`
/// 対象のほかの compilation で見つけたなら `dependent`
/// 診断を探した範囲を持つのは調べる要求の応答だけ
/// </param>
/// <param name="Outputs">
/// 変わった全ての assembly (編集を受け入れたときに書いたもの)
/// 先頭が対象で残りはほかの csc の出力
/// 全てを書けなければ不在
/// </param>
/// <param name="EmitFailure">編集を受け入れたのに変わる assembly の全ては書けなかった理由</param>
public sealed record ProbeResponse(
    string? Failure,
    string? Compiler = null,
    int Analyzers = 0,
    string? Fidelity = null,
    IReadOnlyList<ProbeDiagnostic>? Errors = null,
    string? Scope = null,
    IReadOnlyList<ProbeOutput>? Outputs = null,
    string? EmitFailure = null
);
