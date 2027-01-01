using TypeModeling.Domain;

namespace Mutation.Domain;

/// <summary>変異一件をどの実行形で検査するか</summary>
[Closed]
public abstract record MutantExecution
{
    /// <summary>列挙した派生以外の実行形を塞ぐ基底の構築</summary>
    private MutantExecution() { }

    /// <summary>共有ホストで走らせるときのテスト列と実行時間予算</summary>
    public abstract (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) ResidentSlice { get; }

    /// <summary>隔離 process で走らせるときのテスト列と実行時間予算</summary>
    public abstract (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) IsolatedSlice { get; }

    /// <summary>隔離 process だけで確定させる実行形への写像</summary>
    /// <returns>隔離面のテスト列と予算を持つ実行形</returns>
    public virtual Isolated ToIsolated()
    {
        var (order, budget) = IsolatedSlice;
        return new Isolated(order, budget);
    }

    /// <summary>常駐の共有ホストで判定を確定させる実行形</summary>
    /// <param name="TestOrder">
    /// 実行するテスト連番(所要時間の短い順)
    /// 前回の検出テストを先に回す指定があるときはそのテストが先頭
    /// </param>
    /// <param name="BudgetMs">無限走行と判定するまでの実行時間予算</param>
    public sealed record Resident(IReadOnlyList<TestIndex> TestOrder, double BudgetMs)
        : MutantExecution
    {
        /// <inheritdoc />
        public override (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) ResidentSlice =>
            (TestOrder, BudgetMs);

        /// <inheritdoc />
        public override (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) IsolatedSlice =>
            (TestOrder, BudgetMs);
    }

    /// <summary>環境変数で事前活性化した新規 process で判定を確定させる実行形</summary>
    /// <param name="TestOrder">
    /// 実行するテスト連番
    /// strict では発見した全テストの発見の順で review では所要時間の短い順
    /// </param>
    /// <param name="BudgetMs">無限走行と判定するまでの実行時間予算</param>
    public sealed record Isolated(IReadOnlyList<TestIndex> TestOrder, double BudgetMs)
        : MutantExecution
    {
        /// <summary>
        /// 変異を検出しそうなテストだけを先に別の新規 process で走らせる短い実行形
        /// 検出だけを採り検出しなければ全体を走らせる手順
        /// 先に試さなければ不在
        /// </summary>
        public Isolated? Likely { get; init; }

        /// <summary>
        /// 検出だけを採り後に全体の実行が控える部分かどうかを示す値
        /// 変異が名簿を変えて求めたテストが消えれば変異後の名簿を代わりに走らせずに終了
        /// </summary>
        public bool Partial { get; init; }

        /// <inheritdoc />
        public override (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) ResidentSlice =>
            (TestOrder, BudgetMs);

        /// <inheritdoc />
        public override (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) IsolatedSlice =>
            (TestOrder, BudgetMs);

        /// <inheritdoc />
        public override Isolated ToIsolated() => this;
    }

    /// <summary>直列の対照の順をたどる常駐 process で元の実行と同じ事前状態から被覆テストを走らせる実行形</summary>
    /// <remarks>
    /// 被覆テストの直前までを不活性で流し変異を活性化した被覆テストの後で process の状態が事前状態に戻ることを確かめる手順
    /// 事前状態に戻ることを確かめられなければ Fallback の新規 process で全件を検査
    /// </remarks>
    /// <param name="Observers">直列の対照で変異を通ったテスト(対照で始めた順)</param>
    /// <param name="Fallback">証明できなかった場合の新規 process での全件検査</param>
    public sealed record Certified(IReadOnlyList<TestIndex> Observers, Isolated Fallback)
        : MutantExecution
    {
        /// <inheritdoc />
        public override (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) ResidentSlice =>
            (Observers, Fallback.BudgetMs);

        /// <inheritdoc />
        public override (IReadOnlyList<TestIndex> TestOrder, double BudgetMs) IsolatedSlice =>
            Fallback.IsolatedSlice;

        /// <inheritdoc />
        public override Isolated ToIsolated() => Fallback;
    }
}
