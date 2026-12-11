using Mutation.Domain;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

/// <summary>元の build の csc と同じ Roslyn を読み込んだ検査器による、編集の compile の失敗の確定</summary>
/// <remarks>
/// 検査器は記録された csc の引数から compilation を組み立て、編集を当てて generator をかけ直し、編集した文書の compiler の診断を返す。
/// 拒否を確定するのは、検査器の compilation で編集前の文書に Error が無く、編集後の文書に抑止器と属性で外せない Error がある場合に限る。
/// 外せない Error は、既定の重大度が Error の診断か、対象の抑止器が外さず、compilation の source の本文に ID が現れない、警告から昇格した Error である。
/// analyzer は走らせないので、analyzer の診断だけで拒否される編集は確定できない
/// </remarks>
internal static class CompilerProbes
{
    /// <summary>CLI の directory から見た検査器の配置 directory の名前。MutationCompilerProbePayload.targets と同じ値</summary>
    internal const string DirectoryName = "compiler";

    /// <summary>検査器の assembly の file 名</summary>
    private const string DllFileName = "Mutation.CompilerProbe.dll";

    /// <summary>この CLI に同梱した検査器の assembly の絶対 path</summary>
    internal static string Assembly => Path.Combine(AppContext.BaseDirectory, DirectoryName, DllFileName);

    /// <summary>検査器の応答からの判定</summary>
    /// <param name="document">編集した文書の絶対 path</param>
    /// <param name="suppressible">対象の抑止器が外し得る診断の ID</param>
    /// <param name="response">編集を調べた応答</param>
    /// <returns>拒否か、確定できない理由</returns>
    internal static CompilerBranch Judge(string document, IReadOnlySet<string> suppressible, ProbeResponse response)
    {
        if (response.Failure is { } failure)
        {
            return new CompilerBranch.Unavailable($"compiler の検査器: {failure}");
        }

        if (response.Original is [var present, ..])
        {
            return new CompilerBranch.Unavailable($"検査器の compilation が編集前の文書に error を出す: {Describe(document, present)}");
        }

        var mentioned = response.Mentioned ?? [];
        var certain = (response.Edited ?? [])
            .Where(error => error.DefaultError || (!suppressible.Contains(error.Id) && !mentioned.Contains(error.Id, StringComparer.Ordinal)))
            .ToArray();
        return certain.Length == 0
            ? new CompilerBranch.Unavailable("編集後の文書に、抑止器か属性で外せないと言える error が無い")
            : new CompilerBranch.Rejected(string.Join(Environment.NewLine, certain.Take(5).Select(error => Describe(document, error))));
    }

    /// <summary>csc と同じ形の error の行</summary>
    private static string Describe(string document, ProbeDiagnostic error) =>
        $"{document}({error.Line},{error.Column}): error {error.Id}: {error.Message}";
}
