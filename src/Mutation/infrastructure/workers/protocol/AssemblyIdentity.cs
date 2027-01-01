namespace Mutation.Protocol;

/// <summary>worker が使った assembly の素性</summary>
/// <param name="Path">assembly の絶対 path</param>
/// <param name="Mvid">assembly の module version id(build ごとに変わる値)</param>
public sealed record AssemblyIdentity(string Path, Guid Mvid);
