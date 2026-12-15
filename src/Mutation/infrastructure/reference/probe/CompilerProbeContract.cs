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
public sealed record ProbeRequest(string? Directory, IReadOnlyList<string>? Arguments, ProbeEdit? Edit);

/// <summary>compilation の source の一つの文書への一か所の編集</summary>
/// <param name="Document">文書の絶対 path</param>
/// <param name="DocumentSha256">編集を作った文書の byte 列の SHA-256 の 16 進小文字</param>
/// <param name="Start">置き換えの開始位置。BOM を除いて復号した文書の UTF-16 位置</param>
/// <param name="Length">置き換える長さ。UTF-16 の単位</param>
/// <param name="Text">挿入する text</param>
public sealed record ProbeEdit(string Document, string DocumentSha256, int Start, int Length, string Text);

/// <summary>compiler が文書に出した error 一件</summary>
/// <param name="Id">診断の ID</param>
/// <param name="Line">1 始まりの行</param>
/// <param name="Column">1 始まりの桁</param>
/// <param name="Message">不変 culture の本文</param>
/// <param name="DefaultError">既定の重大度が Error か。偽なら警告から昇格した Error</param>
public sealed record ProbeDiagnostic(string Id, int Line, int Column, string Message, bool DefaultError);

/// <summary>検査器の応答一件</summary>
/// <param name="Failure">要求に答えられなかった理由。答えられれば不在</param>
/// <param name="Compiler">読み込んだ compiler の版。開く要求の応答だけが持つ</param>
/// <param name="Suppressible">対象の抑止器が外し得る診断の ID。開く要求の応答だけが持つ</param>
/// <param name="Original">編集前の文書の、抑止されない Error</param>
/// <param name="Edited">編集後の文書の、抑止されない Error</param>
/// <param name="Mentioned">編集後の Error の ID のうち、compilation の source の本文に現れるもの。属性による抑止の対象になり得る</param>
public sealed record ProbeResponse(
    string? Failure,
    string? Compiler = null,
    IReadOnlyList<string>? Suppressible = null,
    IReadOnlyList<ProbeDiagnostic>? Original = null,
    IReadOnlyList<ProbeDiagnostic>? Edited = null,
    IReadOnlyList<string>? Mentioned = null
);
