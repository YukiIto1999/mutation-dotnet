#!/usr/bin/env bash
# テストの deps.json が載せる package の RID 別資産
# 資産の内訳(runtimes/<rid>/native の native library と runtimes/<rid>/lib の managed assembly)
# worker が自分の deps.json で起動してもテスト本来の実行と同じく資産を解決して基準のテストを通すことの検査
# host が決める AppContext の値を読むテストがテスト自身の配置を読むことの検査
# 該当するテストの例(メタデータ参照を TRUSTED_PLATFORM_ASSEMBLIES から組み立てる Roslyn のテストなど)
set -euo pipefail
if [[ $(uname -s) != Linux ]]; then
    echo 'skip: the fixture copies a Linux native library of the runtime'
    exit 0
fi
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
out=$(realpath -m "${1:-$root/output}")
rid=$(dotnet --info | awk '$1 == "RID:" {print $2; exit}')
runtime=$(dotnet --list-runtimes | awk '$1 == "Microsoft.NETCore.App" && $2 ~ /^10\./ {gsub(/\[|\]/, "", $3); print $3 "/" $2; exit}')
test -n "$rid" && test -f "$runtime/libSystem.Native.so"
mkdir -p "$root/Asset/Rid" "$root/Target" "$root/Tests" "$root/feed" "$out"
git -C "$root" init -q; printf 'bin/\nobj/\npackages/\nfeed/\n' >"$root/.gitignore"

# 名前を変えた runtime の native library を package の native 資産として使用
# 変更後の名前はテストの directory の直下にも runtime の directory にも無い名前
cp "$runtime/libSystem.Native.so" "$root/Asset/libFixtureNativeLib.so"
# fixture の package は前の走行の展開を使わず走行ごとの置き場へ展開
# テスト基盤の package の読み込み元は既定の置き場
cat >"$root/nuget.config" <<XML
<configuration>
  <config><add key="globalPackagesFolder" value="$root/packages" /></config>
  <fallbackPackageFolders><add key="shared" value="${NUGET_PACKAGES:-$HOME/.nuget/packages}" /></fallbackPackageFolders>
  <packageSources><add key="fixture" value="$root/feed" /></packageSources>
</configuration>
XML
# 同じ名前の assembly を portable の lib と RID 別の runtimes/<rid>/lib に配置(portable の版を読めば失敗)
cat >"$root/Asset/Asset.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><AssemblyName>FixtureNative</AssemblyName><PackageId>Mutation.Fixture.NativeAsset</PackageId>
    <Version>1.0.0</Version><NoWarn>\$(NoWarn);NU5100;NU5128</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <Compile Remove="Rid/**" />
    <None Include="Rid/bin/FixtureNative.dll" Pack="true" PackagePath="runtimes/$rid/lib/net10.0/" />
    <None Include="libFixtureNativeLib.so" Pack="true" PackagePath="runtimes/$rid/native/" />
  </ItemGroup>
</Project>
XML
printf 'public static class NativeProcess { public static int Id() => throw new System.PlatformNotSupportedException("the portable FixtureNative ran instead of the runtime-specific one"); }\n' >"$root/Asset/NativeProcess.cs"
printf '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>FixtureNative</AssemblyName></PropertyGroup></Project>\n' >"$root/Asset/Rid/Rid.csproj"
cat >"$root/Asset/Rid/NativeProcess.cs" <<'CS'
using System.Runtime.InteropServices;

public static class NativeProcess
{
    [DllImport("FixtureNativeLib", EntryPoint = "SystemNative_GetPid")]
    private static extern int GetPid();

    public static int Id() => GetPid();
}
CS
dotnet build "$root/Asset/Rid/Rid.csproj" -o "$root/Asset/Rid/bin" --nologo -v q
dotnet pack "$root/Asset/Asset.csproj" -o "$root/feed" --nologo -v q

printf '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n' >"$root/Target/Calc.csproj"
printf 'public static class Calc { public static int Add(int a, int b) => a + b; }\n' >"$root/Target/Calc.cs"
cat >"$root/Tests/Checks.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><IsPackable>false</IsPackable><NuGetAudit>false</NuGetAudit></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <PackageReference Include="Mutation.Fixture.NativeAsset" Version="1.0.0" />
    <ProjectReference Include="../Target/Calc.csproj" />
  </ItemGroup>
</Project>
XML
cat >"$root/Tests/NativeAssetTests.cs" <<'CS'
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;

public static class PackagedLibrary
{
    [DllImport("FixtureNativeLib", EntryPoint = "SystemNative_GetPid")]
    public static extern int GetPid();
}

public class NativeAssetTests
{
    [Fact]
    public void Native_asset_loads() => Assert.Equal(System.Environment.ProcessId + 1, Calc.Add(PackagedLibrary.GetPid(), 1));

    [Fact]
    public void Runtime_specific_assembly_loads() => Assert.Equal(System.Environment.ProcessId + 1, Calc.Add(NativeProcess.Id(), 1));

    [Fact]
    public void Trusted_assemblies_are_the_ones_this_test_loads()
    {
        var trusted = ((string)System.AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(System.IO.Path.PathSeparator);
        foreach (var type in new[] { typeof(object), typeof(Calc), typeof(NativeProcess), typeof(Assert), typeof(FactAttribute), typeof(NativeAssetTests) })
        {
            Assert.Contains(type.Assembly.Location, trusted);
        }
        // host は System.Private.CoreLib を同じパスで二度並べる
        Assert.Equal(trusted.Distinct().Count(), trusted.Select(System.IO.Path.GetFileName).Distinct(System.StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(trusted, path => System.IO.Path.GetFileName(path) == "Mutation.Worker.dll");
    }

    [Fact]
    public void Dependency_manifest_is_the_one_of_this_test() =>
        Assert.Equal(System.IO.Path.ChangeExtension(typeof(NativeAssetTests).Assembly.Location, ".deps.json"),
            ((string)System.AppContext.GetData("APP_CONTEXT_DEPS_FILES")!).Split(';')[0]);
}
CS
# 元のテストが本来の実行で通ることを先に確かめて worker の側だけの失敗を検査
dotnet test "$root/Tests/Checks.csproj" --nologo -v q
dotnet "$cli" run --project "$root/Target/Calc.csproj" --test-project "$root/Tests/Checks.csproj" --mutate Calc.cs --operators BinaryOperatorMutator --output "$out/run"
jq -e '.run.complete and ([.testFiles[].tests[]] | length == 4) and ([.files[].mutants[]] | length == 1 and .[0].status == "Killed" and (.[0].killedBy | length) >= 1)' "$out/run/reports/mutation-report.json" >/dev/null \
    || { jq '{tests: [.testFiles[].tests[]], mutants: [.files[].mutants[] | {status, killedBy, coveredBy}], run: .run}' "$out/run/reports/mutation-report.json" >&2; exit 1; }
echo 'ok: the worker resolved the assets the test deps.json declares and exposed the host properties of the test, so the baseline passed and the edit was killed'
