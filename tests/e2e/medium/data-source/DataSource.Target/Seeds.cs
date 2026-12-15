namespace DataSource.Target;

/// <summary>テストの data source の列挙と class の hook からだけ通る値</summary>
public static class Seeds
{
    /// <summary>data source が列挙する値。変異はテストの識別子を変える</summary>
    public static int First() => 1 + 2;

    /// <summary>class の最初のテストの前に一度だけ走る hook が読む値</summary>
    public static int Gate() => 40 + 2;
}
