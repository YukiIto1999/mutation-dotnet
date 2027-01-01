using Mutation.Domain;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>同じ名前の変異 assembly が起動時の指示を自分の宛先のものだけで受ける検査</summary>
public sealed class SchemataCompilerAddressFacts
{
    /// <summary>同じ対象から作った同じ名前の変異 assembly でも起動時の指示のうち自分の宛先のものだけに従うことの検査</summary>
    /// <returns>二度のコンパイルの成果物が指示を受け入れたかの検査</returns>
    [Test]
    [NotInParallel]
    public async Task Each_compilation_answers_only_to_its_own_address()
    {
        var directory = Directory.CreateTempSubdirectory("schemata-address");
        try
        {
            var target = SchemataCompilerFacts.Target(
                "public static class Number { public static int Value() => 7; }",
                directory.FullName
            );
            var addressed = await CompiledAsync(
                target,
                Path.Combine(directory.FullName, "addressed")
            );
            var namesake = await CompiledAsync(
                target,
                Path.Combine(directory.FullName, "namesake")
            );

            var instructed = new List<string>();
            StartupSwitch.Under(
                addressed.Address,
                "0",
                () =>
                    instructed.AddRange(
                        new[] { addressed.Assembly, namesake.Assembly }.Select(assembly =>
                            StartupSwitch.Ask<string>(assembly, "Instructed")
                        )
                    )
            );

            await Assert
                .That(namesake.Assembly.GetName().Name)
                .IsEqualTo(addressed.Assembly.GetName().Name);
            await Assert
                .That(instructed)
                .IsEquivalentTo(["0", ""], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        static async Task<(System.Reflection.Assembly Assembly, string Address)> CompiledAsync(
            LoadedTarget target,
            string output
        )
        {
            var outcome = await SchemataCompiler.CompileAsync(
                target,
                output,
                MutationPolicy.Everything
            );
            await Assert.That(outcome.IsFailed(out _, out var artifact)).IsFalse();
            return (
                System.Reflection.Assembly.Load(
                    await File.ReadAllBytesAsync(artifact!.Assembly!.Path)
                ),
                artifact.Assembly.SwitchAddress
            );
        }
    }
}
