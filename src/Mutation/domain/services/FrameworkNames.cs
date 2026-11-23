
namespace Mutation.Domain;

/// <summary>利用者が指定した target framework の名前の検査</summary>
/// <remarks>名前は対象の置き場の path と MSBuild の property に入るので、path の区切り、制御文字、MSBuild の property の区切りや式を含む名前を受けない</remarks>
public static class FrameworkNames
{
    /// <summary>target framework の名前として受ける長さの上限</summary>
    private const int MaxLength = 100;

    /// <summary>英数字で始まり、英数字と `.`、`-`、`_` だけからなる名前か</summary>
    /// <param name="framework">指定された target framework の名前</param>
    /// <returns>置き場の path と build の property に入れてよい名前なら真</returns>
    public static bool IsValid(string framework) =>
        framework.Length is > 0 and <= MaxLength
        && char.IsAsciiLetterOrDigit(framework[0])
        && framework.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
