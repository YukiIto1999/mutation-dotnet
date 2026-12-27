using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Mutation.Infrastructure.Roslyn;

/// <summary>単体編集で generator の出力が変わるなら、元版の生成コードを持つ切替 DLL にその編集を載せない</summary>
internal sealed class EditedGeneratorInputs
{
    private readonly CSharpCompilation inputs;
    private readonly GeneratorDriver baseline;
    private readonly ImmutableArray<SyntaxTree> generated;
    private readonly bool matchesOriginal;

    internal EditedGeneratorInputs(
        CSharpCompilation ordinary,
        LoadedTarget target,
        ImmutableArray<ISourceGenerator> generators,
        ImmutableArray<AdditionalText> files,
        AnalyzerConfigOptionsProvider? config,
        CancellationToken cancellation
    )
    {
        generated = ordinary.SyntaxTrees.Except(target.SourceTrees).ToImmutableArray();
        inputs = ordinary.RemoveSyntaxTrees(generated);
        baseline = CSharpGeneratorDriver
            .Create(generators, files, target.ParseOptions, config)
            .RunGenerators(inputs, cancellation);
        var run = baseline.GetRunResult();
        matchesOriginal = Matches(run, cancellation);
        if (matchesOriginal)
            generated = run.GeneratedTrees;
    }

    internal bool RequiresSource(
        SyntaxTree original,
        SyntaxTree edited,
        CancellationToken cancellation
    ) =>
        !matchesOriginal
        || !Matches(
            baseline
                .RunGenerators(inputs.ReplaceSyntaxTree(original, edited), cancellation)
                .GetRunResult(),
            cancellation
        );

    private bool Matches(GeneratorDriverRunResult run, CancellationToken cancellation)
    {
        if (
            run.GeneratedTrees.Length != generated.Length
            || !run.Diagnostics.IsEmpty
            || run.Results.Any(result => result.Exception is not null)
        )
            return false;
        for (var i = 0; i < generated.Length; i++)
        {
            var actual = run.GeneratedTrees[i];
            var expected = generated[i];
            if (ReferenceEquals(actual, expected))
                continue;
            if (
                actual.FilePath != expected.FilePath
                || !actual.Options.Equals(expected.Options)
                || !actual.GetText(cancellation).ContentEquals(expected.GetText(cancellation))
            )
                return false;
        }
        return true;
    }
}
