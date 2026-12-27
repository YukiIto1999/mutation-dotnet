using Mutation.Application;

namespace Mutation.Tests;

/// <summary>検査が決めた時点で内容が置き換わる入力の見張り</summary>
internal sealed class ReplaceableInputs : IInputWatch
{
    /// <summary>置き換わった file の範囲と path。置き換わっていなければ不在</summary>
    private (InputScope Scope, string Path)? replaced;

    /// <summary>一つの file の置き換え</summary>
    /// <param name="scope">file を含む最も狭い範囲</param>
    /// <param name="path">file の絶対 path</param>
    public void Replace(InputScope scope, string path) => replaced = (scope, path);

    /// <summary>置き換えた file の、元の内容への書き戻し</summary>
    public void PutBack() => replaced = null;

    /// <inheritdoc />
    public IReadOnlyList<string> Changed(InputScope scope) =>
        replaced is { } file && file.Scope <= scope ? [file.Path] : [];
}
