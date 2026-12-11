using Mutation.Infrastructure.Msbuild;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>実際の compile の記録と 後の増分 build で compile を省かれた project への照合の検査</summary>
public sealed partial class CompilerCapturesFacts
{
    /// <summary>評価も入力も成果物も変わらない project の 記録した csc 呼出しによる補完</summary>
    /// <returns>閉じた入力に対応する記録からの補完の検査</returns>
    [Test]
    public async Task An_unchanged_compile_is_recovered_from_its_record()
    {
        using var project = new CapturedProject();
        project.Save();

        var recovered = project.Recover();

        await Assert.That(recovered).IsNotNull();
        await Assert.That(recovered!.Arguments.SequenceEqual(project.Invocation.Arguments)).IsTrue();
        await Assert.That(recovered.OutputPath).IsEqualTo(project.Invocation.OutputPath);
    }

    /// <summary>大きさが同じで更新時刻が古い内容の変更でも 記録を使わないこと</summary>
    /// <remarks>増分 build が CoreCompile を省き 利用側も古いまま残る変更 時刻でなく内容で照合する根拠</remarks>
    /// <param name="input">内容を変える入力の名前</param>
    /// <returns>照合の不成立の検査</returns>
    [Test]
    [Arguments("source")]
    [Arguments("additional-file")]
    [Arguments("analyzer-config")]
    [Arguments("reference")]
    [Arguments("project")]
    [Arguments("import")]
    [Arguments("sdk-import")]
    [Arguments("assets")]
    [Arguments("compiler")]
    public async Task A_same_size_change_with_an_older_time_is_not_recovered(string input)
    {
        using var project = new CapturedProject();
        project.Save();

        project.ReplaceKeepingSizeWithOlderTime(input);

        await Assert.That(project.Recover()).IsNull();
    }

    /// <summary>記録の後に成果物が変わった project の補完の拒否</summary>
    /// <param name="output">内容を変える成果物の名前</param>
    /// <returns>記録した compile の成果物と対応しない状態の検査</returns>
    [Test]
    [Arguments("output")]
    [Arguments("reference-output")]
    [Arguments("runtime-output")]
    public async Task A_changed_output_is_not_recovered(string output)
    {
        using var project = new CapturedProject();
        project.Save();

        project.ReplaceKeepingSizeWithOlderTime(output);

        await Assert.That(project.Recover()).IsNull();
    }

    /// <summary>現在の評価が記録時の評価と違う project の補完の拒否</summary>
    /// <returns>property や item や global property の違いを入力の違いとして扱う検査</returns>
    [Test]
    public async Task A_different_evaluation_is_not_recovered()
    {
        using var project = new CapturedProject();
        project.Save();

        await Assert.That(project.Recover(project.Evaluation with { Fingerprint = "other evaluation" })).IsNull();
        await Assert.That(project.Recover(project.Evaluation with { TargetFramework = "net9.0" })).IsNull();
        await Assert.That(project.Recover(project.Evaluation with { Configuration = "Release" })).IsNull();
    }

    /// <summary>記録の無い project と 読めない記録と 版の違う記録の補完の拒否</summary>
    /// <returns>照合できない記録を再 build へ戻す検査</returns>
    [Test]
    public async Task Missing_unreadable_or_other_version_records_are_not_recovered()
    {
        using var project = new CapturedProject();
        await Assert.That(project.Recover()).IsNull();

        project.Save();
        var record = project.RecordFile();
        var text = await File.ReadAllTextAsync(record);
        await File.WriteAllTextAsync(record, text.Replace($"\"Version\":{CompilerCaptures.Version}", "\"Version\":0", StringComparison.Ordinal));
        await Assert.That(project.Recover()).IsNull();

        await File.WriteAllTextAsync(record, "{ not json");
        await Assert.That(project.Recover()).IsNull();
    }

    /// <summary>範囲が閉じていると示せない project の compile を記録しないこと</summary>
    /// <param name="reason">範囲を閉じない理由</param>
    /// <returns>閉包を確認できない project を再 build へ戻す検査</returns>
    [Test]
    [Arguments("using-task")]
    [Arguments("exec")]
    [Arguments("read-lines")]
    [Arguments("target-glob")]
    [Arguments("target-property")]
    [Arguments("target-file-selection")]
    [Arguments("build-event")]
    [Arguments("generator")]
    [Arguments("external-analyzer")]
    public async Task An_open_build_scope_is_never_recovered(string reason)
    {
        using var project = new CapturedProject();
        project.Open(reason);
        project.Save();

        await Assert.That(project.RecordCount()).IsEqualTo(0);
        await Assert.That(project.Recover()).IsNull();
    }

    /// <summary>範囲が開いた compile が 以前の記録を消すこと</summary>
    /// <returns>開いた範囲を閉じ直しても古い記録が使われないことの検査</returns>
    [Test]
    public async Task An_open_compile_removes_the_earlier_record()
    {
        using var project = new CapturedProject();
        project.Save();
        var original = await File.ReadAllTextAsync(project.PathOf("import"));
        project.Open("using-task");
        project.Save();
        await File.WriteAllTextAsync(project.PathOf("import"), original);

        await Assert.That(project.RecordCount()).IsEqualTo(0);
        await Assert.That(project.Recover()).IsNull();
    }

}
