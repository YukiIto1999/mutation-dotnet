#!/usr/bin/env bash
# solution を pack して一つの .NET tool package になることと、その中身を確かめる
# 一時 directory の local tool manifest へ導入し、worker の path を渡さずに検証フィクスチャへ実行して既知の判定と照合する
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../../../.." && pwd)"
fixture_source="$repo_root/tests/e2e/medium/verification"
source "$repo_root/tests/e2e/medium/contention.sh"
source "$repo_root/tests/e2e/medium/scratch.sh"
work="$(mktemp -d)"
discard_on_success "$work"

fail=0
check() {
  local label="$1" expected="$2" actual="$3"
  if [ "$expected" = "$actual" ]; then
    echo "ok   $label = $actual"
  else
    echo "FAIL $label expected=$expected actual=$actual"
    fail=1
  fi
}

# solution 全体を pack し、tool の package だけが出ることを確かめる
dotnet pack "$repo_root/Mutation.slnx" -c Release -o "$work/feed"
packages=()
for candidate in "$work"/feed/*.nupkg; do
  if [ -e "$candidate" ]; then packages+=("$candidate"); fi
done
check "packages produced by the solution" 1 "${#packages[@]}"
[ "${#packages[@]}" -eq 1 ] || exit 1
package="${packages[0]}"
package_name="$(basename "$package" .nupkg)"
check "package id" mutation-dotnet "${package_name%%.[0-9]*}"
version="${package_name#mutation-dotnet.}"
# 版の出所は CHANGELOG.md の最新のリリースの節
release="$(sed -n 's/^## \[\([0-9]*\.[0-9]*\.[0-9]*\)\].*/\1/p' "$repo_root/CHANGELOG.md" | head -n 1)"
check "package version" "$release" "$version"

# 共有の package cache に同じ版が残っていると、今回の pack ではない中身を導入しかねない。導入と実行は空の cache に閉じる
# フィクスチャの restore だけは共有の cache を読み取り専用の fallback として使い、download を避ける
shared_packages="$(dotnet nuget locals global-packages --list | sed -n 's/^global-packages: //p')"
test -d "$shared_packages"
cat > "$work/tool-feed.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="mutation-dotnet-e2e" value="$work/feed" />
  </packageSources>
</configuration>
EOF

mkdir -p "$work/fixture" "$work/.config"
cp -R "$fixture_source/Directory.Build.props" "$fixture_source/Fixture.Target" "$fixture_source/Fixture.Target.Tests" "$work/fixture/"
rm -rf "$work"/fixture/*/bin "$work"/fixture/*/obj
cat > "$work/fixture/nuget.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <fallbackPackageFolders>
    <add key="shared" value="$shared_packages" />
  </fallbackPackageFolders>
</configuration>
EOF

export NUGET_PACKAGES="$work/packages"
export DOTNET_CLI_HOME="$work/home"
printf '{ "version": 1, "isRoot": true, "tools": {} }\n' > "$work/.config/dotnet-tools.json"
(cd "$work" && dotnet tool install --local mutation-dotnet --version "$version" --configfile "$work/tool-feed.config")

# 導入した tool の中身。CLI と worker が別の directory で、それぞれ自分の依存だけを持つ
# NuGet は package の展開先の版を小文字で置く
tool_root="$work/packages/mutation-dotnet/$(printf '%s' "$version" | tr '[:upper:]' '[:lower:]')/tools/net10.0/any"
present() { if [ -e "$tool_root/$1" ]; then echo present; else echo absent; fi; }
check "tool settings"              present "$(present DotnetToolSettings.xml)"
check "command name"               dotnet-mutation "$(sed -n 's/.*Command Name="\([^"]*\)".*/\1/p' "$tool_root/DotnetToolSettings.xml")"
check "cli assembly"               present "$(present Mutation.Cli.dll)"
check "cli runtimeconfig"          present "$(present Mutation.Cli.runtimeconfig.json)"
check "engine assembly"            present "$(present Mutation.dll)"
check "worker assembly"            present "$(present worker/Mutation.Worker.dll)"
check "worker deps"                present "$(present worker/Mutation.Worker.deps.json)"
check "worker runtimeconfig"       present "$(present worker/Mutation.Worker.runtimeconfig.json)"
check "worker test runner"         present "$(present worker/xunit.runner.utility.netcoreapp10.dll)"
check "worker apphost"             absent  "$(present worker/Mutation.Worker)"
check "flat worker assembly"       absent  "$(present Mutation.Worker.dll)"
check "flat worker deps"           absent  "$(present Mutation.Worker.deps.json)"
check "flat worker test runner"    absent  "$(present xunit.runner.utility.netcoreapp10.dll)"
check "flat vstest object model"   absent  "$(present Microsoft.VisualStudio.TestPlatform.ObjectModel.dll)"
check "engine inside worker"       absent  "$(present worker/Mutation.dll)"
check "compiler inside worker"     absent  "$(present worker/Microsoft.CodeAnalysis.dll)"
check "compiler probe assembly"    present "$(present compiler/Mutation.CompilerProbe.dll)"
check "compiler probe deps"        present "$(present compiler/Mutation.CompilerProbe.deps.json)"
check "compiler probe runtimeconfig" present "$(present compiler/Mutation.CompilerProbe.runtimeconfig.json)"
check "roslyn inside probe"        absent  "$(present compiler/Microsoft.CodeAnalysis.dll)"
check "doc xml files"              0 "$(find "$tool_root" -name '*.xml' ! -name DotnetToolSettings.xml | wc -l | tr -d ' ')"
check "test assemblies"            0 "$(find "$tool_root" \( -name 'Mutation.Tests*' -o -name 'Mutation.ScriptedWorker*' -o -name 'TUnit*' -o -name 'CsCheck*' \) | wc -l | tr -d ' ')"
tool_version="$(cd "$work" && dotnet mutation --version)"
check "tool version" "$release" "${tool_version%%+*}"

# 導入した tool の実行。worker の path も host も渡さない
output_dir="$work/output"
# shellcheck disable=SC2120 # 走らせ直しで settle_contended が引数を渡す
run_tool() {
  (cd "$work" && dotnet mutation run \
    --project "$work/fixture/Fixture.Target/Fixture.Target.csproj" \
    --test-project "$work/fixture/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
    --output "$output_dir" "$@")
}
status=0
run_tool || status=$?
[ "$status" = 0 ] || [ "$status" = 3 ] || exit "$status"
# 走らせ直しは確定した判定を継承し、競合で未判定の変異だけを判定する
settle_contended "$output_dir" run_tool --with-baseline

timings="$output_dir/reports/timings.json"
check "mutants total"   19 "$(jq '.counters.mutants' "$timings")"
check "Killed"          15 "$(jq '.counters.byStatus.Killed // 0' "$timings")"
check "Survived"         1 "$(jq '.counters.byStatus.Survived // 0' "$timings")"
check "NoCoverage"       1 "$(jq '.counters.byStatus.NoCoverage // 0' "$timings")"
check "Timeout"          2 "$(jq '.counters.byStatus.Timeout // 0' "$timings")"
check "CompileError"     0 "$(jq '.counters.byStatus.CompileError // 0' "$timings")"
check "Pending"          0 "$(jq '.counters.byStatus.Pending // 0' "$timings")"
check "sarif tool version" "$release" "$(jq -r '.runs[0].tool.driver.semanticVersion' "$output_dir/reports/mutation-report.sarif")"

exit "$fail"
