using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された build の全ての csc のうち、編集で出力が変わり得るもの</summary>
/// <remarks>
/// 編集で入力が変わる compilation を、csc を起動した順に作り直す。入力が変わるのは、編集した文書を source に持つか、変わった出力を参照する compilation である。
/// 対象の判定は対象の入力が出揃ってから行うので、対象が参照する csc も同じ文書を source に持てば、それを先に作り直す。
/// ほかに作り直すのは、テストの実行に届く csc と、テストの project が ProjectReference で届くのに出力を一つも配備しない project の csc である。
/// 後者の拒否はテストの build を失敗させるかも知れないが、同じ project のどの compile が要るかは分からないので、通常の build に確かめさせる。
/// 変わる assembly を一つでも作れなければ、出力の組を返さずに理由を返す
/// </remarks>
internal sealed class ProbeBuild
{
    /// <summary>記録された全ての csc。起動の順</summary>
    private readonly ProbeCompile[] compiles;

    /// <summary>対象の csc</summary>
    private readonly ProbeCompile target;

    /// <summary>csc の出力の索引</summary>
    private readonly ProbeOutputs outputs;

    /// <summary>テスト出力の file と csc の出力との対応</summary>
    private readonly ProbeDeployment deployment;

    /// <summary>対象の後に、入力が変われば作り直す csc。起動の順</summary>
    private readonly ProbeCompile[] followed;

    /// <summary>対象の入力を直接か間接に書いた csc。起動の順</summary>
    private readonly Lazy<ProbeCompile[]> upstream;

    /// <summary>project から、それを参照するのに csc の記録が無い project への対応</summary>
    private readonly ILookup<string, string> unrecorded;

    /// <summary>build の記録からの構築</summary>
    private ProbeBuild(ProbeCompile[] compiles, ProbeCompile target, ProbeSetup setup)
    {
        this.compiles = compiles;
        this.target = target;
        outputs = new ProbeOutputs(compiles);
        deployment = new ProbeDeployment(setup.TestOutput, outputs);
        var delivering = compiles
            .Where(deployment.Reaches)
            .Select(compile => compile.Project)
            .ToHashSet(StringComparer.Ordinal);
        followed =
        [
            .. compiles.Where(compile =>
                compile != target
                && (
                    deployment.Reaches(compile)
                    || (compile.Required && !delivering.Contains(compile.Project))
                )
            ),
        ];
        upstream = new Lazy<ProbeCompile[]>(() =>
        {
            var closure = outputs.Closure([target]);
            return [.. compiles.Where(compile => compile != target && closure.Contains(compile))];
        });
        unrecorded = setup
            .Unrecorded.SelectMany(project =>
                project.References.Select(reference => (reference, project.Project))
            )
            .ToLookup(
                pair => pair.reference,
                pair => Path.GetFileName(pair.Project),
                StringComparer.Ordinal
            );
    }

    /// <summary>対象の compilation の組み立てと、元の build の再現の確認。ほかの csc は要るまで開かない</summary>
    /// <param name="setup">開く build の記録</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>開いた build と応答。開けなければ応答が理由を持つ</returns>
    internal static async Task<(ProbeBuild? Build, ProbeResponse Response)> OpenAsync(
        ProbeSetup setup,
        CancellationToken cancellation
    )
    {
        ProbeCompile[] compiles =
        [
            .. setup.Compilations.Select(recorded => new ProbeCompile(recorded)),
        ];
        var target = compiles[setup.Target];
        var (session, response) = await target.SessionAsync(cancellation).ConfigureAwait(false);
        return (session is null ? null : new ProbeBuild(compiles, target, setup), response);
    }

    /// <summary>一か所の編集を当てた build の error と、受け入れたときに変わる全ての assembly</summary>
    /// <param name="check">編集と、出力を書く directory</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>抑止されない error と調べた範囲と出力。調べられなければ理由</returns>
    internal async Task<ProbeResponse> CheckAsync(ProbeCheck check, CancellationToken cancellation)
    {
        var document = Path.GetFullPath(check.Edit.Document);
        var changed = new Dictionary<ProbeCompile, ProbeEmission>();

        // 対象の入力が変わるのは、対象のほかの csc も文書を読むときだけである
        var shared = Array.Exists(
            compiles,
            compile =>
                compile != target
                && (compile.Sources.Contains(document) || compile.ReadsAside(document))
        );
        foreach (var compile in shared ? upstream.Value : [])
        {
            var before = await RebuildAsync(compile, check.Edit, document, changed, cancellation)
                .ConfigureAwait(false);
            if (before.Rejection is { } broken)
            {
                return new ProbeResponse(null, Errors: [broken], Scope: "dependent");
            }

            if (before.Failure is { } unknown)
            {
                return new ProbeResponse(unknown);
            }
        }

        var subject = await RebuildAsync(target, check.Edit, document, changed, cancellation)
            .ConfigureAwait(false);
        var scope = subject.Scoped ? "edit" : "compilation";
        if (subject.Rejection is { } rejection)
        {
            return new ProbeResponse(null, Errors: [rejection], Scope: scope);
        }

        if (!subject.Accepted)
        {
            return new ProbeResponse(subject.Failure);
        }

        var accepted = new ProbeResponse(null, Errors: [], Scope: scope);
        return subject.Failure is { } incomplete
            ? accepted with
            {
                EmitFailure = incomplete,
            }
            : await FollowAsync(check, document, accepted, changed, cancellation)
                .ConfigureAwait(false);
    }

    /// <summary>対象の出力に続く、ほかの compilation の作り直し</summary>
    private async Task<ProbeResponse> FollowAsync(
        ProbeCheck check,
        string document,
        ProbeResponse accepted,
        Dictionary<ProbeCompile, ProbeEmission> changed,
        CancellationToken cancellation
    )
    {
        foreach (var compile in followed.Where(compile => !changed.ContainsKey(compile)))
        {
            var step = await RebuildAsync(compile, check.Edit, document, changed, cancellation)
                .ConfigureAwait(false);
            if (step.Rejection is { } rejection)
            {
                return deployment.Reaches(compile)
                    ? new ProbeResponse(null, Errors: [rejection], Scope: "dependent")
                    : accepted with
                    {
                        EmitFailure =
                            $"{compile.Name}: 出力を配備しない project の csc が編集を拒む: {rejection.Id}: {rejection.Message}",
                    };
            }

            if (step.Failure is { } unknown)
            {
                return accepted with { EmitFailure = unknown };
            }
        }

        return Placed(check.Emit, accepted, changed);
    }

    /// <summary>入力が変わった csc 一つの作り直し</summary>
    /// <param name="compile">作り直す csc</param>
    /// <param name="edit">編集</param>
    /// <param name="document">編集した文書の絶対 path</param>
    /// <param name="changed">ここまでに作り直して、元と変わった出力。変わった出力を足す</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>入力が変わらないか作り直せれば、理由も診断も無い結果</returns>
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

    /// <summary>受け入れた compilation の出力か、build と同じには作れないか、続く compilation を作り直せない理由</summary>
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
    /// <returns>参照の path から差し替える内容への対応。差し替えても作り直せない入力があれば理由</returns>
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

    /// <summary>変わった assembly の書き出しと、配備先を添えた応答</summary>
    private ProbeResponse Placed(
        string directory,
        ProbeResponse accepted,
        Dictionary<ProbeCompile, ProbeEmission> changed
    )
    {
        var placed = new List<(
            ProbeCompile Compile,
            ProbeEmission Emission,
            IReadOnlyList<string> Paths
        )>(changed.Count);
        foreach (
            var (compile, emission) in changed
                .Where(pair => deployment.Reaches(pair.Key))
                .OrderBy(pair => pair.Key != target)
        )
        {
            var (paths, failure) = deployment.Of(compile, emission.ReferenceChanged);
            if (failure is not null)
            {
                return accepted with { EmitFailure = failure };
            }

            placed.Add((compile, emission, paths));
        }

        if (placed is not [var (first, _, deployed), ..] || first != target || deployed.Count == 0)
        {
            return accepted with { EmitFailure = "対象の assembly がテスト出力に無い" };
        }

        // file 名は target framework の違う compilation で重なるので、書く directory を分ける
        return accepted with
        {
            Outputs =
            [
                .. placed.Select(
                    (output, index) =>
                    {
                        var (assembly, symbols) = output.Emission.Save(
                            output.Compile,
                            Path.Combine(directory, index.ToString(CultureInfo.InvariantCulture))
                        );
                        return new ProbeOutput(assembly, symbols, output.Paths);
                    }
                ),
            ],
        };
    }

    /// <summary>csc 一つを作り直した結果</summary>
    /// <param name="Accepted">csc が編集後の入力を受け入れるか。入力が変わらないときも真</param>
    /// <param name="Failure">受け入れるかを決められないか、受け入れた出力を build と同じには作れない理由</param>
    /// <param name="Rejection">build を失敗させる診断</param>
    /// <param name="Scoped">編集の及ぶ範囲だけを調べたか</param>
    private readonly record struct ProbeRebuild(
        bool Accepted,
        string? Failure = null,
        ProbeDiagnostic? Rejection = null,
        bool Scoped = false
    );
}
