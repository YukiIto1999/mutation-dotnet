using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Mutation.Domain;
using Mutation.Infrastructure.Reference;
using Mutation.Infrastructure.Roslyn;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>単体の source patch の生成と適用の検査</summary>
public sealed class SourceReferenceFacts
{
    /// <summary>schemata で表せない const の候補も同じ演算子から source 編集として得ること</summary>
    [Test]
    public async Task Constant_candidate_uses_the_exact_operator_patch()
    {
        const string source = "public static class C { public const int Limit = 9 + 1; }";
        var (tree, model) = Snippet.Parse(source);
        var root = await tree.GetRootAsync();
        var candidate = root.DescendantNodes()
            .SelectMany(node => CandidateCollector.DefaultOperators.SelectMany(op => op.Candidates(node, model)))
            .Single(c => c is MutationCandidate.ExpressionSwap swap && swap.ReplacementText == "9 - 1");
        var rendering = (SourceRendering.Rendered)SourceEdits.Render(candidate, tree);
        var patch = rendering.Patch;
        var replaced = source[..patch.Start] + patch.Text + source[patch.End..];
        var compiled = model.Compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(replaced));
        var field = compiled.GetTypeByMetadataName("C")!.GetMembers("Limit").Single() as Microsoft.CodeAnalysis.IFieldSymbol;

        await Assert.That(CandidateCollector.SchemataExclusion(candidate, model)).IsEqualTo("forbidden-context");
        await Assert.That(replaced).IsEqualTo("public static class C { public const int Limit = 9 - 1; }");
        await Assert.That((int)field!.ConstantValue!).IsEqualTo(8);
    }

    /// <summary>報告の同じ表示断片でも source patch が違えば同じ変異にならないこと</summary>
    [Test]
    public async Task Stable_identity_includes_the_exact_patch_bytes_and_document_hash()
    {
        var first = ReferenceKeys.Of("A.cs", "document-hash", "Operator", new SourcePatch(10, 2, "p q"));
        var otherPatch = ReferenceKeys.Of("A.cs", "document-hash", "Operator", new SourcePatch(10, 2, "pq"));
        var otherDocument = ReferenceKeys.Of("A.cs", "other-hash", "Operator", new SourcePatch(10, 2, "p q"));
        await Assert.That(first != otherPatch && first != otherDocument).IsTrue();
    }

    /// <summary>絵文字がある文書で UTF-16 の位置を適用し BOM を保つこと</summary>
    [Test]
    public async Task Source_patch_preserves_utf16_coordinates_and_bom()
    {
        const string before = "// 😀\r\nconst int Limit = 9 + 1;\r\n";
        var encoding = Encoding.Unicode;
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(before)];
        var offset = before.IndexOf('+', StringComparison.Ordinal);
        var unknown = new SourceSpan(2, 21, 2, 22);
        var patch = new ReferencePatch(offset, 1, "-", "", unknown, unknown);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var applied = SourcePatches.Apply(bytes, hash, patch);
        var changed = SourcePatches.Apply(bytes, "wrong hash", patch);
        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes(before.Replace('+', '-'))];
        await Assert.That(applied.Failure).IsNull();
        await Assert.That(applied.Mutated.AsSpan().SequenceEqual(expected)).IsTrue();
        await Assert.That(changed.Mutated).IsNull();
    }
}
