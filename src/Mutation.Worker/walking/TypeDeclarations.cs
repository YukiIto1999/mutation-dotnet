using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Mutation.Worker;

/// <summary>fixture と hook の宣言を探すために型の継承と型・member の属性を読み取る処理</summary>
internal static class TypeDeclarations
{
    /// <summary>型の宣言を調べる範囲</summary>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "非公開の hook や data source の宣言の属性を読むだけで、member を呼ばない"
    )]
    internal const BindingFlags Declared =
        BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.Static
        | BindingFlags.Instance
        | BindingFlags.DeclaredOnly;

    /// <summary>型が宣言する属性(型の属性と member の属性と method・constructor の引数の属性)</summary>
    /// <param name="declaring">調べる型</param>
    /// <returns>基底の型の宣言を含まない属性</returns>
    internal static IEnumerable<CustomAttributeData> Declarations(Type declaring) =>
        declaring
            .CustomAttributes.Concat(
                declaring.GetMembers(Declared).SelectMany(member => member.CustomAttributes)
            )
            .Concat(
                declaring
                    .GetConstructors(Declared)
                    .Cast<MethodBase>()
                    .Concat(declaring.GetMethods(Declared))
                    .SelectMany(method => method.GetParameters())
                    .SelectMany(parameter => parameter.CustomAttributes)
            );

    /// <summary>型とその基底の型(object は対象外)</summary>
    /// <param name="type">起点の型</param>
    /// <returns>型から基底へ向かう順の型</returns>
    internal static IEnumerable<Type> Chain(Type type)
    {
        for (
            Type? current = type;
            current is not null && current != typeof(object);
            current = current.BaseType
        )
        {
            yield return current;
        }
    }

    /// <summary>型が指定の完全名の interface を実装するか</summary>
    /// <param name="type">調べる型</param>
    /// <param name="interfaceName">interface の完全名(generic なら型引数の無い定義の名前)</param>
    /// <returns>実装するなら真</returns>
    internal static bool Implements(Type type, string interfaceName) =>
        type.GetInterfaces()
            .Any(candidate =>
                (
                    candidate.IsGenericType ? candidate.GetGenericTypeDefinition() : candidate
                ).FullName == interfaceName
            );

    /// <summary>enum の値か enum の配列の値の名前</summary>
    /// <param name="argument">属性の引数</param>
    /// <returns>値の名前(enum でなければ空)</returns>
    internal static IEnumerable<string> Names(CustomAttributeTypedArgument argument) =>
        argument.Value switch
        {
            ReadOnlyCollection<CustomAttributeTypedArgument> items => items.SelectMany(Names),
            { } value when argument.ArgumentType.IsEnum =>
            [
                Enum.GetName(argument.ArgumentType, value) ?? value.ToString() ?? "",
            ],
            _ => [],
        };
}
