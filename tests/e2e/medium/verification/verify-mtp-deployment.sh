#!/usr/bin/env bash
# Use the real MTP application's CLR setting and assembly table during both discovery and execution.
set -euo pipefail
if [[ $(uname -s) != Linux ]]; then
    echo 'skip: the MTP deployment mount is Linux-only'
    exit 0
fi
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
if [[ ! -v MUTATION_MTP_BWRAP ]]; then
    MUTATION_MTP_BWRAP=$(command -v bwrap) || { echo 'MTP deployment verification requires bubblewrap on Linux' >&2; exit 1; }
fi
[[ $MUTATION_MTP_BWRAP = /* && -f $MUTATION_MTP_BWRAP && -x $MUTATION_MTP_BWRAP ]] || { echo 'MUTATION_MTP_BWRAP must name an executable absolute path' >&2; exit 1; }
export MUTATION_MTP_BWRAP
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
out=$(realpath -m "${1:-$root/output}")
mkdir -p "$root/Target" "$root/Tests" "$out"
git -C "$root" init -q; printf 'bin/\nobj/\n' >"$root/.gitignore"
printf '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n' >"$root/Target/Calc.csproj"
printf 'public static class Calc { public static int Add(int a, int b) => a + b; }\n' >"$root/Target/Calc.cs"
cat >"$root/Target/Origin.cs" <<'CS'
public static class Origin
{
    public static readonly string Initializer = System.Reflection.MethodBase.GetCurrentMethod()!.Name;
}
CS
cat >"$root/Tests/Checks.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><NuGetAudit>false</NuGetAudit></PropertyGroup>
  <ItemGroup><PackageReference Include="TUnit" Version="1.53.0"/><ProjectReference Include="../Target/Calc.csproj"/><RuntimeHostConfigurationOption Include="Fixture.MtpDeployment" Value="enabled"/><FrameworkReference Include="Microsoft.AspNetCore.App"/></ItemGroup>
</Project>
XML
cat >"$root/Tests/Suite.cs" <<'CS'
public class Suite
{
    public static IEnumerable<int> Rows()
    {
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        if (Origin.Initializer != ".cctor")
            throw new InvalidOperationException($"Static initialization moved to {Origin.Initializer}");
        var deployed = Path.Combine(AppContext.BaseDirectory, "Calc.dll");
        if (!Equals(AppContext.GetData("Fixture.MtpDeployment"), "enabled") || !paths.Contains(deployed) || typeof(Calc).Assembly.Location != deployed)
            throw new InvalidOperationException("Not running the application from its declared deployment");
        if (Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString("/a", "b", "1") != "/a?b=1")
            throw new InvalidOperationException("The shared framework declared by the test application is unavailable");
        yield return 4;
    }
    [Test, MethodDataSource(nameof(Rows))]
    public async Task Combines(int a) => await Assert.That(Calc.Add(a, 2)).IsEqualTo(6);
}
CS
dotnet "$cli" run --project "$root/Target/Calc.csproj" --test-project "$root/Tests/Checks.csproj" --configuration Debug --mutate Calc.cs --operators BinaryOperatorMutator --mode strict --detection-matrix --output "$out/run"
jq -e '([.testFiles[].tests[]] | length == 1) and ([.files[].mutants[]] | length == 1 and .[0].status == "Killed" and .[0].testsCompleted == 1 and .[0].matrixComplete and (.[0].killedBy|length==1))' "$out/run/reports/mutation-report.json" >/dev/null
dotnet "$root/Tests/bin/Debug/net10.0/Checks.dll" --no-ansi --no-progress --results-directory "$out/original"
echo 'ok: the native deployment discovered the control UID, killed the edit and left the original application passing'
