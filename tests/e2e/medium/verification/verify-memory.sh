#!/usr/bin/env bash
# 際限なくメモリを確保する変異を、基準実行の実測から決めた常駐メモリの上限で止め、確かめ直してから timeout とすること
# 共有 worker と被覆で選ぶ review、常駐 worker で単位をたどる strict、単体ソースの差し替えの三つの経路で、残りの変異の判定を保つこと
# 期限で止まったのでは確かめにならないので、報告の理由が上限を示すことまで見る
set -euo pipefail
if [[ $(uname -s) != Linux ]]; then
    echo 'skip: resident memory is only measured on Linux'
    exit 0
fi
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
out=$(realpath -m "${1:-$root/out}"); mkdir -p "$root/Hoard" "$root/Hoard.Tests"
cat >"$root/Directory.Build.props" <<'XML'
<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>
XML
printf '<Project Sdk="Microsoft.NET.Sdk"/>\n' >"$root/Hoard/Hoard.csproj"
# 一周で 16 MiB を書き込んで抱える。`i -= 1` の変異は終わらず、毎周の確保が実際に常駐する
# const の初期値は切替を埋め込めないので、`0 - 1` の変異は単体ソースの差し替えで判定する
cat >"$root/Hoard/Hoard.cs" <<'CS'
namespace Hoards;

public static class Hoard
{
    public static int Blocks(int count)
    {
        var kept = new List<string>();
        for (var i = 0; i < count; i += 1)
        {
            kept.Add(new string('x', 8_388_608));
        }

        return kept.Count;
    }

    public static int Filled(int count)
    {
        const int step = 0 + 1;
        var kept = new List<string>();
        for (var i = 0; i < count; i += step)
        {
            kept.Add(new string('x', 8_388_608));
        }

        return kept.Count;
    }

    public static int Total(int[] values)
    {
        var total = 0;
        foreach (var value in values)
        {
            total += value;
        }

        return total;
    }
}
CS
cat >"$root/Hoard.Tests/Hoard.Tests.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
    <ProjectReference Include="../Hoard/Hoard.csproj" />
  </ItemGroup>
</Project>
XML
cat >"$root/Hoard.Tests/HoardFacts.cs" <<'CS'
using Hoards;
using Xunit;

public class HoardFacts
{
    [Fact] public void Blocks_are_kept() => Assert.Equal(2, Hoard.Blocks(2));
    [Fact] public void Filled_blocks_are_kept() => Assert.Equal(2, Hoard.Filled(2));
    [Fact] public void Values_are_added() => Assert.Equal(3, Hoard.Total([1, 2]));
}
CS
# 行、置換、状態、上限を示す理由の有無
expected='[
    "8|i <= count|Killed|", "8|i > count|Killed|", "8|i >= count|Killed|", "8|i -= 1|Timeout|memory",
    "18|0 - 1|Timeout|memory",
    "20|i <= count|Killed|", "20|i > count|Killed|", "20|i >= count|Killed|", "20|i -= step|Timeout|memory",
    "33|total -= value|Killed|"]'
for mode in review strict; do
    dotnet "$cli" run --project "$root/Hoard/Hoard.csproj" --test-project "$root/Hoard.Tests/Hoard.Tests.csproj" \
        --operators AssignmentMutator,BinaryOperatorMutator --mode "$mode" --output "$out/$mode" >"$root/$mode.log" 2>&1 || { cat "$root/$mode.log"; exit 1; }
    report="$out/$mode/reports/mutation-report.json"
    jq -e --argjson expected "$expected" '[.files[].mutants[]
        | (.statusReason // "" | if test("^Stopped: the test process used more than [0-9]+ MiB of memory$") then "memory" else . end) as $reason
        | "\(.location.start.line)|\(.replacement)|\(.status)|\($reason)"] | sort == ($expected | sort)' "$report" >/dev/null \
        || { echo "FAIL $mode の判定が期待と違う" >&2; jq -c '.files[].mutants[] | [.location.start.line, .replacement, .status, .statusReason]' "$report" >&2; exit 1; }
    echo "ok: $mode stopped the mutants that allocate without end at the memory limit and settled the rest"
done
