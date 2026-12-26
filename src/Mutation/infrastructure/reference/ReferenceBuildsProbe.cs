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
        Action<Mutant, ProbeOutcome> probed,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var (site, setup, reason) = Opening(subject);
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

        var opened = await client.SendAsync(new ProbeRequest(Open: setup), timeout, cancellation).ConfigureAwait(false);
        if (opened.Failure is { } failure)
        {
            return Unavailable(mutants, $"compiler の検査器: {failure}");
        }

        var results = new ProbeOutcome[mutants.Count];
        for (var i = 0; i < mutants.Count; i++)
        {
            var emit = Path.Combine(emitDirectory, mutants[i].Id.Value.ToString(CultureInfo.InvariantCulture));
            var (edit, unprobeable) = Edit(site, mutants[i]);
            results[i] = edit is null
                ? new ProbeOutcome.Unavailable(unprobeable)
                : CompilerProbes.Judge(await client.SendAsync(new ProbeRequest(Check: new ProbeCheck(edit, emit)), timeout, cancellation).ConfigureAwait(false));
            probed(mutants[i], results[i]);
        }

        return results;
    }

    /// <summary>検査器に開かせる build の組み立て</summary>
    /// <returns>対象の csc の場所と開く build。場所を特定できなければ理由</returns>
    private static (CompilerSite? Site, ProbeSetup? Setup, string Reason) Opening(ProbeSubject subject)
    {
        if (ReferenceCompilerErrors.Read(subject.BinlogPath) is not { } log)
        {
            return (null, null, "元の build の binlog を読めない");
        }

        if (BinlogCompilations.Read(subject.BinlogPath).IsFailed(out var unreadable, out var build))
        {
            return (null, null, unreadable.Failure.ToString());
        }

        var (site, reason) = CompilerSites.Locate(log, subject.Sut);
        if (site is null)
        {
            return (null, null, reason);
        }

        return ProbeSetups.Read(build, site, subject.TestProject, Path.GetDirectoryName(subject.TestAssembly)!, new AssemblyRewrites(log)) is { } setup
            ? (site, setup, "")
            : (null, null, "対象の csc が build の compile の記録に無い");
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
