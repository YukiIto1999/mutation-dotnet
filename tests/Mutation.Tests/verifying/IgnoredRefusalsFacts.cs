using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class IgnoredInputsFacts
{
    /// <summary>入力でありうる無視対象は先頭の 10 件だけを挙げ 10 件を超えた分だけを件数で示すこと</summary>
    /// <param name="count">入力でありうる無視対象の数</param>
    /// <param name="rest">挙げた 10 件の後に続く件数の表示(超えなければ空)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(12, " ほか 2 件")]
    [Arguments(10, "")]
    public async Task Only_the_first_ten_unexplained_entries_are_listed(int count, string rest)
    {
        var layout = Layout([
            .. Enumerable
                .Range(0, count)
                .Select(index => Path.Combine(Workspace, "..", "repo", $"d{index:D2}")),
        ]);

        var failure = Read(
            Evaluated(1, Target, ("OutputPath", "bin/")),
            binlog => IgnoredInputs.Check(layout, binlog)
        );

        await Assert.That(failure!.Stage).IsEqualTo("inputs");
        await Assert.That(failure.Detail).Contains($"'d09'{rest} は");
        await Assert.That(failure.Detail).DoesNotContain("'d10'");
    }

    /// <summary>無視対象が無ければ binlog を読まずに通し無視対象の directory の中に directory があるときは外側だけを挙げること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_outermost_ignored_entries_are_checked_and_none_needs_no_binlog()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.binlog");
        var data = Path.Combine(Workspace, "..", "repo", "data");
        var layout = Layout([data, Path.Combine(data, "inner")]);

        var failure = Read(
            Evaluated(1, Target, ("OutputPath", "bin/")),
            binlog => IgnoredInputs.Check(layout, binlog)
        );

        await Assert.That(IgnoredInputs.Check(Layout([]), missing)).IsNull();
        await Assert.That(failure!.Detail).Contains("'data'");
        await Assert.That(failure.Detail).DoesNotContain("inner");
    }

    /// <summary>同じ評価の開始が二度ある binlog は生成先を確かめられない失敗として返すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_repeated_evaluation_start_fails_the_check()
    {
        var layout = Layout([Path.Combine(Workspace, "..", "repo", "data")]);

        var failure = Read(
            [Started(1, Target), .. Evaluated(1, Target, ("OutputPath", "bin/"))],
            binlog => IgnoredInputs.Check(layout, binlog)
        );

        await Assert.That(failure!.Stage).IsEqualTo("inputs");
        await Assert.That(failure.Detail).Contains("評価 1 の開始");
    }

    /// <summary>存在しない元の作業木を基点にして指定の無視対象を持つ配置</summary>
    /// <param name="ignored">無視対象の絶対 path</param>
    /// <returns>配置</returns>
    private static ReferenceLayout Layout(string[] ignored)
    {
        var root = Path.GetFullPath(Path.Combine(Workspace, "..", "repo"));
        return new ReferenceLayout(
            Path.GetDirectoryName(Workspace)!,
            Workspace,
            Workspace,
            root,
            [root],
            [],
            []
        )
        {
            IgnoredPaths = [.. ignored.Select(Path.GetFullPath)],
        };
    }
}
