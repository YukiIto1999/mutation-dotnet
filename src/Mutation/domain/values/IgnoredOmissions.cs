using System.Text.RegularExpressions;

namespace Mutation.Domain;

/// <summary>build とテストが読まないと利用者が宣言した Git の無視対象を基準経路の作業領域から省くための glob の集合</summary>
/// <remarks>
/// 宣言の真偽は engine の確認対象外
/// 宣言に合わない無視対象は build の生成先か道具の出力先になければ拒否
/// </remarks>
public sealed class IgnoredOmissions
{
    /// <summary>宣言の無い既定の集合</summary>
    public static IgnoredOmissions None { get; } = new([]);

    /// <summary>各 glob に対応し大文字と小文字を区別する正規表現</summary>
    private readonly Regex[] matchers;

    /// <summary>各 glob の最初の wildcard より前の区画が示す絶対 path</summary>
    private readonly string[] anchors;

    /// <summary>正規化した glob の列からの構築</summary>
    /// <param name="patterns">絶対 path に解決した `/` 区切りの glob の重複のない昇順の列</param>
    private IgnoredOmissions(string[] patterns)
    {
        Patterns = patterns;
        matchers =
        [
            .. patterns.Select(pattern => MutationScope.ToRegex(pattern, RegexOptions.None)),
        ];
        anchors = [.. patterns.Select(Anchor)];
    }

    /// <summary>絶対 path に解決した `/` 区切りの glob の重複のない昇順の列</summary>
    /// <value>再利用の同一性と報告に記録する宣言</value>
    public IReadOnlyList<string> Patterns { get; }

    /// <summary>利用者が指定した glob の列の構文の誤り</summary>
    /// <param name="patterns">現在の directory からの相対 glob の列(未指定なら不在)</param>
    /// <returns>空か絶対 path の glob を示す説明(誤りが無ければ不在)</returns>
    public static string? Problem(IReadOnlyList<string>? patterns) =>
        patterns?.FirstOrDefault(pattern =>
            pattern.Trim().Length == 0 || Path.IsPathRooted(pattern) || pattern.StartsWith('\\')
        )
            is { } bad
            ? $"--omit-ignored の glob '{bad}' が空か絶対 path。現在の directory からの相対 glob を `,` 区切りで指定する"
            : null;

    /// <summary>相対 glob の列を基点に対する絶対 path の glob へ解決する処理</summary>
    /// <param name="patterns">基点からの相対 glob の列</param>
    /// <param name="baseDirectory">glob の基点の絶対 path</param>
    /// <returns>解決した集合(列が空なら何も省かない集合)</returns>
    /// <exception cref="ArgumentException">空か絶対 path の glob を含む列を渡したときに送出</exception>
    public static IgnoredOmissions From(IReadOnlyList<string> patterns, string baseDirectory)
    {
        if (Problem(patterns) is { } problem)
        {
            throw new ArgumentException(problem, nameof(patterns));
        }

        return new([
            .. patterns
                .Select(pattern => Resolve(pattern, baseDirectory))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ]);
    }

    /// <summary>path かその祖先の directory が宣言に合うか</summary>
    /// <param name="path">Git が示した無視対象かその中の絶対 path</param>
    /// <returns>宣言に合えば真</returns>
    public bool Omits(string path)
    {
        if (matchers.Length == 0)
        {
            return false;
        }

        for (
            var current = path;
            !string.IsNullOrEmpty(current);
            current = Path.GetDirectoryName(current)
        )
        {
            var normalized = current.Replace('\\', '/').TrimStart('/');
            if (matchers.Any(matcher => matcher.IsMatch(normalized)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>宣言に合わない無視された directory の中に宣言に合う path がありうるかの判定</summary>
    /// <remarks>
    /// glob の wildcard より前の区画がこの directory の中を名指すか wildcard を含む glob の固定の区画がこの directory を含めば真
    /// Git が無視対象だけを含む directory を一件に畳むため `**/bin` を畳まれた directory の中の bin にも届かせる処理
    /// </remarks>
    /// <param name="directory">無視された directory の絶対 path</param>
    /// <returns>中身を一件ずつ照合すべきなら真</returns>
    public bool Reaches(string directory)
    {
        var normalized = directory.Replace('\\', '/').TrimEnd('/');
        return Patterns
            .Zip(anchors)
            .Any(pair =>
                Within(pair.Second, normalized)
                || (pair.First != pair.Second && Within(normalized, pair.Second))
            );
    }

    /// <summary>`/` 区切りの path が directory 自身かその中か</summary>
    private static bool Within(string path, string directory) =>
        path == directory || path.StartsWith(directory + "/", StringComparison.Ordinal);

    /// <summary>相対 glob の基点に対する絶対 path の glob</summary>
    private static string Resolve(string pattern, string baseDirectory)
    {
        var full = Path.GetFullPath(pattern.Replace('\\', '/'), baseDirectory).Replace('\\', '/');
        return full.Length > 1 ? full.TrimEnd('/') : full;
    }

    /// <summary>glob の最初の wildcard を含む区画より前の区画が示す絶対 path</summary>
    private static string Anchor(string pattern) =>
        string.Join(
            '/',
            pattern.Split('/').TakeWhile(segment => segment.IndexOfAny(['*', '?']) < 0)
        );
}
