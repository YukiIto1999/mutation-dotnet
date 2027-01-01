using System.Globalization;
using System.Text.Json;
using Mutation.Application;
using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Infrastructure.Reports;

public static partial class StrykerReport
{
    /// <summary>書き出した互換 schema の報告の読み戻し</summary>
    /// <remarks>未知の status は読めない報告扱い(判定を偽らないため)</remarks>
    /// <param name="json">報告の内容</param>
    /// <param name="reportPath">失敗の説明に添える報告の path</param>
    /// <returns>成功なら報告の内容(形が合わなければ理由)</returns>
    public static Result<RecordedReport, PipelineFailure> Parse(string json, string reportPath)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var projectRoot = RequiredString(root, "projectRoot");
            var mutants = root.GetProperty("files")
                .EnumerateObject()
                .SelectMany(file =>
                    file.Value.GetProperty("mutants")
                        .EnumerateArray()
                        .Select(mutant =>
                            Recorded(Path.GetFullPath(Path.Combine(projectRoot, file.Name)), mutant)
                        )
                )
                .ToArray();
            return Result.Succeeded(
                new RecordedReport(projectRoot, mutants, Unanalysed(root), Run(root))
            );
        }
        catch (Exception exception)
            when (exception
                    is JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
                        or FormatException
            )
        {
            return Result.Failed<PipelineFailure>(
                new PipelineFailure.ReportUnreadable(reportPath, exception.Message)
            );
        }
    }

    /// <summary>報告の変異一件を記録された変異に復元する処理</summary>
    private static RecordedMutant Recorded(string filePath, JsonElement mutant)
    {
        var location = mutant.GetProperty("location");
        var start = location.GetProperty("start");
        var end = location.GetProperty("end");
        return new RecordedMutant(
            RequiredString(mutant, "id"),
            filePath,
            new SourceSpan(
                start.GetProperty("line").GetInt32(),
                start.GetProperty("column").GetInt32(),
                end.GetProperty("line").GetInt32(),
                end.GetProperty("column").GetInt32()
            ),
            RequiredString(mutant, "mutatorName"),
            RequiredString(mutant, "replacement"),
            Verdict(mutant)
        );
    }

    /// <summary>status と最初の検出テストからの確定結果の復元(互換の状態名でなければ失敗)</summary>
    private static MutantVerdict Verdict(JsonElement mutant)
    {
        var status = RequiredString(mutant, "status");
        var killer =
            mutant.TryGetProperty("killedBy", out var killedBy) && killedBy.GetArrayLength() > 0
                ? killedBy[0].GetString()
                : null;
        var verdict = VerdictNames.Restore(status, killer);
        return VerdictNames.For(verdict) == status
            ? verdict
            : throw new FormatException($"未知の status {status}");
    }

    /// <summary>
    /// `--since` の選別で未分析にした関係について報告の run が残した記述
    /// 差分運用でない報告や前の版の報告では空
    /// </summary>
    private static string[] Unanalysed(JsonElement root) =>
        root.TryGetProperty("run", out var run)
        && run.TryGetProperty("selection", out var selection)
        && selection.ValueKind == JsonValueKind.Array
            ? [.. selection.EnumerateArray().SelectMany(UnanalysedOf)]
            : [];

    /// <summary>対象一件の選別が残した未分析の関係と件数の列</summary>
    private static IEnumerable<string> UnanalysedOf(JsonElement target) =>
        target
            .GetProperty("unanalysed")
            .EnumerateArray()
            .Select(reason =>
                $"{RequiredString(target, "target")}: {RequiredString(reason, "relation")} {reason.GetProperty("paths").GetArrayLength().ToString(CultureInfo.InvariantCulture)} 件"
            );

    /// <summary>報告の run が残した走行の状態の復元(この道具が状態を書かなかった報告では不在)</summary>
    /// <remarks>未知の状態は全対象の判定に至った走行と取り違えないよう読めない報告としての扱い</remarks>
    private static RecordedRun? Run(JsonElement root)
    {
        if (!root.TryGetProperty("run", out var run) || !run.TryGetProperty("state", out var state))
        {
            return null;
        }

        var name = state.GetString();
        return name switch
        {
            "completed" or "unjudged" => new RecordedRun.Finished(),
            "interrupted" => new RecordedRun.Interrupted(TargetNames(run, "interruptedTargets")),
            "failed" => new RecordedRun.Failed(TargetNames(run, "failedTargets")),
            _ => throw new FormatException($"未知の run.state {name}"),
        };
    }

    /// <summary>報告の run の欄にある対象の名前の列(欄がなければ空)</summary>
    private static string[] TargetNames(JsonElement run, string field) =>
        run.TryGetProperty(field, out var targets)
            ?
            [
                .. targets
                    .EnumerateArray()
                    .Select(target =>
                        target.GetString() ?? throw new FormatException($"{field} に null がある")
                    ),
            ]
            : [];

    /// <summary>必須の文字列の欄の値(null なら読めない報告として失敗)</summary>
    private static string RequiredString(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ?? throw new FormatException($"{name} が null");
}
