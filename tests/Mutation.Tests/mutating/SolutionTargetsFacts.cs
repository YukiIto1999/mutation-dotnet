using Mutation.Infrastructure.Msbuild;
using TUnit.Core;

namespace Mutation.Tests;

/// <summary>solution の評価から変異の対象とテストの組を選ぶ規則の検査</summary>
public sealed class SolutionTargetsFacts
{
    /// <summary>テストが直接参照する solution 内の非テストだけを組にし、テストの補助にテストの印があれば対象にしないこと</summary>
    /// <returns>検査の完了</returns>
    [Test]
    public async Task Tests_pair_with_the_production_projects_they_reference_directly()
    {
        SolutionTargets.Evaluation[] evaluated =
        [
            Evaluated("/s/Core.csproj", isTest: false),
            Evaluated("/s/App.csproj", isTest: false, "/s/Core.csproj"),
            Evaluated("/s/Testing.csproj", isTest: true),
            Evaluated("/s/AppTests.csproj", isTest: true, "/s/App.csproj", "/s/Testing.csproj", "/outside/Shared.csproj", "/s/App.csproj"),
            Evaluated("/s/CoreTests.csproj", isTest: true, "/s/Core.csproj", "/s/App.csproj"),
        ];

        var pairs = SolutionTargets.Pairs(evaluated);

        await Assert
            .That(pairs)
            .IsEquivalentTo([("/s/App.csproj", "/s/AppTests.csproj"), ("/s/Core.csproj", "/s/CoreTests.csproj"), ("/s/App.csproj", "/s/CoreTests.csproj")]);
    }

    /// <summary>評価できた project の結果</summary>
    private static SolutionTargets.Evaluation Evaluated(string path, bool isTest, params string[] references) => new(path, isTest, references, [], null);
}
