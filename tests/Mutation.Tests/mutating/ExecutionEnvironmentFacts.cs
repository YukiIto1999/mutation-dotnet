using System.Collections;
using Mutation.Infrastructure;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>worker が継承する環境変数と作業 directory の、判定の再利用を許す同一性の検査</summary>
public sealed class ExecutionEnvironmentFacts
{
    /// <summary>基準にする作業 directory</summary>
    private const string WorkDirectory = "/work";

    /// <summary>同じ環境変数を別の順で列挙しても、同一性が同じこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task The_enumeration_order_of_the_variables_does_not_change_the_identity()
    {
        var forward = new SortedList(StringComparer.Ordinal)
        {
            ["HOME"] = "/home/u",
            ["PATH"] = "/bin",
        };
        var backward = new SortedList(
            Comparer<string>.Create((x, y) => string.CompareOrdinal(y, x))
        )
        {
            ["HOME"] = "/home/u",
            ["PATH"] = "/bin",
        };

        await Assert
            .That(ExecutionEnvironment.Identity(forward, WorkDirectory))
            .IsEqualTo(ExecutionEnvironment.Identity(backward, WorkDirectory));
    }

    /// <summary>環境変数の名前か値か、作業 directory か、名前と値の境目のどれが変わっても、同一性が変わること</summary>
    /// <param name="name">変えた後の環境変数の名前</param>
    /// <param name="value">変えた後の環境変数の値</param>
    /// <param name="directory">変えた後の作業 directory</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("HOMF", "/home/u", WorkDirectory)]
    [Arguments("HOME", "/home/v", WorkDirectory)]
    [Arguments("HOME", "/home/u", "/other")]
    [Arguments("HOM", "E/home/u", WorkDirectory)]
    public async Task A_change_of_a_name_a_value_or_the_directory_changes_the_identity(
        string name,
        string value,
        string directory
    )
    {
        var before = ExecutionEnvironment.Identity(
            new Hashtable { ["HOME"] = "/home/u" },
            WorkDirectory
        );

        var after = ExecutionEnvironment.Identity(new Hashtable { [name] = value }, directory);

        await Assert.That(after).IsNotEqualTo(before);
    }

    /// <summary>作業 directory と全ての値より長い名前の環境変数も、名前の違いで同一性を分けること</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task A_name_longer_than_every_value_and_the_directory_is_part_of_the_identity()
    {
        var first = ExecutionEnvironment.Identity(
            new Hashtable { [new string('N', 300)] = "v" },
            "/w"
        );

        var second = ExecutionEnvironment.Identity(
            new Hashtable { [new string('M', 300)] = "v" },
            "/w"
        );

        await Assert.That(first).IsNotEqualTo(second);
    }
}
