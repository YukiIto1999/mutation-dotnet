// テスト基盤の属性と同じ完全名を持つ代役(宣言した順と hook の寿命の判別の検査用)
// worker が属性を見分ける唯一の基準は完全名

namespace Xunit
{
    /// <summary>xUnit の test class の中の順の宣言の代役</summary>
    [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class TestCaseOrdererAttribute : Attribute;

    /// <summary>xUnit の collection の間の順の宣言の代役</summary>
    [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class)]
    public sealed class TestCollectionOrdererAttribute : Attribute;
}

namespace NUnit.Framework
{
    /// <summary>NUnit の fixture の中か名前空間の suite の中の順の宣言の代役</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
    public sealed class OrderAttribute : Attribute;

    /// <summary>NUnit の名前空間の初期化の宣言の代役</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class SetUpFixtureAttribute : Attribute;
}

namespace Microsoft.VisualStudio.TestTools.UnitTesting
{
    /// <summary>MSTest の別の class への依存の宣言の代役</summary>
    /// <param name="dependency">先に走らせるテストの class</param>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
    public sealed class DependsOnAttribute(Type dependency) : Attribute
    {
        /// <summary>先に走らせるテストの class</summary>
        public Type Dependency { get; } = dependency;
    }

    /// <summary>MSTest の test class に一度だけ走る初期化の宣言の代役</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ClassInitializeAttribute : Attribute;

    /// <summary>MSTest の assembly に一度だけ走る後始末の宣言の代役</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class AssemblyCleanupAttribute : Attribute;
}
