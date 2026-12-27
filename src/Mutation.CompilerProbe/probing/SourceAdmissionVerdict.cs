using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>一つの単体編集が通常の build で拒否されるかの結論</summary>
internal abstract record AdmissionVerdict
{
    private AdmissionVerdict() { }

    /// <summary>build を失敗させる診断が現れない</summary>
    internal sealed record Admitted : AdmissionVerdict;

    /// <summary>build を失敗させる診断が現れる</summary>
    /// <param name="Diagnostic">build を失敗させる最初の診断</param>
    internal sealed record Rejected(Diagnostic Diagnostic) : AdmissionVerdict;

    /// <summary>csc と同じ診断を言えず、決められない</summary>
    /// <param name="Reason">決められない理由</param>
    internal sealed record Undecided(string Reason) : AdmissionVerdict;
}

/// <summary>拒否を確定に使う検査器のための、決められない場合を拒否と分けた結論</summary>
/// <remarks>
/// 元の compilation が build を失敗させる診断を出せば、編集で現れる診断を拒否と言えない。
/// 検査器は元の compilation を <see cref="JudgeWholeAsync"/> で受け入れたときに限って編集を調べる
/// </remarks>
internal sealed partial class SourceAdmission
{
    /// <summary>一か所を置き換えた文書の、編集の及ぶ範囲を調べた結論</summary>
    /// <remarks>generator の出力が元と同じことは呼び出し側が確かめる</remarks>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>結論</returns>
    internal async Task<AdmissionVerdict> JudgeAsync(
        SyntaxTree original,
        SyntaxTree edited,
        CancellationToken cancellation
    ) =>
        Failed
            ? Unreliable()
            : Concluded(
                await RejectionAsync(
                        original,
                        edited,
                        await ReachAsync(cancellation).ConfigureAwait(false),
                        cancellation
                    )
                    .ConfigureAwait(false)
            );

    /// <summary>compilation 全体に、build を失敗させ得る全ての analyzer と抑止器をかけた結論</summary>
    /// <remarks>元の compilation と、generator の出力が変わる編集など範囲を絞れない編集に使う</remarks>
    /// <param name="compilation">generator をかけ終えた compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>結論</returns>
    internal async Task<AdmissionVerdict> JudgeWholeAsync(
        CSharpCompilation compilation,
        CancellationToken cancellation
    ) =>
        Failed
            ? Unreliable()
            : Concluded(
                await RejectionAsync(
                        compilation,
                        (await ReachAsync(cancellation).ConfigureAwait(false)).Checked,
                        cancellation
                    )
                    .ConfigureAwait(false)
            );

    /// <summary>検査で見つけた診断からの結論。analyzer の例外は csc の結論を言えなくする</summary>
    private AdmissionVerdict Concluded(Diagnostic? rejection)
    {
        if (Failed || rejection?.Id is "AD0001" or "AD0002")
        {
            return Unreliable();
        }

        return rejection is null
            ? new AdmissionVerdict.Admitted()
            : new AdmissionVerdict.Rejected(rejection);
    }

    /// <summary>読み込みか analyzer の実行の失敗による、決められない結論</summary>
    private AdmissionVerdict.Undecided Unreliable() =>
        new(unloaded ? "analyzer を csc と同じに読み込めない" : "analyzer が例外を出した");
}
