using System.Collections.Immutable;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

internal sealed partial class ProbeBuild
{
    /// <summary>入力が変わった csc 一つの作り直し</summary>
    /// <param name="compile">作り直す csc</param>
    /// <param name="edit">編集</param>
    /// <param name="document">編集した文書の絶対 path</param>
    /// <param name="changed">
    /// ここまでに作り直して元と変わった出力
    /// 変わった出力の追加先
    /// </param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>入力が変わらないか作り直せれば理由も診断も無い結果</returns>
    private async Task<ProbeRebuild> RebuildAsync(
        ProbeCompile compile,
        ProbeEdit edit,
        string document,
        Dictionary<ProbeCompile, ProbeEmission> changed,
        CancellationToken cancellation
    )
    {
        if (compile.ReadsAside(document))
        {
            return Unknown("編集した文書を source でない入力としても読む");
        }

        var (references, unlinked) = Link(compile, changed);
        if (unlinked is not null)
        {
            return Unknown(unlinked);
        }

        var edited = compile.Sources.Contains(document);
        if (references.Count == 0 && !edited)
        {
            return new ProbeRebuild(Accepted: true);
        }

        var (session, response) = await compile.SessionAsync(cancellation).ConfigureAwait(false);
        if (session is null)
        {
            return Unknown(response.Failure!);
        }

        var revision = await session
            .ReviseAsync(edited ? edit : null, references, cancellation)
            .ConfigureAwait(false);
        if (revision.Compilation is not { } compilation)
        {
            return revision.Rejection is { } rejection
                ? new ProbeRebuild(Accepted: false, Rejection: rejection, Scoped: revision.Scoped)
                : Unknown(revision.Failure!);
        }

        var (emission, failure) = Emitted(compile, session, compilation, cancellation);
        if (emission is not null && (emission.AssemblyChanged || compile == target))
        {
            changed.Add(compile, emission);
        }

        return new ProbeRebuild(
            Accepted: true,
            Failure: failure is null ? null : Attributed(failure),
            Scoped: revision.Scoped
        );

        ProbeRebuild Unknown(string reason) => new(Accepted: false, Failure: Attributed(reason));

        string Attributed(string reason) =>
            compile == target ? reason : $"{compile.Name}: {reason}";
    }

    /// <summary>受け入れた compilation の出力か build と同じには作れない理由か続く compilation を作り直せない理由</summary>
    private (ProbeEmission? Emission, string? Failure) Emitted(
        ProbeCompile compile,
        ProbeSession session,
        CSharpCompilation compilation,
        CancellationToken cancellation
    )
    {
        var (emission, failure) = compile.Emit(session, compilation, cancellation);
        var form = compile.Reference is null ? OutputForm.Assembly : OutputForm.Reference;
        return
            emission is not null
            && unrecorded[compile.Project].FirstOrDefault() is { } reader
            && emission.Reaches(form)
            ? (null, $"{reader} が変わる出力を参照するが、csc の記録が無い")
            : (emission, failure);
    }

    /// <summary>変わった出力を指す入力の特定</summary>
    /// <param name="consumer">入力を調べる csc</param>
    /// <param name="changed">変わった出力</param>
    /// <returns>
    /// 参照の path から差し替える内容への対応
    /// 差し替えても作り直せない入力があれば理由
    /// </returns>
    private (Dictionary<string, ImmutableArray<byte>> References, string? Failure) Link(
        ProbeCompile consumer,
        Dictionary<ProbeCompile, ProbeEmission> changed
    )
    {
        var replaced = new Dictionary<string, ImmutableArray<byte>>(StringComparer.Ordinal);
        foreach (var (input, producer, form) in changed.Count == 0 ? [] : outputs.Links(consumer))
        {
            if (
                !changed.TryGetValue(producer, out var emission)
                || !(input.IsReference ? emission.Reaches(form) : emission.AssemblyChanged)
            )
            {
                continue;
            }

            if (!input.IsReference)
            {
                return (
                    replaced,
                    $"変わる assembly '{Path.GetFileName(producer.Output)}' を、参照でない入力 '{input.Path}' として読む"
                );
            }

            if (form == OutputForm.Unknown)
            {
                return (replaced, $"参照 '{input.Path}' が、記録された csc の出力と一致しない");
            }

            replaced[input.Path] = emission.Image(form);
        }

        return (replaced, null);
    }

    /// <summary>csc 一つを作り直した結果</summary>
    /// <param name="Accepted">csc が編集後の入力を受け入れるかを示す値(入力が変わらないときも真)</param>
    /// <param name="Failure">受け入れるかを決められない理由か受け入れた出力を build と同じには作れない理由</param>
    /// <param name="Rejection">build を失敗させる診断</param>
    /// <param name="Scoped">編集の及ぶ範囲だけを調べたか</param>
    private readonly record struct ProbeRebuild(
        bool Accepted,
        string? Failure = null,
        ProbeDiagnostic? Rejection = null,
        bool Scoped = false
    );
}
