using System.Text.Json;

namespace Mutation.Infrastructure.Dotnet;

/// <summary>dotnet host が共有 framework を選ぶ設定 (`.runtimeconfig.json`) の読み取り</summary>
internal static class RuntimeConfigs
{
    /// <summary>基本の共有 framework の名前</summary>
    private const string BaseFramework = "Microsoft.NETCore.App";

    /// <summary>二つの設定のうち新しい基本の framework を求める方</summary>
    /// <remarks>
    /// 新しい framework の上では古い framework 向けの assembly も動くが逆は `System.Runtime` の版を解けずに読み込み不可
    /// 両方の設定の assembly を一つの process に読むには新しい方の設定で起動
    /// </remarks>
    /// <param name="own">起動する assembly 自身の設定の path</param>
    /// <param name="loaded">その process が読み込む側の設定の path</param>
    /// <returns>
    /// loaded の方が新しければ loaded
    /// 同じか古いか読めなければ own
    /// </returns>
    internal static string Newer(string own, string loaded) =>
        FrameworkVersion(loaded) is { } required
        && (FrameworkVersion(own) is not { } current || required.Major > current.Major)
            ? loaded
            : own;

    /// <summary>
    /// 設定が求める基本の framework の版
    /// 設定が無い場合か読めない場合か framework を持たない配置では版は不在
    /// </summary>
    /// <remarks>host と同じく注釈を読み飛ばし末尾の余分な `,` は受け付けない読み方</remarks>
    private static Version? FrameworkVersion(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(
                stream,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }
            );
            if (!document.RootElement.TryGetProperty("runtimeOptions", out var options))
            {
                return null;
            }

            var several = options.TryGetProperty("frameworks", out var list)
                ? list.EnumerateArray().ToArray()
                : [];
            return (
                options.TryGetProperty("framework", out var single) ? [single, .. several] : several
            )
                .Where(framework =>
                    framework.TryGetProperty("name", out var name)
                    && name.ValueEquals(BaseFramework)
                )
                .Select(framework =>
                    framework.TryGetProperty("version", out var version)
                        ? Parse(version.GetString())
                        : null
                )
                .FirstOrDefault();
        }
        catch (Exception failure)
            when (failure
                    is IOException
                        or UnauthorizedAccessException
                        or JsonException
                        or InvalidOperationException
            )
        {
            return null;
        }
    }

    /// <summary>preview の接尾を除いた版の解釈</summary>
    private static Version? Parse(string? text) =>
        Version.TryParse(text?.Split('-')[0], out var version) ? version : null;
}
