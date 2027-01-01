namespace DataSource.Target;

/// <summary>テストの data source の列挙と class・assembly の hook からだけ通る値</summary>
public static class Seeds
{
    /// <summary>data source が列挙する値(変異によるテストの識別子の変更)</summary>
    public static int First() => 1 + 2;

    /// <summary>class の最初のテストの前に一度だけ走る hook が読む値</summary>
    public static int Gate() => 40 + 2;

    /// <summary>複数の class が共有する準備で一度だけ走る hook が読む値</summary>
    public static int Shared() => 50 + 2;

    /// <summary>テストが class の fixture に足す値(0 でなければ気付くのは同じ fixture を後で使うテストだけ)</summary>
    public static int Drift() => 60 - 60;
}
