using TUnit.Core;
using static Mutation.Tests.RecordedFixture;

namespace Mutation.Tests;

/// <summary>編集で出力が変わる全ての csc を、検査器が build と同じ出力で作り直すことの検査</summary>
/// <remarks>期待する出力は、編集した source から同じ引数で全てを compile し直した出力そのものにする</remarks>
public sealed class CompilerProbeCascadeFacts
{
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
}
