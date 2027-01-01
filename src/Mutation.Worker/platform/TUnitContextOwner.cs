using System.Linq.Expressions;
using System.Reflection;

namespace Mutation.Worker;

/// <summary>TUnit の TestContext から個別テストの本体を実行中の UID を読む委譲の組み立て</summary>
internal static class TUnitContextOwner
{
    /// <summary>
    /// TestContext.Current で本体を実行中のテストの UID を返す委譲
    /// TUnit の契約が想定と違うか動的なコードを生成できなければ不在
    /// </summary>
    /// <param name="metadata">TestContext の Metadata</param>
    /// <param name="details">Metadata の TestDetails</param>
    /// <param name="id">TestDetails の TestId</param>
    internal static Func<string?>? Compile(
        PropertyInfo metadata,
        PropertyInfo details,
        PropertyInfo id
    )
    {
        var type = id.Module.Assembly.GetType("TUnit.Core.TestContext");
        var getter = type?.GetProperty(
            "Current",
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly
        );
        var execution = type?.GetProperty("Execution");
        var start = execution?.PropertyType.GetProperty("TestStart");
        var end = execution?.PropertyType.GetProperty("TestEnd");
        if (
            type is null
            || getter?.PropertyType != type
            || start?.PropertyType != typeof(DateTimeOffset?)
            || end?.PropertyType != typeof(DateTimeOffset?)
            || !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported
        )
        {
            return null;
        }

        var context = Expression.Variable(type);
        var uid = Expression.Property(
            Expression.Property(Expression.Property(context, metadata), details),
            id
        );
        var outsideBody = OutsideBody(context, execution!, start, end);
        return Expression
            .Lambda<Func<string?>>(
                Expression.Block(
                    [context],
                    Expression.Assign(context, Expression.Property(null, getter)),
                    Expression.Condition(
                        outsideBody,
                        Expression.Constant(null, typeof(string)),
                        uid
                    )
                )
            )
            .Compile();
    }

    /// <summary>文脈が無いか本体の外の hook の文脈(開始の時刻が無いか終了の時刻がある文脈)かを判定する式</summary>
    /// <param name="context">TestContext.Current を受ける変数</param>
    /// <param name="execution">TestContext の Execution</param>
    /// <param name="start">Execution の TestStart</param>
    /// <param name="end">Execution の TestEnd</param>
    private static BinaryExpression OutsideBody(
        ParameterExpression context,
        PropertyInfo execution,
        PropertyInfo start,
        PropertyInfo end
    )
    {
        var state = Expression.Property(context, execution);
        return Expression.OrElse(
            Expression.ReferenceEqual(context, Expression.Constant(null, context.Type)),
            Expression.OrElse(
                Expression.Equal(
                    Expression.Property(state, start),
                    Expression.Constant(null, typeof(DateTimeOffset?))
                ),
                Expression.NotEqual(
                    Expression.Property(state, end),
                    Expression.Constant(null, typeof(DateTimeOffset?))
                )
            )
        );
    }
}
