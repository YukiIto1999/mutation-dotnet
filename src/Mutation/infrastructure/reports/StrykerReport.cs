using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Reports;

/// <summary>Stryker 互換 mutation-report.json の書き出しと読み戻し</summary>
public static partial class StrykerReport
{
    /// <summary>検出行列の欄を行のある変異だけに書く互換 schema の camelCase の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// 確定結果の互換 schema での書き出し
    /// 対象をまたいで一つの報告にまとめる形式
    /// </summary>
    /// <param name="result">実行全体の確定結果</param>
    /// <param name="projectRoot">報告内の相対 path の基準</param>
    /// <param name="outputPath">書き出す file の path</param>
    public static void Write(MutationRunResult result, string projectRoot, string outputPath)
    {
        var qualify = result.Outcomes.Count > 1;
        var proofs = new Proofs(result);
        var files = result
            .Completed.SelectMany(target => target.Mutants.Select(mutant => (target, mutant)))
            .GroupBy(pair => pair.mutant.FilePath)
            .ToDictionary(
                group => Path.GetRelativePath(projectRoot, group.Key).Replace('\\', '/'),
                group => new
                {
                    language = "cs",
                    source = File.Exists(group.Key) ? File.ReadAllText(group.Key) : "",
                    mutants = group
                        .Select(pair => Describe(pair.target, pair.mutant, qualify, proofs))
                        .ToArray(),
                }
            );
        var report = new
        {
            schemaVersion = "2",
            thresholds = new { high = 80, low = 60 },
            projectRoot,
            testFiles = result.Completed.ToDictionary(
                target => target.Name,
                target => new
                {
                    tests = target
                        .Tests.Select(test => new ReportedTest(
                            ReportId(target, Uid(test), qualify),
                            target.Suites.Count == 0 ? test.NativeId ?? test.Id : null,
                            test.DisplayName
                        ))
                        .Concat(
                            AddedKillers(target)
                                .Select(killed => new ReportedTest(
                                    ReportId(target, killed.KillerTest, qualify),
                                    null,
                                    killed.KillerName ?? killed.KillerTest
                                ))
                        ),
                }
            ),
            run = RunStateReport.Describe(result),
            files,
        };
        File.WriteAllText(outputPath, JsonSerializer.Serialize(report, Serializer));
    }

    /// <summary>
    /// 元の名簿に無いテストによる検出
    /// 変異で増えたテストだけが失敗した変異で起きる検出
    /// テストごとに返す最初の一件
    /// </summary>
    private static IEnumerable<MutantVerdict.Killed> AddedKillers(TargetResult target)
    {
        var known = target.Tests.Select(Uid).ToHashSet(StringComparer.Ordinal);
        return target
            .Mutants.Select(mutant => target.Verdicts[mutant.Id])
            .OfType<MutantVerdict.Killed>()
            .Where(killed => known.Add(killed.KillerTest));
    }

    /// <summary>
    /// 変異一件の互換 schema での記述
    /// 連番は対象名で修飾して一意にしたもの
    /// </summary>
    /// <remarks>検出行列の行を持つ変異での killedBy と coveredBy と testsCompleted と statusReason への行の書き出し</remarks>
    private static object Describe(TargetResult target, Mutant mutant, bool qualify, Proofs proofs)
    {
        var verdict = target.Verdicts[mutant.Id];
        var killer = verdict is MutantVerdict.Killed killed
            ? new[] { ReportId(target, killed.KillerTest, qualify) }
            : Array.Empty<string>();
        var row = target.Detections.GetValueOrDefault(mutant.Id);
        var source = target.SourceMutantIds?.Contains(mutant.Id) == true;
        var covering = source ? null : target.Coverage?.ObservedCoveringTests(mutant.Id);
        var engine = source ? "source" : "schemata";
        return new
        {
            id = $"{target.Name}:{mutant.Id.Value.ToString(CultureInfo.InvariantCulture)}",
            mutatorName = mutant.OperatorName,
            referenceKey = mutant.ReferenceKey,
            sourceEdit = mutant.SourceEdit is { } patch
                ? new
                {
                    documentSha256 = mutant.SourceDocumentSha256,
                    start = patch.Start,
                    length = patch.Length,
                    text = patch.Text,
                }
                : null,
            engine = target.Suites.Count > 0 ? "per-suite" : engine,
            sourceEvidence = target.SourceEvidence?.GetValueOrDefault(mutant.Id),
            original = mutant.Original,
            replacement = mutant.Replacement,
            location = new
            {
                start = new { line = mutant.Span.Line, column = mutant.Span.Column },
                end = new { line = mutant.Span.EndLine, column = mutant.Span.EndColumn },
            },
            status = VerdictNames.For(verdict),
            killedBy = verdict is MutantVerdict.Killed
                ? Killers(target, row, killer, qualify)
                : killer,
            coveredBy = covering is null ? null : TestIds(target, covering, qualify),
            plannedTestIds = row is null ? null : TestIds(target, row.Planned, qualify),
            notRunTestIds = row is null ? null : TestIds(target, row.NotRun, qualify),
            matrixComplete = row?.IsComplete,
            interruptedMatrixRuns = row is not { InterruptedRuns.Count: > 0 }
                ? null
                : row.InterruptedRuns.Select(run => new
                {
                    runId = run.RunId,
                    passedTestIds = TestIds(target, run.Passed, qualify),
                    failedTestIds = TestIds(target, run.Failed, qualify),
                }),
            matrixMissingSuites = row is { MissingSuites.Count: > 0 } ? row.MissingSuites : null,
            testsCompleted = row is null ? (int?)null : row.Planned.Count - row.NotRun.Count,
            statusReason = StatusReason(
                verdict,
                target,
                row,
                target.ProbeUnavailable?.GetValueOrDefault(mutant.Id)
            ),
            @static = mutant.InStaticContext,
            proof = proofs.Of(target, mutant, verdict),
        };
    }

    /// <summary>
    /// 判定を確定できなかった理由か build の拒否の診断を示しどちらもなければ検出行列の未実行のテストを名指しする変異の statusReason
    /// compile の検査器が判定できなかった変異では判定できなかった理由を続ける形式
    /// </summary>
    private static string? StatusReason(
        MutantVerdict verdict,
        TargetResult target,
        DetectionRow? row,
        string? unprobed
    ) =>
        (VerdictReason(verdict, target, row), unprobed) switch
        {
            (var reason, null) => reason,
            (null, var probe) => $"Compiler probe unavailable, judged by the SDK build ({probe})",
            (var reason, var probe) => $"{reason}; compiler probe unavailable ({probe})",
        };

    /// <summary>判定を確定できなかった理由か build の拒否の診断を示しどちらもなければ検出行列の未実行のテストを名指しする記述</summary>
    private static string? VerdictReason(
        MutantVerdict verdict,
        TargetResult target,
        DetectionRow? row
    ) =>
        verdict switch
        {
            MutantVerdict.Unjudged unjudged => RunStateReport.Reason(unjudged.Cause),
            MutantVerdict.CompileError { Detail: { } detail } => $"Rejected by the build: {detail}",
            MutantVerdict.TimedOut { Detail: { } detail } => $"Stopped: {detail}",
            _ when row is { MissingSuites.Count: > 0 } =>
                $"Detection matrix incomplete; missing rows from suites: {string.Join(", ", row.MissingSuites)}",
            _ when row is { MissingFinal: true } =>
                "Detection matrix incomplete; no final response from the isolated run",
            _ when row is { IsComplete: false } =>
                $"Detection matrix incomplete; not run: {string.Join(", ", Names(target, row.NotRun))}",
            _ => null,
        };

    /// <summary>行に含まれず別 suite が証明した検出も残す一覧</summary>
    private static string[] Killers(
        TargetResult target,
        DetectionRow? row,
        string[] witness,
        bool qualify
    )
    {
        if (row is not { Failed.Count: > 0 } || (row.MissingFinal && target.Suites.Count == 0))
        {
            return witness;
        }
        var failures = TestIds(target, row.Failed, qualify);
        return target.Suites.Count == 0
            ? failures
            : [.. failures.Union(witness, StringComparer.Ordinal)];
    }

    /// <summary>テストの表示名が重なっても実行対象を識別できる報告用の列</summary>
    private static string[] TestIds(
        TargetResult target,
        IReadOnlyList<TestIndex> indexes,
        bool qualify
    ) =>
        indexes
            .Select(index => ReportId(target, Uid(target.Tests[index.Value]), qualify))
            .ToArray();

    /// <summary>テストの識別子(識別子を持たない名簿では表示名)</summary>
    private static string Uid(TestCaseInfo test) => test.Id ?? test.DisplayName;

    /// <summary>別のテスト project や TFM で同じ runner UID を返しても報告内の参照が一つのテストを指すための名前</summary>
    private static string ReportId(TargetResult target, string uid, bool qualify) =>
        qualify ? $"{Uri.EscapeDataString(target.Name)}/{uid}" : uid;

    /// <summary>対象のテストの素性の並びと一致するテスト連番からの表示名の列</summary>
    private static string[] Names(TargetResult target, IReadOnlyList<TestIndex> indexes) =>
        indexes.Select(index => target.Tests[index.Value].DisplayName).ToArray();

    /// <summary>報告の `testFiles` のテスト一件</summary>
    /// <param name="Id">報告内で一意の識別子(`killedBy` などの参照先)</param>
    /// <param name="RuntimeId">
    /// 元の build の runner が返す識別子
    /// suite をまとめた対象では不在
    /// 変異で増えたテストでも不在
    /// </param>
    /// <param name="Name">表示名</param>
    private sealed record ReportedTest(string Id, string? RuntimeId, string Name);
}
