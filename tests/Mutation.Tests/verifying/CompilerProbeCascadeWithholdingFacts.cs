using TUnit.Core;
using static Mutation.Tests.RecordedFixture;

namespace Mutation.Tests;

/// <summary>検査器が作り直せない利用側に編集が及ぶとき、出力を返さず build に任せることの検査</summary>
public sealed class CompilerProbeCascadeWithholdingFacts
{
    /// <summary>参照 assembly でなく実行時の assembly を参照する csc は、private な宣言の変化でも作り直し、本体の変化では作り直さないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_consumer_of_the_implementation_follows_private_declarations()
    {
        using var build = new RecordedFixture { DependentObstacle = "weaver" };
        build.Write(
            "Subject",
            Subject.Replace(
                "public const int Limit = 10;",
                "public const int Limit = 10; private const int Hidden = 1;",
                StringComparison.Ordinal
            )
        );

        var hidden = await build.ProbeAsync("Hidden = 1", "Hidden = 2");
        build.LinkImplementation("Consumer");
        var seen = await build.ProbeAsync("Hidden = 1", "Hidden = 2");
        var body = await build.ProbeAsync("amount * rate", "amount / rate");

        await Assert.That(hidden.EmitFailure).IsNull();
        await Assert.That(seen.EmitFailure).Contains("weaver");
        await Assert.That(body.EmitFailure).IsNull();
    }

    /// <summary>編集した文書を additional file としても読む csc があれば、判定も出力も build に任せること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_document_read_as_an_additional_file_is_left_to_the_build()
    {
        using var build = new RecordedFixture();
        build.Extend("Consumer", $"/additionalfile:{build.SubjectSource}");

        var dependent = await build.ProbeAsync("amount * rate", "amount / rate");
        build.Extend("Subject", $"/additionalfile:{build.SubjectSource}");
        var target = await build.ProbeAsync("amount * rate", "amount / rate");

        await Assert.That(dependent.Outputs).IsNull();
        await Assert.That(dependent.EmitFailure).Contains("Consumer.csproj");
        await Assert.That(target.Errors).IsNull();
        await Assert.That(target.Failure).IsNotNull();
    }

    /// <summary>利用側を作り直せない編集は、受け入れを認めても出力を返さず、利用側に及ばない編集は出力を返すこと</summary>
    /// <param name="gap">作り直しを妨げる事情</param>
    /// <param name="reason">出力を返さない理由に含む text</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("weaver", "weaver")]
    [Arguments("unrecorded project", "Middle.fsproj")]
    [Arguments("deployment", "Consumer.dll")]
    [Arguments("unrecorded assembly", "Legacy.dll")]
    public async Task An_edit_reaching_a_dependent_that_cannot_be_rebuilt_writes_nothing(
        string gap,
        string reason
    )
    {
        using var build = new RecordedFixture();
        switch (gap)
        {
            case "weaver":
                build.DependentObstacle = reason;
                break;
            case "unrecorded project":
                build.Unrecorded = reason;
                break;
            case "unrecorded assembly":
                build.DeployUnrecorded("Legacy");
                break;
            default:
                await File.AppendAllTextAsync(
                    build.Deployed("Consumer"),
                    "rewritten after the build"
                );
                break;
        }

        var reaching = await build.ProbeAsync("rate = 2", "rate = 3");
        var contained = await build.ProbeAsync("amount * rate", "amount / rate");

        await Assert.That(reaching.Errors!).IsEmpty();
        await Assert.That(reaching.Outputs).IsNull();
        await Assert.That(reaching.EmitFailure).Contains(reason);
        await Assert
            .That(
                contained.Outputs!.Select(output =>
                    Path.GetFileNameWithoutExtension(output.Assembly)
                )
            )
            .IsEquivalentTo(["Subject"]);
    }

    /// <summary>利用側が対象の assembly を参照でない入力として読むなら、同じ file を参照していても、本体の編集で出力を返さないこと</summary>
    /// <param name="implementation">利用側が参照する file も対象の実行時の assembly か</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_assembly_read_as_a_resource_writes_nothing(bool implementation)
    {
        using var build = new RecordedFixture();
        build.Extend("Consumer", $"/resource:{build.Output("Subject")}");
        if (implementation)
        {
            build.LinkImplementation("Consumer");
        }

        var response = await build.ProbeAsync("amount * rate", "amount / rate");

        await Assert.That(response.Errors!).IsEmpty();
        await Assert.That(response.Outputs).IsNull();
        await Assert.That(response.EmitFailure).Contains("参照でない入力");
    }
}
