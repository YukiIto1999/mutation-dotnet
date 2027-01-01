using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Mutation.Worker;

/// <summary>assembly の型と metadata の閉じた generic 型から採る static field (状態を持ち得るもの)</summary>
/// <remarks>読めない型と意味を持たない compiler の cache は根から除外</remarks>
internal static class StaticRootFields
{
    /// <summary>一つの閉じた型の根</summary>
    /// <param name="type">field を持つ閉じた型</param>
    /// <param name="name">型を定義した assembly の単純名</param>
    /// <param name="owner">型を定義した assembly の側</param>
    /// <returns>状態を持ち得る static field の根</returns>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "テストが書き換え得る非公開の static field を読むことが指紋の目的で、値は hash にするだけで書き換えない"
    )]
    internal static IEnumerable<StateRoot> Statics(Type type, string name, StateOwner owner)
    {
        const BindingFlags statics =
            BindingFlags.Static
            | BindingFlags.Public
            | BindingFlags.NonPublic
            | BindingFlags.DeclaredOnly;
        return CompilerCache(type)
            ? []
            : type.GetFields(statics)
                .Where(Stateful)
                .Select(field => new StateRoot(
                    $"{name}:{type.FullName}.{field.Name}",
                    field,
                    owner
                ));
    }

    /// <summary>module の metadata が型の指定として持つ閉じた generic 型</summary>
    /// <remarks>
    /// 型引数が generic の文脈の変数である指定は文脈が無いので解決不能
    /// 読み込めない assembly の型を含む指定も飛ばす対象
    /// </remarks>
    /// <param name="module">metadata を読む module</param>
    /// <returns>解決できた閉じた generic 型</returns>
    internal static IEnumerable<Type> ClosedTypes(Module module)
    {
        int count;
        using (var stream = File.OpenRead(module.FullyQualifiedName))
        using (var image = new PEReader(stream))
        {
            count = image.GetMetadataReader().GetTableRowCount(TableIndex.TypeSpec);
        }

        for (var row = 1; row <= count; row++)
        {
            if (
                Resolve(
                    module,
                    MetadataTokens.GetToken(MetadataTokens.TypeSpecificationHandle(row))
                ) is
                { IsConstructedGenericType: true, ContainsGenericParameters: false } type
            )
            {
                yield return type;
            }
        }
    }

    /// <summary>読める型の全体(読めない型は飛ばす対象)</summary>
    /// <param name="assembly">型を読む assembly</param>
    /// <returns>読み込めた型</returns>
    internal static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException failure)
        {
            return failure.Types.OfType<Type>();
        }
    }

    /// <summary>型の指定の解決(閉じていないか読み込めなければ不在)</summary>
    private static Type? Resolve(Module module, int token)
    {
        try
        {
            return module.ResolveType(token);
        }
        catch (Exception failure)
            when (failure
                    is BadImageFormatException
                        or ArgumentException
                        or TypeLoadException
                        or IOException
            )
        {
            return null;
        }
    }

    /// <summary>意味を持たず遅延で埋まるだけの compiler の cache か変異の切替そのものか TUnit がテスト assembly に生成したテストの登録の型かの判定</summary>
    private static bool CompilerCache(Type type) =>
        type.FullName == "MutationInjected.MutantSwitch"
        || type.Namespace?.StartsWith("TUnit.Generated", StringComparison.Ordinal) == true
        || type.Name == "<>O"
        || type.Name.Contains(">O__", StringComparison.Ordinal)
        || type.Name.StartsWith("<>o__", StringComparison.Ordinal)
        || type.Name.StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal);

    /// <summary>
    /// 状態を持ち得る static field かの判定
    /// 定数・thread ごとの field・lambda の cache・値を読めない pointer は対象外
    /// </summary>
    private static bool Stateful(FieldInfo field) =>
        !field.IsLiteral
        && GraphReaders.TypeOf(field) is { IsPointer: false, IsFunctionPointer: false }
        && !field.IsDefined(typeof(ThreadStaticAttribute))
        && !field.Name.StartsWith("<>9", StringComparison.Ordinal);
}
