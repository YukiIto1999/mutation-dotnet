using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>一つの単体編集が通常の build で拒否されるかの結論</summary>
internal abstract record AdmissionVerdict
{
    private AdmissionVerdict()
    {
    }

    /// <summary>build を失敗させる診断が現れない</summary>
    internal sealed record Admitted : AdmissionVerdict;

    /// <summary>build を失敗させる診断が現れる</summary>
    /// <param name="Diagnostic">build を失敗させる最初の診断</param>
    internal sealed record Rejected(Diagnostic Diagnostic) : AdmissionVerdict;

    /// <summary>csc と同じ診断を言えず、決められない</summary>
    /// <param name="Reason">決められない理由</param>
    internal sealed record Undecided(string Reason) : AdmissionVerdict;
}

/// <summary>一つの単体編集の結論。拒否を確定に使う呼び出し側のための、決められない場合を拒否と分けた検査</summary>
internal sealed partial class SourceAdmission
{
    /// <summary>一か所を置き換えた文書の結論</summary>
    /// <remarks>候補の振り分けと同じ範囲の検査で、元の compilation が build を失敗させる診断を出すか、analyzer が例外を出せば決めない</remarks>
    /// <param name="original">元の文書</param>
    /// <param name="edited">一か所を置き換えた文書</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>結論</returns>
    internal async Task<AdmissionVerdict> JudgeAsync(SyntaxTree original, SyntaxTree edited, CancellationToken cancellation)
    {
        if (Failed)
        {
            return Unreliable();
        }

        if (generatorInputs?.RequiresSource(original, edited, cancellation) == true)
        {
            return new AdmissionVerdict.Undecided("編集が source generator の出力を変える");
        }

        var (reached, baseline) = Start(cancellation);
        var rejection = await RejectionAsync(original, edited, await reached.ConfigureAwait(false), cancellation).ConfigureAwait(false);
        return await Conclude(rejection, baseline).ConfigureAwait(false);
    }

    /// <summary>編集を当てた compilation 全体に、build を失敗させ得る全ての analyzer と抑止器をかけた結論</summary>
    /// <remarks>generator の出力が変わる編集など、範囲を絞れない編集に使う</remarks>
    /// <param name="compilation">編集を当て、generator をかけ直した compilation</param>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>結論</returns>
    internal async Task<AdmissionVerdict> JudgeWholeAsync(CSharpCompilation compilation, CancellationToken cancellation)
    {
        if (Failed)
        {
            return Unreliable();
        }

        var (reached, baseline) = Start(cancellation);
        var rejection = await RejectionAsync(compilation, (await reached.ConfigureAwait(false)).Checked, cancellation).ConfigureAwait(false);
        return await Conclude(rejection, baseline).ConfigureAwait(false);
    }

    /// <summary>元の compilation の結論</summary>
    /// <remarks>元の compilation が build を通らなければ、どの編集の拒否も言えない</remarks>
    /// <param name="cancellation">取り消しの要求</param>
    /// <returns>結論</returns>
    internal async Task<AdmissionVerdict> JudgeOriginalAsync(CancellationToken cancellation)
    {
        if (Failed)
        {
            return Unreliable();
        }

        var (reached, baseline) = Start(cancellation);
        if (!await baseline.ConfigureAwait(false))
        {
            return new AdmissionVerdict.Admitted();
        }

        return !Failed && await RejectionAsync(ordinary, (await reached.ConfigureAwait(false)).Checked, cancellation).ConfigureAwait(false) is { Id: not ("AD0001" or "AD0002") } rejection
            ? new AdmissionVerdict.Rejected(rejection)
            : Unreliable();
    }

    /// <summary>検査の結果と元版の検査からの結論</summary>
    private async Task<AdmissionVerdict> Conclude(Diagnostic? rejection, Task<bool> baseline)
    {
        var originalRejected = await baseline.ConfigureAwait(false);
        if (Failed || rejection?.Id is "AD0001" or "AD0002")
        {
            return Unreliable();
        }

        if (originalRejected)
        {
            return new AdmissionVerdict.Undecided("元の compilation が build を失敗させる診断を出す");
        }

        return rejection is null ? new AdmissionVerdict.Admitted() : new AdmissionVerdict.Rejected(rejection);
    }

    /// <summary>読み込みか analyzer の実行の失敗による、決められない結論</summary>
    private AdmissionVerdict.Undecided Unreliable() =>
        new(needsSdk ? "analyzer を csc と同じに読み込めない" : "analyzer が例外を出した");
}
