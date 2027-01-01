using System.Text.Json;
using System.Text.Json.Serialization;
using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reference;

/// <summary>基準経路の候補の一覧と判定の記録の JSON への書き出し</summary>
/// <remarks>
/// 出力 directory の下に上書きで書く各項目の出力先
/// 一覧は `reference/candidates.json`(schema `mutation-reference-candidates/1`)
/// 判定は `reference/result.json`(schema `mutation-reference-result/1`)
/// compile の検査器が拒否を確定した変異は `reference/probe.json`(schema `mutation-compiler-probe/1`)
/// </remarks>
public sealed partial class ReferenceReports : IReferenceReports
{
    /// <summary>一覧の schema の名前と版</summary>
    public const string CandidatesSchema = "mutation-reference-candidates/1";

    /// <summary>判定の schema の名前と版</summary>
    public const string ResultSchema = "mutation-reference-result/1";

    /// <summary>不在の欄を書かない camelCase の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <inheritdoc />
    public string WriteCandidates(string outputDirectory, ReferenceCatalog catalog)
    {
        var report = new
        {
            schema = CandidatesSchema,
            target = Target(catalog.Projects, catalog.Layout),
            candidateCount = catalog.Candidates.Count,
            executableCount = catalog.Candidates.Count(c => c.Key is not null),
            candidates = catalog.Candidates.Select(Candidate).ToArray(),
        };
        return Write(outputDirectory, "candidates.json", report);
    }

    /// <inheritdoc />
    public string WriteResult(string outputDirectory, ReferenceResult result)
    {
        var report = new
        {
            schema = ResultSchema,
            target = Target(result.Projects, result.Layout),
            key = result.Mutant.Key,
            candidate = Candidate(result.Mutant),
            runner = new
            {
                kind = RunnerName(result.Launch.Runner),
                testProject = result.Launch.TestProject,
                targetPath = result.Launch.TargetPath,
            },
            testUids = result.TestUids,
            baseline = Run(result.Baseline),
            mutantBuildFailure = result.MutantBuildFailure is { } failure
                ? new { stage = failure.Stage, detail = failure.Detail }
                : null,
            mutant = result.Mutated is { } mutated ? Run(mutated) : null,
            verdict = Verdict(result.Verdict),
        };
        return Write(outputDirectory, "result.json", report);
    }

    /// <summary>基準経路の記録の置き場</summary>
    /// <param name="outputDirectory">基準経路の出力先</param>
    /// <returns>出力先の中で基準経路だけが書く directory</returns>
    internal static string DirectoryOf(string outputDirectory) =>
        Path.Combine(outputDirectory, "reference");

    /// <summary>判定の記録の状態名</summary>
    /// <param name="verdict">判定</param>
    /// <returns>`Killed`・`Survived`・`CompileError`・`Unjudged` のいずれか</returns>
    public static string StatusName(ReferenceVerdict verdict) =>
        verdict switch
        {
            ReferenceVerdict.Killed => "Killed",
            ReferenceVerdict.Survived => "Survived",
            ReferenceVerdict.CompileError => "CompileError",
            ReferenceVerdict.Unjudged => "Unjudged",
        };

    /// <summary>起動の形の名前</summary>
    private static string RunnerName(NativeRunner runner) =>
        runner == NativeRunner.TestingPlatformApplication ? "mtp-app" : "vstest";

    /// <summary>対象と複写の記述</summary>
    private static object Target(TargetProjects projects, ReferenceLayout layout) =>
        new
        {
            project = projects.ProjectPath,
            testProject = projects.TestProjectPath,
            configuration = projects.Configuration,
            framework = projects.TargetFramework,
            roots = layout.Roots,
            omittedIgnored = layout.Omissions.Patterns,
            copiedFiles = layout.Files.Count,
            copiedLinks = layout.Links.Count,
        };

    /// <summary>候補一件の記述</summary>
    private static object Candidate(ReferenceMutant mutant) =>
        new
        {
            key = mutant.Key,
            @operator = mutant.OperatorName,
            document = mutant.Document,
            documentSha256 = mutant.DocumentSha256,
            span = Span(mutant.Span),
            original = mutant.Original,
            replacement = mutant.Replacement,
            schemata = new
            {
                admissible = mutant.SchemataExclusion is null,
                reason = mutant.SchemataExclusion,
            },
            sourceEdit = mutant.Edit.Patch is { } patch
                ? (object)
                    new
                    {
                        representable = true,
                        start = patch.Start,
                        length = patch.Length,
                        text = patch.Text,
                        sha256 = patch.Sha256,
                        originalSpan = Span(patch.OriginalSpan),
                        mutatedSpan = Span(patch.MutatedSpan),
                    }
                : new { representable = false, reason = mutant.Edit.Unrepresentable },
        };

    /// <summary>実行一回の記述</summary>
    private static object Run(NativeTestRun run) =>
        new
        {
            completion = run.Completion.GetType().Name,
            detail = run.Completion switch
            {
                NativeTestCompletion.Abnormal abnormal => abnormal.Detail,
                NativeTestCompletion.MemoryExceeded exceeded => MemoryJudgement.Describe(
                    exceeded.LimitBytes
                ),
                _ => null,
            },
            exitCode = run.ExitCode,
            command = run.Command,
            elapsedMs = run.ElapsedMs,
            reportPath = run.ReportPath,
            results = run
                .Results.Select(r => new
                {
                    testId = r.TestId,
                    name = r.Name,
                    outcome = r.Outcome.ToString(),
                    rawOutcome = r.RawOutcome,
                })
                .ToArray(),
            outputTail = run.OutputTail,
        };

    /// <summary>判定の記述</summary>
    private static object Verdict(ReferenceVerdict verdict) =>
        verdict switch
        {
            ReferenceVerdict.Killed killed => new
            {
                status = StatusName(verdict),
                killedBy = killed
                    .By.Select(r => new { testId = r.TestId, name = r.Name })
                    .ToArray(),
            },
            ReferenceVerdict.Survived survived => new
            {
                status = StatusName(verdict),
                passed = survived.Passed,
            },
            ReferenceVerdict.CompileError error => new
            {
                status = StatusName(verdict),
                detail = error.Detail,
            },
            ReferenceVerdict.Unjudged unjudged => (object)
                new
                {
                    status = StatusName(verdict),
                    reason = unjudged.Reason,
                    detail = unjudged.Detail,
                },
        };

    /// <summary>1 始まりの範囲の記述</summary>
    private static object Span(SourceSpan span) =>
        new
        {
            line = span.Line,
            column = span.Column,
            endLine = span.EndLine,
            endColumn = span.EndColumn,
        };

    /// <summary>出力 directory の `reference/` への書き出し</summary>
    private static string Write(string outputDirectory, string name, object report)
    {
        var path = Path.Combine(DirectoryOf(outputDirectory), name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(report, Serializer));
        return path;
    }
}
