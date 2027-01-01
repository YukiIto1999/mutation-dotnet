// 名前空間の suite で宣言した順の検査に使う名前空間ごとの test class の代役(どれもテストとしての走行なし)
// TUnit の DependsOn と区別するために属性は完全名で指定

namespace Mutation.Tests.OrderedSuite
{
    /// <summary>名前空間の suite の中の順を宣言した fixture</summary>
    [NUnit.Framework.Order]
    public sealed class FirstFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }

    /// <summary>順を宣言した名前空間に属し自身は順を宣言しない fixture</summary>
    public sealed class PlainFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }
}

namespace Mutation.Tests.OrderedSuite.Nested
{
    /// <summary>順を宣言した名前空間内にある入れ子の名前空間の fixture</summary>
    public sealed class NestedFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }
}

namespace Mutation.Tests.UnorderedSuite
{
    /// <summary>順を宣言しない fixture</summary>
    public sealed class OtherFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }

    /// <summary>fixture の中の順を method に宣言した fixture</summary>
    public sealed class MethodOrderedFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>順を宣言したテストの代役</summary>
        [NUnit.Framework.Order]
        public void Run() => Runs++;
    }

    /// <summary>別の class のテストに依存する MSTest の class</summary>
    [Microsoft.VisualStudio.TestTools.UnitTesting.DependsOn(typeof(Dependency))]
    public sealed class Dependent
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }

    /// <summary>ほかの class が依存する MSTest の class</summary>
    public sealed class Dependency
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }
}

namespace Mutation.Tests.SetUpScope
{
    /// <summary>順を宣言した SetUpFixture の一つ上の名前空間の fixture</summary>
    public sealed class OuterFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }
}

namespace Mutation.Tests.SetUpScope.Inner
{
    /// <summary>一つ上の名前空間の suite の中の順を宣言した SetUpFixture</summary>
    [NUnit.Framework.SetUpFixture]
    [NUnit.Framework.Order]
    public sealed class InnerSetUp
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>初期化の代役</summary>
        public void Run() => Runs++;
    }

    /// <summary>SetUpFixture の名前空間の fixture</summary>
    public sealed class InnerFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }
}

namespace Mutation.Tests.SetUpScopeSibling
{
    /// <summary>順を宣言した名前空間と名前の先頭だけが同じ別の名前空間の fixture</summary>
    public sealed class SiblingFixture
    {
        /// <summary>走った回数</summary>
        public int Runs { get; private set; }

        /// <summary>テストの代役</summary>
        public void Run() => Runs++;
    }
}
