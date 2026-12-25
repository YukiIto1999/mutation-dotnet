#!/usr/bin/env bash
# strict の --with-baseline が、入力の閉包が同じ前回の判定を継承しつつ一部を実行し直して照合し、
# テストを書き換えて閉包が変われば何も継承しないことを、実 SDK で確かめる
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/../../../.." && pwd)
fixtures="$repo/tests/e2e/medium/verification"
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
source "$repo/tests/e2e/medium/scratch.sh"
work=$(mktemp -d)
discard_on_success "$work"
output=$(realpath -m "${1:-$work/out}")
mkdir -p "$work/src" "$output"
cp "$fixtures/Directory.Build.props" "$work/"
cp -r "$fixtures/Fixture.Target" "$fixtures/Fixture.Target.Tests" "$work/src/"
rm -rf "$work"/src/*/bin "$work"/src/*/obj

run() {
  dotnet "$cli" run --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
    --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
    --with-baseline --output "$output/run" > "$output/$1.log" 2>&1 || { tail -n 30 "$output/$1.log"; exit 1; }
  jq -r '[.files[].mutants[] | "\(.location.start.line):\(.location.start.column) \(.replacement) \(.status)"] | sort | .[]' \
    "$output/run/reports/mutation-report.json" > "$output/$1.verdicts"
}
inherited() { grep -oE '前回の保存から [0-9]+ 件の判定を継承' "$output/$1.log" | grep -oE '[0-9]+' || echo 0; }

run first
[[ $(inherited first) == 0 ]]
run second
# 継承した判定の一部を実行し直して一致を確かめ、判定は一回目と同じ
(( $(inherited second) > 0 ))
grep -q '件を実行し直して一致を確認' "$output/second.log"
diff "$output/first.verdicts" "$output/second.verdicts"
# テスト assembly を変えると入力の閉包が変わり、前回の判定を継承しない
printf '\npublic sealed class AddedLater { [Xunit.Fact] public void Passes() { } }\n' >> "$work/src/Fixture.Target.Tests/CalculatorTests.cs"
run third
grep -q '前回の保存から継承できる判定はない' "$output/third.log"
diff "$output/first.verdicts" "$output/third.verdicts"
echo 'ok: strict reused unchanged verdicts after an agreeing audit and reused nothing after a test changed'
