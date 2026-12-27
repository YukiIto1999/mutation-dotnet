using Microsoft.CodeAnalysis;
using Mutation.Infrastructure;
using TUnit.Core;

namespace Mutation.Tests;

public sealed partial class CompilationFingerprintFacts
{
    /// <summary>worker の host 実行体か worker assembly を相対 path で示すと、起動する実体を確かめられないので同一性を示せず、その path を返すこと</summary>
    /// <param name="relativeHost">host 実行体を相対 path で示すか</param>
    /// <param name="relativeAssembly">worker assembly を相対 path で示すか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task A_worker_named_by_a_relative_path_gives_no_identity(
        bool relativeHost,
        bool relativeAssembly
    )
    {
        using var project = new ClosureProject();

        var worker = project.Worker(relativeHost, relativeAssembly);

        await Assert.That(project.Compute().UnverifiedPath()).IsNull();
        await Assert
            .That(project.Compute(worker: worker).UnverifiedPath())
            .IsEqualTo(relativeHost ? worker.ExecutablePath : worker.DllPath);
    }

    /// <summary>走行共通の記述が、engine と compiler の assembly を内容 hash とともに含むこと</summary>
    /// <param name="assembly">engine 側の assembly の型</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments(typeof(CompilationFingerprint))]
    [Arguments(typeof(SyntaxTree))]
    public async Task The_toolchain_description_holds_the_content_of_the_engine_assemblies(
        Type assembly
    )
    {
        using var project = new ClosureProject();

        var description = InputClosure.DescribeToolchain(project.Worker()).Verified();

        await Assert
            .That(description)
            .Contains(
                InputClosure.Describe([assembly.Assembly.Location], InputClosure.HashOf).Verified()
            );
    }

    /// <summary>csc が埋め込む file の内容の変化が、閉包の同一性を変えること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_change_to_an_embedded_file_changes_the_closure_identity()
    {
        using var project = new ClosureProject();
        var embed = $"/embed:{project.PathOf("embedded")}";
        var before = project.Compute(extraArgument: embed).Verified();

        project.Change("embedded");
        var after = project.Compute(extraArgument: embed).Verified();

        await Assert.That(after.Closure).IsNotEqualTo(before.Closure);
    }
}
