namespace FixtureState.Target;

/// <summary>共有 fixture の走行で到達を照合する計算</summary>
public static class Arithmetic
{
    /// <summary>実行しても加減の等価変異を検出しない計算</summary>
    public static int Identity(int value) => value + 0;

    /// <summary>共有 fixture から到達しない計算</summary>
    public static int Untested(int value) => value + 1;
}
