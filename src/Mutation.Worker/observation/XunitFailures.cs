using Xunit.Abstractions;

namespace Mutation.Worker;

/// <summary>xunit v2 がテスト結果の外で報告した異常の記述</summary>
public static class XunitFailures
{
    /// <summary>後片付けの失敗や基盤の error などの、テスト一件の失敗でない異常の一行の記述</summary>
    /// <param name="message">xunit の message</param>
    /// <param name="failure">その message の例外情報</param>
    /// <returns>message の種別と最初の例外の型と内容</returns>
    public static string Describe(IMessageSinkMessage message, IFailureInformation failure)
    {
        var kind = message.GetType().Name;
        var type = failure.ExceptionTypes.FirstOrDefault() ?? "(unknown exception)";
        var text = failure.Messages.FirstOrDefault() ?? "";
        return $"{kind}: {type}: {text}";
    }
}
