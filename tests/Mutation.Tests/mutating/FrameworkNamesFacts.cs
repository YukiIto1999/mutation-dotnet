using Mutation.Domain;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>置き場の path と MSBuild の property に入れる target framework の名前の検査</summary>
public sealed class FrameworkNamesFacts
{
    /// <summary>英数字で始まる名前だけを受けて親の directory や option と読める名前・空の名前・区切りを含む名前を拒むこと</summary>
    /// <param name="framework">利用者が指定した名前</param>
    /// <param name="valid">受けるか</param>
    /// <returns>検査の完了</returns>
    [Test]
    [Arguments("net10.0", true)]
    [Arguments("net10.0-windows10.0.19041", true)]
    [Arguments("", false)]
    [Arguments("..", false)]
    [Arguments("-x", false)]
    [Arguments("net10.0/../x", false)]
    [Arguments("net10.0;A=B", false)]
    public async Task Only_names_safe_in_a_path_and_a_property_are_valid(
        string framework,
        bool valid
    )
    {
        await Assert.That(FrameworkNames.IsValid(framework)).IsEqualTo(valid);
    }

    /// <summary>名前を 100 文字まで受けること</summary>
    [Test]
    public async Task Names_are_limited_to_one_hundred_characters()
    {
        await Assert.That(FrameworkNames.IsValid(new string('n', 100))).IsTrue();
        await Assert.That(FrameworkNames.IsValid(new string('n', 101))).IsFalse();
    }
}
