using Mutation.Protocol;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>編集で出力が変わる全ての csc を、検査器が build と同じ出力で作り直すことの検査</summary>
/// <remarks>
/// 記録された build は、対象の Subject、それを参照する Consumer、両方を参照する Tests の三つの compile である。
/// 期待する出力は、編集した source から同じ引数で全てを compile し直した出力そのものにする
/// </remarks>
public sealed partial class CompilerProbeCascadeFacts
{
    /// <summary>対象の source</summary>
    private const string Subject = """
        public static class Rates
        {
            public const int Limit = 10;

            public static int Price(int amount, int rate = 2) => amount * rate;
        }
        """;

    /// <summary>対象の既定値と定数を、compile のときに自分の assembly へ写す利用側の source</summary>
    private const string Consumer = """
        public static class Shop
        {
            public static int Total(int amount) => Rates.Price(amount);

            public const byte Cap = Rates.Limit;
        }
        """;

    /// <summary>対象を参照するが、対象の定数も既定値も写さないテストの source</summary>
    private const string Tests =
        "public static class ShopTests { public static bool Sells() => Shop.Total(1) == Rates.Price(1, 2); }";

    /// <summary>対象の定数が元の値を超えれば compile できない、テスト出力に配備しない source</summary>
    private const string Undeployed =
        "public static class Undeployed { public const byte Rest = 10 - Rates.Limit; }";

    /// <summary>method の本体の編集は対象だけを作り直し、既定値の編集は、それを写した利用側も build と同じ出力で作り直すこと</summary>
    /// <param name="find">置き換える text</param>
    /// <param name="replacement">挿入する text</param>
    /// <param name="changed">編集後の build で出力が変わる assembly</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("amount * rate", "amount / rate", new[] { "Subject" })]
    [Arguments("rate = 2", "rate = 3", new[] { "Subject", "Consumer" })]
    public async Task Every_assembly_the_edit_changes_is_rebuilt_as_the_build_would(
        string find,
        string replacement,
        string[] changed
    )
    {
        using var build = new RecordedFixture();

        var response = await build.ProbeAsync(find, replacement);

        await Assert.That(response.EmitFailure).IsNull();
        await Assert.That(response.Errors!).IsEmpty();
        await Assert
            .That(
                response.Outputs!.Select(output =>
                    Path.GetFileNameWithoutExtension(output.Assembly)
                )
            )
            .IsEquivalentTo(changed);
        await Assert
            .That(response.Outputs!.SelectMany(output => output.Deployed))
            .IsEquivalentTo(changed.Select(build.Deployed));
        var written = response.Outputs!.ToDictionary(
            output => Path.GetFileNameWithoutExtension(output.Assembly),
            output => File.ReadAllBytes(output.Assembly)
        );
        foreach (var (name, rebuilt) in build.Rebuild(find, replacement))
        {
            var expected = written.TryGetValue(name, out var bytes)
                ? bytes
                : await File.ReadAllBytesAsync(build.Deployed(name));
            await Assert.That(rebuilt.AsSpan().SequenceEqual(expected)).IsTrue().Because(name);
        }
    }

    /// <summary>対象が参照する csc も同じ文書を source に持てば、変わった参照の上で対象を判定し、両方を作り直すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_compile_below_the_target_that_owns_the_document_is_rebuilt_first()
    {
        using var build = new RecordedFixture { Target = "Consumer" };
        build.Share(
            "internal static class Tax { internal const int Rate = 10; }",
            "Subject",
            "Consumer"
        );
        build.Write(
            "Subject",
            Subject.Replace("Limit = 10", "Limit = Tax.Rate", StringComparison.Ordinal)
        );

        var accepted = await build.ProbeAsync("Rate = 10", "Rate = 11", "Shared.cs");
        var rejected = await build.ProbeAsync("Rate = 10", "Rate = 1000", "Shared.cs");

        await Assert
            .That(rejected.Errors!.Select(error => (error.Id, Path.GetFileName(error.Document))))
            .IsEquivalentTo([("CS0031", (string?)"Consumer.cs")]);
        await Assert.That(accepted.EmitFailure).IsNull();
        await Assert
            .That(
                accepted.Outputs!.Select(output =>
                    Path.GetFileNameWithoutExtension(output.Assembly)
                )
            )
            .IsEquivalentTo(
                ["Consumer", "Subject"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
        var rebuilt = build
            .Rebuild("Rate = 10", "Rate = 11", "Shared.cs")
            .ToDictionary(pair => pair.Name, pair => pair.Assembly);
        foreach (var assembly in accepted.Outputs!.Select(output => output.Assembly))
        {
            var name = Path.GetFileNameWithoutExtension(assembly);
            await Assert
                .That(
                    (await File.ReadAllBytesAsync(assembly)).AsSpan().SequenceEqual(rebuilt[name])
                )
                .IsTrue()
                .Because(name);
        }
    }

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

    /// <summary>対象と利用側の両方が source に持つ文書の編集は、本体の中でも両方を作り直すこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task An_edit_to_a_shared_document_rebuilds_every_compile_that_owns_it()
    {
        using var build = new RecordedFixture();
        build.Share(
            "internal static class Tax { internal static int Of(int amount) => amount + 1; }",
            "Subject",
            "Consumer"
        );

        var response = await build.ProbeAsync("amount + 1", "amount - 1", "Shared.cs");

        await Assert.That(response.EmitFailure).IsNull();
        await Assert
            .That(
                response.Outputs!.Select(output =>
                    Path.GetFileNameWithoutExtension(output.Assembly)
                )
            )
            .IsEquivalentTo(["Subject", "Consumer"]);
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
