using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>
/// 判定を決める入力の閉包の同一性の検査
/// 変わった行を加えた全体の指紋の検査
/// </summary>
/// <remarks>
/// 一時 directory に置くのは csc の引数が指す実ファイルと test の出力と worker の実体
/// 読める入力の変化が同一性へ届くことと読めない入力が名指しされることの確認
/// 同一性は走行のたびに読み直すのでどの検査でも同じ process の中で変更の前後に同一性を求めて比較
/// </remarks>
public sealed partial class CompilationFingerprintFacts
{
    /// <summary>読める入力が不変なら同一性を示せて何度求めても同じこと</summary>
    [Test]
    public async Task Unchanged_inputs_give_the_same_identity()
    {
        using var project = new ClosureProject();

        var first = project.Compute().Verified();
        var second = project.Compute().Verified();

        await Assert.That(second).IsEqualTo(first);
    }

    /// <summary>判定へ届く入力のどれが変わっても閉包の同一性と全体の指紋が変わること</summary>
    /// <remarks>
    /// 対象のソース・他のソース・参照する assembly・generator・additional file・analyzer config・resource
    /// テスト assembly・テストの補助 file・テストの directory の下の補助 file
    /// </remarks>
    /// <param name="input">変える入力の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("source")]
    [Arguments("other-source")]
    [Arguments("reference")]
    [Arguments("analyzer")]
    [Arguments("additional-file")]
    [Arguments("analyzer-config")]
    [Arguments("resource")]
    [Arguments("test-assembly")]
    [Arguments("test-support-file")]
    [Arguments("test-nested-support-file")]
    [Arguments("worker-host")]
    [Arguments("worker-assembly")]
    [Arguments("worker-runtimeconfig")]
    [Arguments("worker-deps")]
    [Arguments("worker-dependency")]
    [Arguments("worker-added-file")]
    public async Task A_change_to_any_input_that_reaches_the_verdicts_changes_the_closure_identity(
        string input
    )
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();

        project.Change(input);
        var after = project.Compute().Verified();

        await Assert.That(after.Closure).IsNotEqualTo(before.Closure);
        await Assert.That(after.Fingerprint).IsNotEqualTo(before.Fingerprint);
    }

    /// <summary>worker の directory から file が消えると同一性が変わること</summary>
    /// <param name="input">消す入力の名前</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("worker-runtimeconfig")]
    [Arguments("worker-deps")]
    [Arguments("worker-dependency")]
    public async Task Removing_a_file_the_worker_is_deployed_with_changes_the_closure_identity(
        string input
    )
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();

        project.Remove(input);
        var after = project.Compute().Verified();

        await Assert.That(after.Closure).IsNotEqualTo(before.Closure);
        await Assert.That(after.Fingerprint).IsNotEqualTo(before.Fingerprint);
    }

    /// <summary>csc の引数の変化が閉包の同一性を変えること</summary>
    [Test]
    public async Task A_change_of_compiler_arguments_changes_the_closure_identity()
    {
        using var project = new ClosureProject();
        var baseline = project.Compute().Verified();

        var otherArguments = project.Compute(extraArgument: "/define:EXTRA").Verified();

        await Assert.That(otherArguments.Closure).IsNotEqualTo(baseline.Closure);
    }

    /// <summary>`TestResults` の名の directory に置かれた data のうち test が実行時に読むものが同一性に入ること</summary>
    /// <remarks>名前だけでは engine や test の実行体が書いた成果物とは言えず test の判定を決める入力である可能性</remarks>
    [Test]
    public async Task Runtime_data_under_a_directory_named_TestResults_is_part_of_the_identity()
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();

        project.Change("test-results-data");
        var after = project.Compute().Verified();

        await Assert.That(after.Closure).IsNotEqualTo(before.Closure);
        await Assert.That(after.Fingerprint).IsNotEqualTo(before.Fingerprint);
    }

    /// <summary>engine 自身が成果物を書く directory は test の directory の中にあっても同一性に入らないこと</summary>
    [Test]
    public async Task Only_the_directory_the_engine_owns_is_left_out_of_the_test_closure()
    {
        using var project = new ClosureProject(outputInsideTests: true);
        var before = project.Compute().Verified();

        project.WriteOwnedOutput();
        var afterOwnedOutput = project.Compute().Verified();

        await Assert.That(afterOwnedOutput).IsEqualTo(before);
    }

    /// <summary>engine 自身の directory と名前が前方一致するだけの別の directory は同一性に入ること</summary>
    [Test]
    public async Task A_neighbour_whose_name_only_starts_like_the_owned_directory_is_part_of_the_identity()
    {
        using var project = new ClosureProject(outputInsideTests: true);
        var before = project.Compute().Verified();

        project.WriteNeighbourOfOwnedDirectory();
        var after = project.Compute().Verified();

        await Assert.That(after.Closure).IsNotEqualTo(before.Closure);
    }

    /// <summary>除外する出力先がテスト assembly を含むときは不完全な閉包で前回の判定を再利用せずテスト assembly を理由に挙げること</summary>
    /// <param name="ancestor">テスト directory 自体ではなくその親を出力先にするか</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_output_directory_containing_the_test_assembly_disables_reuse(bool ancestor)
    {
        using var project = new ClosureProject();
        var output = ancestor
            ? Path.GetDirectoryName(project.TestOutputDirectory)!
            : project.TestOutputDirectory;

        await Assert
            .That(project.Compute(outputDirectory: output).UnverifiedPath())
            .IsEqualTo(project.PathOf("test-assembly"));
    }

    /// <summary>判定に届かない file の変化は同一性を変えないこと</summary>
    [Test]
    public async Task A_file_that_is_not_an_input_does_not_change_the_identity()
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();

        project.WriteUnrelatedFile();
        var after = project.Compute().Verified();

        await Assert.That(after).IsEqualTo(before);
    }

    /// <summary>test の出力に届かない test project の source の変化は同一性を変えないこと</summary>
    /// <remarks>
    /// test が実行するのは出力された assembly と実行時 data
    /// source が判定に届くのは出力へ届いたときだけ
    /// 判定に届く変更は test assembly の変化として検出
    /// 出力が同一のまま判定だけが変わる source の変化は出力の外の file や network を読む test に限られ閉包の範囲の外
    /// </remarks>
    [Test]
    public async Task A_test_project_source_that_does_not_reach_the_test_output_does_not_change_the_identity()
    {
        using var project = new ClosureProject();
        var before = project.Compute().Verified();

        project.WriteTestProjectSource();
        var after = project.Compute().Verified();

        await Assert.That(after).IsEqualTo(before);
    }

    /// <summary>変わった行の範囲は全体の指紋だけを変え閉包の同一性を変えないこと</summary>
    /// <remarks>変異ごとの継承は閉包の同一性を鍵にするので変わった行が違う走行の間でも入力が同じなら継承可能</remarks>
    [Test]
    public async Task Changed_line_ranges_change_the_fingerprint_but_not_the_closure_identity()
    {
        using var project = new ClosureProject();
        var plain = project.Compute().Verified();

        var narrowed = project
            .Compute(changes: project.Changes("source", new LineRange(3, 5)))
            .Verified();
        var moved = project
            .Compute(changes: project.Changes("source", new LineRange(3, 6)))
            .Verified();

        await Assert.That(narrowed.Closure).IsEqualTo(plain.Closure);
        await Assert.That(narrowed.Fingerprint).IsNotEqualTo(plain.Fingerprint);
        await Assert.That(moved.Closure).IsEqualTo(plain.Closure);
        await Assert.That(moved.Fingerprint).IsNotEqualTo(narrowed.Fingerprint);
    }

    /// <summary>対象のソースでない file の変わった行は全体の指紋も変えないこと</summary>
    [Test]
    public async Task Changed_lines_of_a_file_that_is_not_a_source_do_not_change_the_fingerprint()
    {
        using var project = new ClosureProject();
        var plain = project.Compute().Verified();

        var changed = project
            .Compute(changes: project.Changes("test-support-file", LineRange.WholeFile))
            .Verified();

        await Assert.That(changed).IsEqualTo(plain);
    }

    /// <summary>差分運用で選んだ候補の範囲は全体の指紋だけを変え閉包の同一性を変えないこと</summary>
    /// <remarks>
    /// 全体の指紋だけを変えるのは候補の範囲が違う走行の保存を全体の再構築に使わないため
    /// 変異ごとの継承は候補の範囲によらないこと
    /// </remarks>
    [Test]
    public async Task The_selected_scope_changes_the_fingerprint_but_not_the_closure_identity()
    {
        using var project = new ClosureProject();
        var none = project.Compute(selection: "no-impact\n").Verified();
        var full = project.Compute(selection: "full-production\n*").Verified();

        await Assert.That(full.Closure).IsEqualTo(none.Closure);
        await Assert.That(full.Fingerprint).IsNotEqualTo(none.Fingerprint);
    }

    /// <summary>読めない入力が一つでもあれば同一性を示せずその入力の path を返すこと</summary>
    /// <param name="input">
    /// 消す入力の名前
    /// test-directory はテスト assembly の directory 自体
    /// worker-directory は worker assembly の directory 自体
    /// </param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("source")]
    [Arguments("reference")]
    [Arguments("analyzer")]
    [Arguments("additional-file")]
    [Arguments("analyzer-config")]
    [Arguments("resource")]
    [Arguments("test-directory")]
    [Arguments("worker-host")]
    [Arguments("worker-assembly")]
    [Arguments("worker-directory")]
    public async Task An_input_that_cannot_be_read_gives_no_identity(string input)
    {
        using var project = new ClosureProject();
        var unverified = input switch
        {
            "test-directory" => project.TestOutputDirectory,
            "worker-directory" => project.PathOf("worker-assembly"),
            _ => project.PathOf(input),
        };
        await Assert.That(project.Compute().UnverifiedPath()).IsNull();

        project.Remove(input);

        await Assert.That(project.Compute().UnverifiedPath()).IsEqualTo(unverified);
    }
}
