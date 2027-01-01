using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Mutation.Worker;

/// <summary>通常の起動で TUnit が走らせない <c>[Explicit]</c> のテストの判別</summary>
/// <remarks>
/// TUnit と同じく test method の <c>[Explicit]</c> か test class が基底から継承したものも含めて持つ <c>[Explicit]</c> による判別
/// test class と method を引く元は発見の node の位置 (<c>location.type</c> と <c>location.method</c>)
/// 引けないテストは通常のテスト扱い
/// 選別前の名簿を照合できる版では TUnit 自身の判別との食い違いを実行の中で失敗にする処理
/// </remarks>
public sealed class TUnitExplicit
{
    /// <summary>
    /// test method を探す範囲
    /// 基底の public と protected の method も範囲内
    /// </summary>
    [SuppressMessage(
        "Major Vulnerability",
        "S3011:Reflection should not be used to increase accessibility",
        Justification = "非公開の test method の宣言の属性を読むだけで、member を呼ばない"
    )]
    private const BindingFlags Methods =
        BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.Instance
        | BindingFlags.Static
        | BindingFlags.FlattenHierarchy;

    /// <summary>テストを宣言した assembly</summary>
    private readonly Assembly tests;

    /// <summary>TUnit の <c>[Explicit]</c> の型</summary>
    private readonly Type attribute;

    /// <summary>引数を除いた class 名から解決した型(解決できなければ不在)</summary>
    private readonly Dictionary<string, Type?> types = new(StringComparer.Ordinal);

    private TUnitExplicit(Assembly tests, Type attribute)
    {
        this.tests = tests;
        this.attribute = attribute;
    }

    /// <summary>テスト assembly が参照する TUnit の <c>[Explicit]</c> への束縛</summary>
    /// <param name="tests">テスト assembly</param>
    /// <returns>TUnit のテスト assembly でなければ不在</returns>
    public static TUnitExplicit? Bind(Assembly tests) =>
        Array.Find(tests.GetReferencedAssemblies(), reference => reference.Name == "TUnit.Core")
            is { } core
        && Assembly.Load(core).GetType("TUnit.Core.ExplicitAttribute") is { } attribute
            ? new TUnitExplicit(tests, attribute)
            : null;

    /// <summary>UID で選ばなければ TUnit が走らせないテストか</summary>
    /// <param name="test">発見したテスト</param>
    /// <returns>明示テストなら真(test class を引けなければ偽)</returns>
    public bool Marks(DiscoveredTest test)
    {
        if (test.Type is not { } name || Resolve(name) is not { } type)
        {
            return false;
        }

        return type.IsDefined(attribute, inherit: true)
            || (
                test.Method is { } method
                && Array.Exists(
                    type.GetMethods(Methods),
                    candidate =>
                        candidate.Name == method && candidate.IsDefined(attribute, inherit: false)
                )
            );
    }

    /// <summary>位置の class 名からの型の解決</summary>
    /// <remarks>TUnit は constructor の引数を取る class の名前に <c>(引数)</c> を付けて入れ子の class を <c>+</c> でつなぐ形式</remarks>
    private Type? Resolve(string name)
    {
        var open = name.IndexOf('(', StringComparison.Ordinal);
        var key = open < 0 ? name : name[..open];
        if (!types.TryGetValue(key, out var type))
        {
            types[key] = type = tests.GetType(key);
        }

        return type;
    }
}
