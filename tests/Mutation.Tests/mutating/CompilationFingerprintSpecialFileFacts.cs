using Mutation.Domain;
using Mutation.Infrastructure;
using TypeModeling.Domain;

namespace Mutation.Tests;

public sealed partial class CompilationFingerprintFacts
{
    /// <summary>実行の directory の中にあるだけで内容を持たない socket・名前付き pipe・指す先の無い link は同一性を失わせず現れたことだけを同一性に反映すること</summary>
    /// <remarks>
    /// テストが閉じなかった socket はテスト終了後も directory に残存
    /// そのために同一性を示せなくなると消すまでどの走行でも判定の再利用は不可
    /// </remarks>
    /// <param name="kind">置くものの種類(absent は指す先の無い link)</param>
    /// <param name="beside">置く directory にある入力の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [MatrixDataSource]
    public async Task An_entry_without_content_beside_the_deployed_files_keeps_the_identity(
        [Matrix("socket", "fifo", "absent")] string kind,
        [Matrix("test-assembly", "worker-assembly")] string beside
    )
    {
        if (!StatXStamps.Available)
        {
            return;
        }

        using var project = new ClosureProject();
        var before = project.Compute().Verified();
        using var entry = SpecialFiles.Create(
            kind,
            Path.Combine(Path.GetDirectoryName(project.PathOf(beside))!, "left")
        );

        var after = (await Bounded(() => project.Compute())).Verified();
        var repeated = (await Bounded(() => project.Compute())).Verified();

        await Assert.That(after).IsNotEqualTo(before);
        await Assert.That(repeated).IsEqualTo(after);
    }

    /// <summary>compile の入力が内容を持たないものに置き換わっていれば読もうとして止まらずその入力を返すこと</summary>
    /// <param name="kind">置き換えたものの種類(absent は指す先の無い link)</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("socket")]
    [Arguments("fifo")]
    [Arguments("absent")]
    public async Task A_compile_input_without_content_is_the_unverified_input(string kind)
    {
        if (!StatXStamps.Available)
        {
            return;
        }

        using var project = new ClosureProject();
        project.Remove("source");
        using var entry = SpecialFiles.Create(kind, project.PathOf("source"));

        var identity = await Bounded(() => project.Compute());

        await Assert.That(identity.UnverifiedPath()).IsEqualTo(project.PathOf("source"));
    }

    /// <summary>テストの directory 内の file に内容があるのに読めない場合は記述に種類だけを残さず確かめられない入力として返すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_deployed_file_that_cannot_be_read_is_the_unverified_input()
    {
        using var project = new ClosureProject();
        var unreadable = project.PathOf("test-support-file");

        var closure = InputClosure.TestClosure(
            project.PathOf("test-assembly"),
            Path.Combine(project.TestOutputDirectory, "engine-output"),
            path =>
                path == unreadable
                    ? Result.Failed(new UnverifiedInput(path, "読めない"))
                    : InputClosure.HashOf(path)
        );

        await Assert.That(closure.UnverifiedPath()).IsEqualTo(unreadable);
    }

    /// <summary>名前付き pipe の書き手を待って止まる誤りを検査の停止でなく失敗にする実行</summary>
    /// <param name="compute">同一性の計算</param>
    /// <returns>計算の結果</returns>
    private static Task<Result<ReuseIdentity, UnverifiedInput>> Bounded(
        Func<Result<ReuseIdentity, UnverifiedInput>> compute
    ) => Task.Run(compute).WaitAsync(TimeSpan.FromSeconds(30));
}
