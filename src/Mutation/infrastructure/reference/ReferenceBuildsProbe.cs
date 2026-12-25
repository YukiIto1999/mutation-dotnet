using System.Globalization;
using Mutation.Domain;
using Mutation.Infrastructure.Msbuild;
using Mutation.Protocol;

namespace Mutation.Infrastructure.Reference;

public sealed partial class ReferenceBuilds
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ProbeOutcome>> ProbeAsync(
        ProbeSubject subject,
        IReadOnlyList<Mutant> mutants,
        string emitDirectory,
        Action probed,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var (site, request, rewrite, reason) = Opening(subject);
        if (site is null)
        {
            return Unavailable(mutants, reason);
        }

        if (!File.Exists(CompilerProbes.Assembly))
        {
            return Unavailable(mutants, $"compiler の検査器が配置に無い: {CompilerProbes.Assembly}");
        }

        using var client = CompilerProbeClient.Start(CompilerProbes.Assembly, site.Compiler);
        if (client is null)
        {
            return Unavailable(mutants, "compiler の検査器を起動できない");
        }

        var opened = await client.SendAsync(request!, timeout, cancellation).ConfigureAwait(false);
        if (opened.Failure is { } failure)
        {
            return Unavailable(mutants, $"compiler の検査器: {failure}");
        }

        var results = new ProbeOutcome[mutants.Count];
        for (var i = 0; i < mutants.Count; i++)
        {
            var emit = rewrite is null ? Path.Combine(emitDirectory, mutants[i].Id.Value.ToString(CultureInfo.InvariantCulture)) : null;
            var (edit, unprobeable) = Edit(site, mutants[i]);
            results[i] = edit is null
                ? new ProbeOutcome.Unavailable(unprobeable)
                : CompilerProbes.Judge(await client.SendAsync(new ProbeRequest(null, null, edit, emit), timeout, cancellation).ConfigureAwait(false), rewrite);
            probed();
        }

        return results;
    }

    /// <summary>検査器に build を開かせる要求の組み立て</summary>
    /// <returns>対象の csc の場所と要求と、対象の中間の assembly を書き換えうる task の表示。場所を特定できなければ理由</returns>
    private static (CompilerSite? Site, ProbeRequest? Request, string? Rewrite, string Reason) Opening(ProbeSubject subject)
    {
        if (ReferenceCompilerErrors.Read(subject.BinlogPath) is not { } log)
        {
            return (null, null, null, "元の build の binlog を読めない");
        }

        if (BinlogCompilations.Read(subject.BinlogPath).IsFailed(out var unreadable, out var build))
        {
            return (null, null, null, unreadable.Failure.ToString());
        }

        var (site, reason) = CompilerSites.Locate(log, subject.Sut);
        if (site is null)
        {
            return (null, null, null, reason);
        }

        var rewrites = new AssemblyRewrites(log);
        var (dependents, obstacle) = CompilerDependents.Read(build, site, subject.TestProject, rewrites);
        var request = new ProbeRequest(
            site.Directory, site.Invocation.Arguments, null, TestOutput: Path.GetDirectoryName(subject.TestAssembly), Dependents: dependents, Obstacle: obstacle);
        return (site, request, rewrites.Suspect(site.Invocation), "");
    }

    /// <summary>変異一件の、検査器に調べさせる編集。調べさせられなければ理由</summary>
    private static (ProbeEdit? Edit, string Unprobeable) Edit(CompilerSite site, Mutant mutant)
    {
        if (mutant is not { SourceEdit: { } patch, SourceDocumentSha256: { } sha })
        {
            return (null, "source の編集として表せない");
        }

        var document = Path.GetFullPath(mutant.FilePath);
        return CompilerSites.Unprobeable(site, document) is { } unprobeable
            ? (null, unprobeable)
            : (new ProbeEdit(document, sha, patch.Start, patch.Length, patch.Text), "");
    }

    /// <summary>全ての変異を同じ理由で確定できない結果</summary>
    private static ProbeOutcome[] Unavailable(IReadOnlyList<Mutant> mutants, string reason) =>
        [.. mutants.Select(_ => (ProbeOutcome)new ProbeOutcome.Unavailable(reason))];
}
