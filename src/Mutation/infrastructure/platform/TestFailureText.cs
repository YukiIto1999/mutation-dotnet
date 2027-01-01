namespace Mutation.Platform;

/// <summary>baseline で落ちたテスト一件について原因を調べられる失敗の記述</summary>
public static class TestFailureText
{
    /// <summary>
    /// 残す stack trace の行数の上限
    /// 原因の箇所があるのは先頭の数行
    /// </summary>
    private const int StackLines = 6;

    /// <summary>失敗の種別と例外の型と message と stack trace の先頭からの記述</summary>
    /// <param name="kind">
    /// テスト基盤が報告した失敗の種別
    /// failed / error / timed-out など
    /// </param>
    /// <param name="exceptionType">例外の型の名前(テスト基盤が伝えないときは不在)</param>
    /// <param name="message">失敗の message(不在なら空)</param>
    /// <param name="stackTrace">失敗の stack trace(不在なら空)</param>
    /// <returns>種別と例外の型と message の一行に stack trace の先頭の行を続けた記述</returns>
    public static string Of(string kind, string? exceptionType, string? message, string? stackTrace)
    {
        var head = string.IsNullOrEmpty(exceptionType) ? kind : $"{kind}: {exceptionType}";
        var text = string.IsNullOrWhiteSpace(message) ? head : $"{head}: {message.Trim()}";
        if (stackTrace is null)
        {
            return text;
        }

        var frames = stackTrace.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        return string.Join("\n", frames.Take(StackLines).Prepend(text));
    }
}
