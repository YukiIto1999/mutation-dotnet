using Mutation.Infrastructure.Roslyn;
using TUnit.Core;
using static Mutation.Tests.CopyOmissionCandidates;

namespace Mutation.Tests;

/// <summary>転記に似ても省略候補にしない初期化子と、省略で消さない要素の検査</summary>
public sealed class CopyOmissionMutatorExclusionFacts
{
    /// <summary>同じ転記元から複数の同名プロパティをコピーしない初期化子の排除</summary>
    /// <param name="entries">転記に似た初期化子の要素列</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("A = left.A, B = right.B")]
    [Arguments("A = left.B, B = left.A")]
    [Arguments("A = left.A, B = 1")]
    [Arguments("A = Read().A, B = Read().B")]
    [Arguments("A = Next.A, B = Next.B")]
    public async Task Initializers_without_a_stable_copy_group_are_not_deletions(string entries)
    {
        var (tree, model) = Snippet.Parse(
            $$"""
            class C {
                public int A { get; set; } public int B { get; set; }
                static C Read() => new C(); static C Next => Read();
                static C Copy(C left, C right) => new C { {{entries}} };
            }
            """
        );
        await Assert.That(Candidates(tree, model)).IsEmpty();
    }

    /// <summary>転記の中にあるコメントは残し、同じグループの他の転記だけを省くこと</summary>
    [Test]
    public async Task An_omission_never_erases_a_comment_inside_the_assignment()
    {
        const string source =
            "class C { public int A, B; C Copy(C x) => new C { A = /* keep */ x.A, B = x.B }; }";
        var (tree, model) = Snippet.Parse(source);
        var candidate = Candidates(tree, model).Single();
        await Assert.That(candidate.ReportTarget.ToString()).IsEqualTo("B = x.B");
        var edit = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        await Assert
            .That(source[..edit.Start] + edit.Text + source[edit.End..])
            .Contains("A = /* keep */ x.A");
    }

    /// <summary>必須プロパティや任意の処理を伴うアクセスの省略禁止</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Required_or_impure_assignments_remain_in_place()
    {
        const string source = """
            struct Converted { public static implicit operator int(Converted value) => throw new System.Exception(); }
            class Input {
                public int Safe { get; init; } public int Id; public int FieldId; public volatile int Shared;
                public int Read => throw new System.Exception(); public int Write { get; init; }
                public virtual int Virtual { get; set; } public int Note { get; init; }
                public Converted Value { get; init; }
            }
            class Output {
                public int Safe; public required int Id { get; init; } public required int FieldId; public int Shared;
                public int Read { get; init; } public int Write { set => throw new System.Exception(); }
                public int Virtual { get; init; } public int Note { get; init; }
                public int Value { get; init; }
                static Output Copy(Input input) => new Output {
                    Safe = input.Safe, Id = input.Id, Read = input.Read, Write = input.Write,
                    Value = input.Value, FieldId = input.FieldId, Shared = input.Shared,
                    Virtual = input.Virtual, Note = input.Note, // preserve this note
                };
            }
            """;
        var (tree, model) = Snippet.Parse(source);
        var candidate = Candidates(tree, model).Single();
        var edit = ((SourceRendering.Rendered)SourceEdits.Render(candidate)).Patch;
        await Assert
            .That(source[..edit.Start] + edit.Text + source[edit.End..])
            .IsEqualTo(source.Replace("Safe = input.Safe, ", "", StringComparison.Ordinal));
    }
}
