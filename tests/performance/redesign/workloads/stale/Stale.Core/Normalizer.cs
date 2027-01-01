namespace Stale.Core;

public static class Normalizer
{
    // v1: 恒等・v2 で正の値から 5 だけ引く処理(App の境界 mutant の検出可否の変化)
    public static int Normalize(int x) => x;
}
