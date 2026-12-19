using System.Text.Json;

namespace Mutation.Protocol;

/// <summary>CLI と compiler の検査器の間で、一行に一つずつ送る JSON の書式</summary>
/// <remarks>
/// 検査器は記録された csc と同じ directory の Roslyn を読み込んだ別の process で、最初の要求で compilation を開き、以後の要求で編集を一件ずつ調べる。
/// この file は検査器の project にも compile され、BCL だけを使う
/// </remarks>
public static class CompilerProbeContract
{
    /// <summary>要求と応答の JSON の書式</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
}

/// <summary>検査器への要求一件。開く要求は作業 directory と引数を、調べる要求は編集を持つ</summary>
/// <param name="Directory">csc を起動した作業 directory</param>
/// <param name="Arguments">記録された csc の引数</param>
/// <param name="Edit">一か所の編集</param>
/// <param name="Emit">編集を受け入れたときに、変異の assembly と参照 assembly を書く directory。書かせなければ不在</param>
public sealed record ProbeRequest(string? Directory, IReadOnlyList<string>? Arguments, ProbeEdit? Edit, string? Emit = null);

/// <summary>compilation の source の一つの文書への一か所の編集</summary>
/// <param name="Document">文書の絶対 path</param>
/// <param name="DocumentSha256">編集を作った文書の byte 列の SHA-256 の 16 進小文字</param>
/// <param name="Start">置き換えの開始位置。BOM を除いて復号した文書の UTF-16 位置</param>
/// <param name="Length">置き換える長さ。UTF-16 の単位</param>
/// <param name="Text">挿入する text</param>
public sealed record ProbeEdit(string Document, string DocumentSha256, int Start, int Length, string Text);

/// <summary>csc が報告する、抑止されない error 一件。compiler と analyzer の両方の診断を含む</summary>
/// <param name="Id">診断の ID</param>
/// <param name="Document">文書の絶対 path。位置の無い診断では不在</param>
/// <param name="Line">1 始まりの行。位置の無い診断では 0</param>
/// <param name="Column">1 始まりの桁。位置の無い診断では 0</param>
/// <param name="Message">不変 culture の本文</param>
public sealed record ProbeDiagnostic(string Id, string? Document, int Line, int Column, string Message);

/// <summary>編集を受け入れた compilation から書いた出力</summary>
/// <param name="Assembly">変異の assembly の絶対 path</param>
/// <param name="Symbols">変異の assembly の pdb の絶対 path。元の build が pdb を別の file に書かなければ不在</param>
/// <param name="ReferenceUnchanged">参照 assembly が元の compilation のものと byte 単位で同じか。同じなら、対象を参照する project の build は変わらない</param>
public sealed record ProbeEmission(string Assembly, string? Symbols, bool ReferenceUnchanged);

/// <summary>検査器の応答一件</summary>
/// <param name="Failure">要求に答えられなかった理由。答えられれば不在</param>
/// <param name="Compiler">読み込んだ compiler の版。開く要求の応答だけが持つ</param>
/// <param name="Analyzers">読み込んだ analyzer と抑止器の数。開く要求の応答だけが持つ</param>
/// <param name="Fidelity">元の compilation の出力が、記録された出力の file と byte 単位で一致しない理由。一致すれば不在。開く要求の応答だけが持つ</param>
/// <param name="Errors">編集を当てた compilation で csc が build を失敗させる診断のうち、最初に見つけた一件。無ければ空。調べる要求の応答だけが持つ</param>
/// <param name="Scope">診断を探した範囲。generator の出力が変わらず、編集の及ぶ範囲だけなら `edit`、compilation 全体なら `compilation`。調べる要求の応答だけが持つ</param>
/// <param name="Emission">編集を受け入れ、出力を求められたときに書いた出力。書けなければ不在</param>
/// <param name="EmitFailure">出力を求められたのに書けなかった理由</param>
public sealed record ProbeResponse(
    string? Failure,
    string? Compiler = null,
    int Analyzers = 0,
    string? Fidelity = null,
    IReadOnlyList<ProbeDiagnostic>? Errors = null,
    string? Scope = null,
    ProbeEmission? Emission = null,
    string? EmitFailure = null
);
