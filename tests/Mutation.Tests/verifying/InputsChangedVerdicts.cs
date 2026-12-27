using Mutation.Domain;

namespace Mutation.Tests;

/// <summary>入力の置き換わりを理由に未判定となった変異の、走行の結果からの抜き出し</summary>
internal static class InputsChangedVerdicts
{
    /// <summary>入力の置き換わりを理由に未判定となった変異の連番と、置き換わった file</summary>
    internal static (int Id, string Paths)[] Replaced(TargetResult result) =>
        [
            .. result
                .Verdicts.Where(pair =>
                    pair.Value is MutantVerdict.Unjudged { Cause: UnjudgedCause.InputsChanged }
                )
                .Select(pair =>
                    (
                        pair.Key.Value,
                        string.Join(
                            ",",
                            (
                                (UnjudgedCause.InputsChanged)
                                    ((MutantVerdict.Unjudged)pair.Value).Cause
                            ).Paths
                        )
                    )
                ),
        ];
}
