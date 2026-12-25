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
    /// 判定の意味が変わったので、版を持たない前の保存と違う版の保存は、再構築にも継承にも順序の手がかりにも使わず、捨てて走らせ直す
    /// </remarks>
    public const int SchemaVersion = 2;

    /// <summary>保存先に並べて置く、判定の確定ごとの追記の記録の path</summary>
    /// <param name="snapshotPath">保存 file の path</param>
    /// <returns>追記の記録の path</returns>
    public static string JournalPathOf(string snapshotPath) => Path.ChangeExtension(snapshotPath, JournalExtension);

    /// <summary>実行全体の判定の、次回の継承元としての保存形への写像</summary>
    /// <remarks>
    /// 判定を確定できなかった変異が残る保存は、生成入力の全体の指紋と変異 assembly の hash を持たない。全体の再構築に一致せず、変異ごとの継承だけが使える
    /// 入力の閉包の同一性は、判定を確定できなかった変異が残る保存も持つ。止まった走行の続きを、同じ入力に対してだけ許すため
    /// </remarks>
    /// <param name="mutants">全変異</param>
    /// <param name="verdicts">変異の連番から確定結果への対応</param>
    /// <param name="tests">連番順のテストの素性</param>
    /// <param name="coverage">今回の被覆表</param>
    /// <param name="context">再利用の同一性と成果物の素性</param>
    /// <returns>保存する内容</returns>
    public static SnapshotDocument Describe(
        IReadOnlyList<Mutant> mutants,
        IReadOnlyDictionary<MutantId, MutantVerdict> verdicts,
        IReadOnlyList<TestCaseInfo> tests,
        CoverageMap coverage,
        SnapshotContext context
    )
    {
        var complete = !verdicts.Values.Any(verdict => verdict is MutantVerdict.Unjudged);
        var files = mutants
            .GroupBy(m => m.FilePath, StringComparer.Ordinal)
            .Where(group => File.Exists(group.Key))
            .ToDictionary(
                group => group.Key,
                group => new SnapshotFile(
                    HashOf(group.Key),
                    group.OrderBy(m => m.Id.Value).Select(m => ToSaved(m, verdicts, coverage)).ToArray()
                ),
                StringComparer.Ordinal
            );
        return new SnapshotDocument(
            HashOf(context.TestAssemblyPath),
            complete ? context.Identity?.Fingerprint : null,
            complete && File.Exists(context.MutatedAssemblyPath) ? HashOf(context.MutatedAssemblyPath) : null,
            context.CompileErrorIds.Select(id => id.Value).Order().ToArray(),
            tests
                .Select(t => new SnapshotTest(
                    context.Roster.Id(t.Index),
                    t.DisplayName,
                    t.BaselineMs,
                    t.BaselinePassed,
                    context.Roster.ProbeCount(t.Index)
                ))
                .ToArray(),
            coverage.AmbientMutants.Select(id => id.Value).Order().ToArray(),
            files,
            context.Identity?.Closure,
            SchemaVersion
        );
    }

    /// <summary>判定の保存要求から永続形への変換</summary>
    /// <param name="request">観測した判定と再利用の同一性を持つ保存内容</param>
    /// <returns>書き出す保存形</returns>
    internal static SnapshotDocument Describe(SnapshotSaveRequest request) =>
        Describe(
            request.Mutants,
            request.Verdicts,
            request.Baseline.Tests,
            request.Baseline.Coverage,
            new SnapshotContext(
                request.TestAssemblyPath,
                request.Identity,
                request.MutatedAssemblyPath,
                request.CompileErrorIds,
                request.Baseline.Roster
            )
        );

    /// <summary>最終保存の置換と成功後の中断記録の除去</summary>
    /// <param name="request">最終の判定を持つ保存要求</param>
    /// <param name="snapshotPath">対象の保存先</param>
    internal static void Save(SnapshotSaveRequest request, string snapshotPath)
    {
        Write(Describe(request), snapshotPath);
        File.Delete(JournalPathOf(snapshotPath));
    }

    /// <summary>保存の書き出し。途中で止まっても前の保存を壊さないよう、別 file へ書いてから置き換える</summary>
    /// <param name="document">保存する内容</param>
    /// <param name="path">書き出す file の path</param>
    public static void Write(SnapshotDocument document, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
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
    private static SnapshotMutant ToSaved(
        Mutant mutant,
        IReadOnlyDictionary<MutantId, MutantVerdict> verdicts,
        CoverageMap coverage
    )
    {
        var covering = coverage.ObservedCoveringTests(mutant.Id);
        var killed = verdicts[mutant.Id] as MutantVerdict.Killed;
        return new(
            mutant.OperatorName,
            mutant.Span.Line,
            mutant.Span.Column,
            mutant.Span.EndLine,
            mutant.Span.EndColumn,
            mutant.Replacement,
            VerdictNames.For(verdicts[mutant.Id]),
            killed?.KillerTest,
            mutant.Original,
            mutant.InStaticContext,
            covering?.Select(t => t.Value).Order().ToArray(),
            covering is null ? null : coverage.TriggeringTests(mutant.Id).Select(t => t.Value).Order().ToArray(),
            mutant.ReferenceKey,
            killed?.KillerName
        );
    }
}

/// <summary>保存に添える再利用の同一性と成果物の素性</summary>
/// <param name="TestAssemblyPath">テスト assembly の絶対 path</param>
/// <param name="Identity">再利用の同一性。保存形へは、判定が全て確定した保存だけが全体の指紋を、全ての保存が閉包の同一性を写す。不在なら何も写さない</param>
/// <param name="MutatedAssemblyPath">変異 assembly の絶対 path。生成しなかった場合は不在</param>
/// <param name="CompileErrorIds">rollback で無効化された変異の連番</param>
/// <param name="Roster">連番順のテストの名簿</param>
public sealed record SnapshotContext(
    string TestAssemblyPath,
    ReuseIdentity? Identity,
    string? MutatedAssemblyPath,
    IReadOnlySet<MutantId> CompileErrorIds,
    TestRoster Roster
);
