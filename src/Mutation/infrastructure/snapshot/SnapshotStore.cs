using System.Text.Json;
using Mutation.Application;
using Mutation.Domain;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>前回実行の判定を継承するための保存と読出</summary>
public static class SnapshotStore
{
    /// <summary>camelCase の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>出力 directory 内での保存先</summary>
    public const string FileName = "snapshot.json";

    /// <summary>保存先に並べて置き判定が確定するごとに追記する記録の拡張子</summary>
    private const string JournalExtension = ".verdicts.jsonl";

    /// <summary>保存の書式と判定の意味の版</summary>
    /// <remarks>
    /// 版 2 で strict と review の判定を検査の方式ごとの同一性へ分けて新規 host での到達の観測による未被覆を追加
    /// 版 3 で単体の source で判定した変異の印と診断を追加
    /// 同じ版で元のテストの観測を記した名簿の件数と単体の source での検査に使う入力の同一性を追加
    /// 同じ版で同一性が含む file ごとの hash を除外
    /// 判定の意味が変わったので版のない以前の保存と今回とは違う版の保存を再構築にも継承にも順序の手がかりにも使わずに捨てて再走行
    /// </remarks>
    public const int SchemaVersion = 3;

    /// <summary>保存先に並べて置き判定が確定するごとに追記する記録の path</summary>
    /// <param name="snapshotPath">保存 file の path</param>
    /// <returns>追記の記録の path</returns>
    public static string JournalPathOf(string snapshotPath) =>
        Path.ChangeExtension(snapshotPath, JournalExtension);

    /// <summary>実行全体の判定を次回の継承元としての保存形に写す写像</summary>
    /// <remarks>
    /// 判定を確定できなかった変異が残る保存には生成入力全体の指紋なし
    /// 全体の再構築に一致せず使えるのは変異ごとの継承だけ
    /// 変異ごとの継承に使う同一性は判定を確定できなかった変異が残る保存も持つ情報
    /// 同一性を持つ理由は止まった走行の続きを同じ入力に対してだけ許すため
    /// </remarks>
    /// <param name="request">判定と被覆の観測と再利用の同一性を持つ保存要求</param>
    /// <returns>書き出す保存形</returns>
    public static SnapshotDocument Describe(SnapshotSaveRequest request)
    {
        var complete = !request.Verdicts.Values.Any(verdict => verdict is MutantVerdict.Unjudged);
        var files = request
            .Mutants.GroupBy(m => m.FilePath, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                IReadOnlyList<SnapshotMutant> (group) =>
                    [.. group.OrderBy(m => m.Id.Value).Select(m => ToSaved(m, request))],
                StringComparer.Ordinal
            );
        var identity = request.Identity.Match(
            static ReuseIdentity? (value) => value,
            static _ => null
        );
        return new SnapshotDocument(
            complete ? identity?.Fingerprint : null,
            [
                .. request.Baseline.Tests.Select(t => new SnapshotTest(
                    request.Baseline.Roster.Id(t.Index),
                    t.DisplayName,
                    t.BaselineMs
                )),
                .. request.AddedTests.Select(t => new SnapshotTest(
                    t.Id ?? t.DisplayName,
                    t.DisplayName,
                    t.BaselineMs
                )),
            ],
            files,
            identity?.Closure,
            identity?.Replay.Match(static string? (value) => value, static _ => null),
            SchemaVersion,
            request.Baseline.Tests.Count,
            identity?.Run
        );
    }

    /// <summary>最終保存の置換と成功後の中断記録の除去</summary>
    /// <param name="document">最終の判定を持つ保存形</param>
    /// <param name="snapshotPath">対象の保存先</param>
    internal static void Save(SnapshotDocument document, string snapshotPath)
    {
        Write(document, snapshotPath);
        File.Delete(JournalPathOf(snapshotPath));
    }

    /// <summary>
    /// 保存の書き出し
    /// 途中で止まっても前の保存を壊さないよう別 file へ書いてからの置き換え
    /// </summary>
    /// <param name="document">保存する内容</param>
    /// <param name="path">書き出す file の path</param>
    public static void Write(SnapshotDocument document, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(document, Serializer));
        File.Move(pending, path, overwrite: true);
    }

    /// <summary>
    /// 前回の保存の読み出し
    /// 保存の前に止まった走行の追記の記録があればその記録を優先
    /// </summary>
    /// <remarks>
    /// 版が今回の SchemaVersion と違う保存は読めても不在扱い
    /// 止まった走行の記録の版が違うときもその記録より古い保存へは戻らない扱い
    /// </remarks>
    /// <param name="path">保存 file の path</param>
    /// <returns>前回の判定一式(読めないか版が違えば不在)</returns>
    public static SnapshotDocument? Load(string path)
    {
        if (SnapshotJournalReplay.Recover(JournalPathOf(path)) is { } recovered)
        {
            return Current(recovered);
        }

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return Current(
                JsonSerializer.Deserialize<SnapshotDocument>(File.ReadAllText(path), Serializer)
            );
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>今回の版の保存だけの通過(違う版と版のない保存は不在)</summary>
    private static SnapshotDocument? Current(SnapshotDocument? document) =>
        document?.SchemaVersion == SchemaVersion ? document : null;

    /// <summary>一変異の保存形への写像</summary>
    private static SnapshotMutant ToSaved(Mutant mutant, SnapshotSaveRequest request)
    {
        var verdict = request.Verdicts[mutant.Id];
        var killed = verdict as MutantVerdict.Killed;
        var replayed = request.SourceReplayed.Contains(mutant.Id);
        return new(
            mutant.OperatorName,
            mutant.Span.Line,
            mutant.Span.Column,
            mutant.Span.EndLine,
            mutant.Span.EndColumn,
            mutant.Replacement,
            VerdictNames.For(verdict),
            killed?.KillerTest,
            mutant.Original,
            mutant.InStaticContext,
            replayed
                ? null
                : request
                    .Baseline.Coverage.ObservedCoveringTests(mutant.Id)
                    ?.Select(t => t.Value)
                    .ToArray(),
            mutant.ReferenceKey,
            killed?.KillerName,
            replayed,
            VerdictNames.Detail(verdict)
        );
    }
}
