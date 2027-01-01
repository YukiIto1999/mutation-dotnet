using Mutation.Composition;

namespace Mutation.Tests;

/// <summary>明示した演算子の指定で実行できない理由の検査</summary>
public sealed class OperatorSelectionFacts
{
    /// <summary>登録された名前だけの指定と指定の無い走行には理由が無く名前の大文字小文字を区別しないこと</summary>
    [Test]
    public async Task Registered_names_are_accepted()
    {
        await Assert.That(BuildCore.OperatorSelectionError(null)).IsNull();
        await Assert
            .That(BuildCore.OperatorSelectionError(["LiteralMutator", "copyomissionmutator"]))
            .IsNull();
    }

    /// <summary>指定が空の場合と登録されていない名前が指定に含まれる場合に登録されていない名前に加えて指定できる名前の一覧を伝えること</summary>
    /// <param name="names">指定した名前(カンマ区切り)</param>
    /// <param name="problem">伝える問題</param>
    [Test]
    [Arguments("", "--operators に演算子名がありません。")]
    [Arguments("typo", "--operators の typo は登録されていない演算子名です。")]
    [Arguments(
        "LiteralMutator,typo,Other",
        "--operators の typo, Other は登録されていない演算子名です。"
    )]
    public async Task Unknown_names_are_named_with_the_available_ones(string names, string problem)
    {
        var error = BuildCore.OperatorSelectionError(
            names.Split(',', StringSplitOptions.RemoveEmptyEntries)
        );

        await Assert.That(error).StartsWith($"{problem}指定できる演算子名: ");
        await Assert
            .That(error!.Split(": ")[^1].Split(", "))
            .Contains("LiteralMutator")
            .And.Contains("CopyOmissionMutator");
    }
}
