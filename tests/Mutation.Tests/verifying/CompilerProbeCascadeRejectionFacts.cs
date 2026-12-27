using TUnit.Core;

namespace Mutation.Tests;

/// <summary>テストの実行に届く利用側の csc の拒否だけを、検査器が編集の拒否とすることの検査</summary>
public sealed class CompilerProbeCascadeRejectionFacts
{
    /// <summary>対象の定数が元の値を超えれば compile できない、テスト出力に配備しない source</summary>
    private const string Undeployed =
        "public static class Undeployed { public const byte Rest = 10 - Rates.Limit; }";

    /// <summary>対象の compile が受け入れても、テストの実行に届く利用側の csc が拒む編集は、compile の失敗であること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_edit_a_dependent_rejects_is_an_error()
    {
        using var build = new RecordedFixture();

        var response = await build.ProbeAsync("Limit = 10", "Limit = 1000");

        await Assert
            .That(response.Errors!.Select(error => (error.Id, Path.GetFileName(error.Document))))
            .IsEquivalentTo([("CS0031", (string?)"Consumer.cs")]);
        await Assert.That(response.Scope).IsEqualTo("dependent");
        await Assert.That(response.Outputs).IsNull();
    }

    /// <summary>同じ build でもテストの実行に届かない csc の拒否は、編集を拒まないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_compile_the_tests_do_not_reach_does_not_reject_the_edit()
    {
        using var build = new RecordedFixture(("Unreached", Undeployed));

        var response = await build.ProbeAsync("Limit = 10", "Limit = 11");

        await Assert.That(response.Errors!).IsEmpty();
        await Assert.That(response.EmitFailure).IsNull();
        await Assert
            .That(
                response.Outputs!.Select(output =>
                    Path.GetFileNameWithoutExtension(output.Assembly)
                )
            )
            .IsEquivalentTo(["Subject", "Consumer"]);
    }

    /// <summary>出力を配備しなくても、テストの project が必要とする project の拒否は、通常の build に確かめさせること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_required_project_that_delivers_nothing_leaves_its_rejection_to_the_build()
    {
        using var build = new RecordedFixture(("Validator", Undeployed))
        {
            Required = ["Subject", "Consumer", "Validator", "Tests"],
        };

        var broken = await build.ProbeAsync("Limit = 10", "Limit = 11");
        var valid = await build.ProbeAsync("Limit = 10", "Limit = 9");

        await Assert.That(broken.Errors!).IsEmpty();
        await Assert.That(broken.Outputs).IsNull();
        await Assert.That(broken.EmitFailure).Contains("Validator.csproj").And.Contains("CS0031");
        await Assert.That(valid.EmitFailure).IsNull();
        await Assert
            .That(
                valid.Outputs!.Select(output => Path.GetFileNameWithoutExtension(output.Assembly))
            )
            .IsEquivalentTo(["Subject", "Consumer"]);
    }

    /// <summary>csc の記録が無い利用側があれば、その古い出力を読むかも知れない csc の拒否を、build の拒否としないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_rejection_behind_an_unrecorded_dependent_is_not_an_error()
    {
        using var build = new RecordedFixture { Unrecorded = "Legacy.vbproj" };

        var response = await build.ProbeAsync("Limit = 10", "Limit = 1000");

        await Assert.That(response.Errors!).IsEmpty();
        await Assert.That(response.Outputs).IsNull();
        await Assert.That(response.EmitFailure).Contains("Legacy.vbproj");
    }
}
