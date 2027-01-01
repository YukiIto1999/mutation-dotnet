using System.Globalization;
using Mutation.Protocol;

namespace Mutation.CompilerProbe;

/// <summary>記録された build の全ての csc のうち編集で出力が変わり得るもの</summary>
/// <remarks>
/// 編集で入力が変わる compilation を csc を起動した順に作り直す処理
/// 入力が変わるのは編集した文書を source に持つか変わった出力を参照する compilation
/// 対象の判定は対象の入力が出揃ってから行うので対象が参照する csc も同じ文書を source に持つときはそちらを先に作り直す手順
/// ほかに作り直すのはテストの実行に届く csc とテストの project が ProjectReference で届くのに出力を一つも配備しない project の csc
/// 後者の拒否はテストの build を失敗させるかも知れないが同じ project のどの compile が要るかは分からないので通常の build に確かめさせる手順
/// 変わる assembly を一つでも作れなければ返すのは出力の組ではなく理由
/// </remarks>
internal sealed partial class ProbeBuild
{
    /// <summary>記録された全ての csc(起動の順)</summary>
    private readonly ProbeCompile[] compiles;

    /// <summary>対象の csc</summary>
    private readonly ProbeCompile target;

    /// <summary>csc の出力の索引</summary>
    private readonly ProbeOutputs outputs;

    /// <summary>テスト出力の file と csc の出力との対応</summary>
    private readonly ProbeDeployment deployment;

    /// <summary>入力が変われば対象の後に作り直す csc(起動の順)</summary>
    private readonly ProbeCompile[] followed;

    /// <summary>対象の入力を直接か間接に書いた csc(起動の順)</summary>
    private readonly Lazy<ProbeCompile[]> upstream;

    /// <summary>project からその参照元でありながら csc の記録が無い project への対応</summary>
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

    /// <summary>
    /// 対象の compilation の組み立てと元の build の再現の確認
    /// ほかの csc は要るまで開かない方式
    /// </summary>
    /// <param name="setup">開く build の記録</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>開いた build と応答(開けなければ理由を持つ応答)</returns>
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

    /// <summary>
    /// 一か所の編集を当てた build の error
    /// 受け入れたときに変わる全ての assembly
    /// </summary>
    /// <param name="check">
    /// 編集
    /// 出力を書く directory
    /// </param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>抑止されない error と調べた範囲と出力(調べられなければ理由)</returns>
    internal async Task<ProbeResponse> CheckAsync(ProbeCheck check, CancellationToken cancellation)
    {
        var document = Path.GetFullPath(check.Edit.Document);
        var changed = new Dictionary<ProbeCompile, ProbeEmission>();

        // 対象の入力が変わるのは対象のほかの csc も文書を読むときだけ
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

    /// <summary>対象の出力に続いて行うほかの compilation の作り直し</summary>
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

    /// <summary>
    /// 変わった assembly の書き出し
    /// 配備先を添えた応答
    /// </summary>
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

        // file 名は target framework の違う compilation で重なるので書く directory を分ける処理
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
}
