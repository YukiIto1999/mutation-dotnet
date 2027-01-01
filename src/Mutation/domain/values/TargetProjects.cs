namespace Mutation.Domain;

/// <summary>変異対象とテストの project の特定</summary>
/// <param name="ProjectPath">変異対象 project の csproj の絶対 path</param>
/// <param name="TestProjectPath">テスト project の csproj の絶対 path</param>
/// <param name="Configuration">build 構成の名前</param>
/// <param name="TargetFramework">
/// テスト project の target framework の名前
/// 不在ならテスト project が一つの target framework だけを持つときにそれを使用
/// </param>
public sealed record TargetProjects(
    string ProjectPath,
    string TestProjectPath,
    string Configuration,
    string? TargetFramework = null
);
