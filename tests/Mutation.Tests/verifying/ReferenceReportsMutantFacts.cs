using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using TUnit.Core;
using static Mutation.Tests.ReferenceRecordSamples;

namespace Mutation.Tests;

/// <summary>
/// 検査器の拒否と assembly の差し替えの記録で使う JSON の形の検査
/// 利用者の script が読む欄の名前と値の固定
/// </summary>
public sealed class ReferenceReportsMutantFacts : IDisposable
{
    /// <summary>記録を書き出す一時 directory</summary>
    private readonly string output = Directory
        .CreateTempSubdirectory("reference-reports-")
        .FullName;

    /// <summary>compile の検査器による拒否の記録は変異の編集と診断を持つこと</summary>
    [Test]
    public async Task The_probe_record_holds_the_edit_and_the_diagnostic()
    {
        var path = new ReferenceReports().WriteProbe(output, SampleMutant, "CS0029");

        await Assert.That(path).IsEqualTo(Path.Combine(output, "reference", "probe.json"));
        await AssertJsonAsync(
            path,
            $$"""
            {
              "schema": "mutation-compiler-probe/1", {{MutantJson}},
              "documentSha256": "00", "sourceEdit": { "start": 40, "length": 5, "text": "a - b" },
              "verdict": { "status": "CompileError", "stage": "{{Mutation.Application.IReferenceBuilds.ProbeStage}}", "detail": "CS0029" }
            }
            """
        );
    }

    /// <summary>差し替えの記録は差し替えた assembly の内容の識別と配備された場所を持つこと</summary>
    [Test]
    public async Task The_swap_record_identifies_the_replaced_assemblies()
    {
        var assembly = Path.Combine(output, "Target.dll");
        await File.WriteAllTextAsync(assembly, "abc");

        var path = new ReferenceReports().WriteSwap(
            output,
            SampleMutant,
            [new CompiledAssembly(assembly, null, ["/out/Target.dll", "/out/plugins/Target.dll"])],
            new NativeTestRun(new NativeTestCompletion.Passed(), [], null, [], null, "", 1),
            new ReferenceVerdict.Survived(3)
        );

        await Assert.That(path).IsEqualTo(Path.Combine(output, "reference", "result.json"));
        await AssertJsonAsync(
            path,
            $$"""
            {
              "schema": "mutation-assembly-swap/2", {{MutantJson}},
              "assemblies": [ { "name": "Target.dll", "sha256": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "deployed": [ "/out/Target.dll", "/out/plugins/Target.dll" ] } ],
              "mutant": { "completion": "Passed", "command": [], "elapsedMs": 1, "results": [], "outputTail": "" },
              "verdict": { "status": "Survived", "passed": 3 }
            }
            """
        );
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(output, recursive: true);
}
