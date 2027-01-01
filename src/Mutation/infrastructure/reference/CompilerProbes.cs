using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

/// <summary>元の build の csc と同じ Roslyn と analyzer を読み込んだ検査器による編集の compile の判定</summary>
/// <remarks>
/// 検査器は記録された csc の引数から compilation を組み立てて編集を当てた上で generator をかけ直す仕組み
/// 検査器が csc と同じ analyzer と抑止器と診断の設定で返すのは抑止されない error
/// 開くときに確かめてあるのは元の compilation に error が無いこと
/// 通常の build も error があれば拒否(無ければ受け入れ)
/// 対象の出力の変化で作り直すほかの csc の error もここでいう error の一部
/// </remarks>
internal static class CompilerProbes
{
    /// <summary>
    /// CLI の directory から見た検査器の配置 directory の名前
    /// MutationCompilerProbePayload.targets と同じ値
    /// </summary>
    internal const string DirectoryName = "compiler";

    /// <summary>検査器の assembly の file 名</summary>
    private const string DllFileName = "Mutation.CompilerProbe.dll";

    /// <summary>この CLI に同梱した検査器の assembly の絶対 path</summary>
    internal static string Assembly =>
        Path.Combine(AppContext.BaseDirectory, DirectoryName, DllFileName);

    /// <summary>検査器の応答からの判定</summary>
    /// <param name="response">編集を調べた応答</param>
    /// <returns>拒否・受け入れ・確定できない理由のいずれか</returns>
    internal static ProbeOutcome Judge(ProbeResponse response)
    {
        if (response.Failure is { } failure)
        {
            return new ProbeOutcome.Unavailable($"compiler の検査器: {failure}");
        }

        if (response.Errors is [_, ..] errors)
        {
            return new ProbeOutcome.Rejected(
                string.Join(Environment.NewLine, errors.Take(5).Select(Describe))
            );
        }

        return response.Outputs is { } outputs
            ? new ProbeOutcome.Emitted([
                .. outputs.Select(output => new CompiledAssembly(
                    output.Assembly,
                    output.Symbols,
                    output.Deployed
                )),
            ])
            : new ProbeOutcome.Accepted(
                response.EmitFailure ?? "検査器が変異の assembly を書いていない"
            );
    }

    /// <summary>csc と同じ形の error の行</summary>
    private static string Describe(ProbeDiagnostic error) =>
        error.Document is { } document
            ? $"{document}({error.Line},{error.Column}): error {error.Id}: {error.Message}"
            : $"CSC : error {error.Id}: {error.Message}";
}
