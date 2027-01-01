using Mutation.Domain;
using TypeModeling.Domain;

namespace Mutation.Tests;

/// <summary>
/// 確かめられなかった入力の見本
/// 入力を確かめた結果の取り出し
/// </summary>
internal static class UnverifiedInputs
{
    /// <summary>内容を読めなかった入力の見本</summary>
    public static UnverifiedInput Unreadable { get; } = new("/work/input.dll", "読めない");

    /// <summary>見本の入力のために示せなかった再利用の同一性</summary>
    public static Result<ReuseIdentity, UnverifiedInput> Identity { get; } =
        Result.Failed(Unreadable);

    /// <summary>単体の source での検査の同一性</summary>
    /// <param name="digest">同一性(見本の入力のために示せなければ不在)</param>
    public static Result<string, UnverifiedInput> Digest(string? digest) =>
        digest is null ? Result.Failed(Unreadable) : Result.Succeeded(digest);

    /// <summary>
    /// 確かめられた結果
    /// 確かめられなければその入力を添えて検査を失敗させる処理
    /// </summary>
    public static T Verified<T>(this Result<T, UnverifiedInput> result) =>
        result.IsFailed(out var unverified, out var value)
            ? throw new InvalidOperationException(unverified.Failure.ToString())
            : value;

    /// <summary>確かめられなかった入力の path(確かめられれば不在)</summary>
    public static string? UnverifiedPath<T>(this Result<T, UnverifiedInput> result) =>
        result.IsFailed(out var unverified, out _) ? unverified.Failure.Path : null;
}
