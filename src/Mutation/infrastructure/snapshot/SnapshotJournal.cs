using Mutation.Domain;
using Mutation.Application;
using System.Text;
using System.Text.Json;

namespace Mutation.Infrastructure.Snapshot;

/// <summary>判定の確定ごとに一行ずつ追記する、保存に畳む前の記録</summary>
/// <remarks>
/// 一行目は走行の前に分かっている判定を持つ保存の全体、二行目からは確定した判定の一件ずつである。
/// 一行を書くごとに flush するので、process が殺されても、書き終えた行は残る
/// </remarks>
internal sealed class SnapshotJournal : IVerdictJournal
{
    /// <summary>一行 JSON の書式</summary>
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);

    /// <summary>中断記録と同じ対象の最終保存先</summary>
    private readonly string snapshotPath;

    /// <summary>変異の連番から、保存の中での file と順番への対応</summary>
    private readonly Dictionary<MutantId, (string File, int Index)> places;

    /// <summary>記録を始めたときの保存の全体。ファイルとテスト assembly の内容の hash を、始め直しと最後の保存でも使う</summary>
    private readonly SnapshotDocument begun;

    /// <summary>追記の書き込み口。始め直しで置き換わる</summary>
    private StreamWriter writer;

    /// <summary>複数の lane からの追記を一行ずつにする排他</summary>
    private readonly object gate = new();

    /// <summary>実行の前の判定を一行目に書いた記録の開始</summary>
    /// <param name="checkpoint">実行の前に分かっている判定を持つ、保存する内容</param>
    public SnapshotJournal(SnapshotSaveRequest checkpoint)
    {
        snapshotPath = checkpoint.SnapshotPath;
        begun = SnapshotStore.Describe(checkpoint);
        places = Places(checkpoint.Mutants, begun);
        writer = Open(begun);
    }

    /// <inheritdoc />
    public void Append(MutantId id, MutantVerdict verdict)
    {
        if (!places.TryGetValue(id, out var place))
        {
            return;
        }

        var killed = verdict as MutantVerdict.Killed;
        var entry = new JournalEntry(place.File, place.Index, VerdictNames.For(verdict), killed?.KillerTest, killed?.KillerName,
            (verdict as MutantVerdict.CompileError)?.Detail);
        lock (gate)
        {
            writer.WriteLine(JsonSerializer.Serialize(entry, Serializer));
        }
    }

    /// <inheritdoc />
    public void Restart(SnapshotSaveRequest checkpoint)
    {
        lock (gate)
        {
            writer.Dispose();
            writer = Open(SnapshotStore.Describe(checkpoint, begun));
        }
    }

    /// <inheritdoc />
    public void Commit(SnapshotSaveRequest final)
    {
        Dispose();
        SnapshotStore.Save(SnapshotStore.Describe(final, begun), snapshotPath);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            writer.Dispose();
        }
    }

    /// <summary>一行目に保存の全体を書いた、追記できる記録の用意</summary>
    /// <param name="document">一行目に書く保存の全体</param>
    /// <returns>二行目からの書き込み口</returns>
    private StreamWriter Open(SnapshotDocument document)
    {
        var journalPath = SnapshotStore.JournalPathOf(snapshotPath);
        Directory.CreateDirectory(Path.GetDirectoryName(journalPath)!);
        var pending = journalPath + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(new JournalBegin(document), Serializer) + "\n");
        File.Move(pending, journalPath, overwrite: true);
        return new StreamWriter(
            new FileStream(journalPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(false)
        ) { AutoFlush = true, NewLine = "\n" };
    }

    /// <summary>保存形が file ごとに連番順で並べる変異の、file と順番の控え</summary>
    private static Dictionary<MutantId, (string File, int Index)> Places(IReadOnlyList<Mutant> mutants, SnapshotDocument document) =>
        mutants
            .GroupBy(m => m.FilePath, StringComparer.Ordinal)
            .Where(group => document.Files.ContainsKey(group.Key))
            .SelectMany(group => group.OrderBy(m => m.Id.Value).Select((m, index) => (m.Id, (group.Key, index))))
            .ToDictionary(pair => pair.Id, pair => pair.Item2);
}

/// <summary>追記の記録の一行目。走行の前に分かっている判定を持つ保存の全体</summary>
/// <param name="Begin">保存の全体</param>
internal sealed record JournalBegin(SnapshotDocument Begin);

/// <summary>追記の記録の二行目からの、確定した判定の一件</summary>
/// <param name="File">変異を置いたファイルの絶対 path</param>
/// <param name="Index">保存の中でのファイル内の順番</param>
/// <param name="Status">判定の状態名</param>
/// <param name="KilledBy">検出したテストの識別子。検出以外は不在</param>
/// <param name="KillerName">変異で増えた検出テストの表示名。元の名簿にあるテストと検出以外は不在</param>
/// <param name="Detail">compile の失敗の診断。それ以外の判定は不在</param>
internal sealed record JournalEntry(string File, int Index, string Status, string? KilledBy, string? KillerName = null, string? Detail = null);
