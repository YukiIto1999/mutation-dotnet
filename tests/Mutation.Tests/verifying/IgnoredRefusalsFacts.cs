using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class IgnoredInputsFacts
{
    /// <summary>入力でありうる無視対象は先頭の 10 件だけを挙げ、残りを件数で示すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Only_the_first_ten_unexplained_entries_are_listed()
    {
        var layout = Layout([.. Enumerable.Range(0, 12).Select(index => Path.Combine(Workspace, "..", "repo", $"d{index:D2}"))]);

        var failure = Read(Evaluated(1, Target, ("OutputPath", "bin/")), binlog => IgnoredInputs.Check(layout, binlog));

        await Assert.That(failure!.Detail).Contains("'d09'");
        await Assert.That(failure.Detail).DoesNotContain("'d10'");
        await Assert.That(failure.Detail).Contains("ほか 2 件");
    }

    /// <summary>同じ評価の開始が二度ある binlog は、生成先を確かめられない失敗として返すこと</summary>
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

    /// <summary>存在しない元の作業木を基点にし、指定の無視対象を持つ配置</summary>
    /// <param name="ignored">無視対象の絶対 path</param>
    /// <returns>配置</returns>
    private static ReferenceLayout Layout(string[] ignored)
    {
        var root = Path.GetFullPath(Path.Combine(Workspace, "..", "repo"));
        return new ReferenceLayout(Path.GetDirectoryName(Workspace)!, Workspace, Workspace, root, [root], [], [])
        {
            IgnoredPaths = [.. ignored.Select(Path.GetFullPath)],
        };
    }
}
