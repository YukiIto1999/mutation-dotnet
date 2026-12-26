using Mutation.Application;
using Mutation.Domain;
using System.Security.Cryptography;
using System.Text.Json;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>前回実行の判定を継承するための保存と読出</summary>
public static class SnapshotStore
{
    /// <summary>camelCase の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>出力 directory 内での保存先</summary>
    public const string FileName = "snapshot.json";

    /// <summary>保存先に並べて置く、判定の確定ごとの追記の記録の拡張子</summary>
    private const string JournalExtension = ".verdicts.jsonl";

    /// <summary>保存の書式と判定の意味の版</summary>
    /// <remarks>
    /// 版 2 で、strict と review の判定を検査の方式ごとの同一性へ分け、新規 host での到達の観測による未被覆を加えた。
    /// 版 3 で、単体の source で判定した変異の印と診断、元のテストの観測の名簿の件数を加えた。
    /// 判定の意味が変わったので、版を持たない前の保存と違う版の保存は、再構築にも継承にも順序の手がかりにも使わず、捨てて走らせ直す
    /// </remarks>
    public const int SchemaVersion = 3;

    /// <summary>保存先に並べて置く、判定の確定ごとの追記の記録の path</summary>
    /// <param name="snapshotPath">保存 file の path</param>
    /// <returns>追記の記録の path</returns>
    public static string JournalPathOf(string snapshotPath) => Path.ChangeExtension(snapshotPath, JournalExtension);

    /// <summary>実行全体の判定の、次回の継承元としての保存形への写像</summary>
    /// <remarks>
    /// 判定を確定できなかった変異が残る保存は、生成入力の全体の指紋を持たない。全体の再構築に一致せず、変異ごとの継承だけが使える
    /// 入力の閉包の同一性は、判定を確定できなかった変異が残る保存も持つ。止まった走行の続きを、同じ入力に対してだけ許すため
    /// </remarks>
    /// <param name="request">判定と被覆の観測と、再利用の同一性を持つ保存要求</param>
    /// <param name="begun">同じ走行が記録を始めたときの保存形。渡せば、file の内容の hash をここから引き継ぎ、file を読まない</param>
    /// <returns>書き出す保存形</returns>
    public static SnapshotDocument Describe(SnapshotSaveRequest request, SnapshotDocument? begun = null)
    {
        var complete = request.Rebuildable && !request.Verdicts.Values.Any(verdict => verdict is MutantVerdict.Unjudged);
        var files = request.Mutants
            .GroupBy(m => m.FilePath, StringComparer.Ordinal)
            .Where(group => begun?.Files.ContainsKey(group.Key) ?? File.Exists(group.Key))
            .ToDictionary(
                group => group.Key,
                group => new SnapshotFile(
                    begun?.Files[group.Key].Hash ?? HashOf(group.Key),
                    group.OrderBy(m => m.Id.Value).Select(m => ToSaved(m, request)).ToArray()
                ),
                StringComparer.Ordinal
            );
        var observed = request.Baseline is { } baseline
            ? baseline.Tests.Select(t => new SnapshotTest(baseline.Roster.Id(t.Index), t.DisplayName, t.BaselineMs, t.BaselinePassed)).ToArray()
            : [];
        return new SnapshotDocument(
            begun?.TestAssemblyHash ?? HashOf(request.TestAssemblyPath),
            complete ? request.Identity?.Fingerprint : null,
            [.. observed, .. request.AddedTests.Select(t => new SnapshotTest(t.Id ?? t.DisplayName, t.DisplayName, t.BaselineMs, t.BaselinePassed))],
            files,
            request.Identity?.Closure,
            SchemaVersion,
            observed.Length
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

    /// <summary>保存の書き出し。途中で止まっても前の保存を壊さないよう、別 file へ書いてから置き換える</summary>
    /// <param name="document">保存する内容</param>
    /// <param name="path">書き出す file の path</param>
    public static void Write(SnapshotDocument document, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(document, Serializer));
        File.Move(pending, path, overwrite: true);
    }

    /// <summary>前回の保存を読み出す。保存の前に止まった走行の追記の記録があれば、それを優先する</summary>
    /// <remarks>版が今回の SchemaVersion と違う保存は、読めても不在にする。止まった走行の記録の版が違うときも、それより古い保存へは戻らない</remarks>
    /// <param name="path">保存 file の path</param>
    /// <returns>前回の判定一式。読めないか版が違えば不在</returns>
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
            return Current(JsonSerializer.Deserialize<SnapshotDocument>(File.ReadAllText(path), Serializer));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>今回の版の保存だけの通過。違う版と版のない保存は不在</summary>
    private static SnapshotDocument? Current(SnapshotDocument? document) =>
        document?.SchemaVersion == SchemaVersion ? document : null;

    /// <summary>file 内容の SHA-256</summary>
    /// <param name="path">対象 file の path</param>
    /// <returns>16 進の hash 文字列</returns>
    public static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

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
            replayed ? null : request.Baseline?.Coverage.ObservedCoveringTests(mutant.Id)?.Select(t => t.Value).Order().ToArray(),
            mutant.ReferenceKey,
            killed?.KillerName,
            replayed,
            (verdict as MutantVerdict.CompileError)?.Detail
        );
    }
}
