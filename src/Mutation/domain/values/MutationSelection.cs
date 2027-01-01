using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mutation.Domain;

/// <summary>変異対象の選別の入力</summary>
/// <param name="MutatePatterns">
/// 変異対象に含めるファイルの glob
/// 先頭 `!` は除外
/// 空なら全ファイル
/// </param>
/// <param name="SinceRef">差分運用の基点になる git の参照(使わないなら不在)</param>
/// <param name="ChangedLinesOnly">変更行に重なる変異だけを生成するか</param>
/// <param name="IgnoredOperators">除外する変異演算子の名前の列</param>
/// <param name="IgnoredMethods">その呼び出しの中を変異させない method 名の列</param>
public sealed record MutationSelection(
    IReadOnlyList<string> MutatePatterns,
    string? SinceRef,
    bool ChangedLinesOnly,
    IReadOnlyList<string> IgnoredOperators,
    IReadOnlyList<string> IgnoredMethods
)
{
    /// <summary>明示的に選んだ演算子の名前の列</summary>
    /// <remarks>未指定時は既定の演算子集合</remarks>
    public IReadOnlyList<string>? Operators { get; init; }

    /// <summary>生成する変異の集合を絞る指定(file・演算子・除外する method)を区別する鍵(どれも指定しなければ不在)</summary>
    /// <remarks>
    /// 指定ごとに保存と変異 assembly を分けて置き指定を切り替えても互いの再利用を消さないために使う鍵
    /// glob は先頭 `!` の除外が順に効くので並びを維持
    /// 演算子と method の名前は集合として並べ替え
    /// </remarks>
    public string? GenerationKey
    {
        get
        {
            if (
                MutatePatterns.Count == 0
                && IgnoredOperators.Count == 0
                && IgnoredMethods.Count == 0
                && Operators is null
            )
            {
                return null;
            }

            var operators = Operators is null ? null : Canonical(Operators);
            var canonical = JsonSerializer.Serialize(
                new[]
                {
                    MutatePatterns,
                    Canonical(IgnoredOperators),
                    Canonical(IgnoredMethods),
                    operators,
                }
            );
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[
                ..16
            ];
        }
    }

    private static string[] Canonical(IReadOnlyList<string> names) =>
        [.. names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
