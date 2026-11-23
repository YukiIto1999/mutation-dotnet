
namespace Mutation.Domain;

/// <summary>同じ対象 project と構成と target framework の指定を、別々のテスト suite で検査する対象の組</summary>
/// <param name="Name">束ねた結果を報告で指す名前</param>
/// <param name="Members">走行の対象の列での、組に入る対象の位置。並べた順</param>
public sealed record SuiteGroup(string Name, IReadOnlyList<int> Members);
