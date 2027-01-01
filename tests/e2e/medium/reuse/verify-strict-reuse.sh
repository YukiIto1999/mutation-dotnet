#!/usr/bin/env bash
# strict の --with-baseline は入力の閉包が同じで継承を求めなかった走行の判定も継承(単体の source で判定した変異も継承対象)
# 判定を継承しつつ一部を実行し直して照合
# テストを書き換えて閉包が変われば何も継承しないことを含めて一連の動作を実 SDK で確認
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
# 既定引数の変異は一括の織り込みに入らず単体の source で判定
cat > "$work/src/Fixture.Target/Scaling.cs" <<'EOF'
namespace Fixture.Target;

public static class Scaling
{
    public static int Scale(int value, int factor = 2 + 1) => value * factor;
}
EOF
cat > "$work/src/Fixture.Target.Tests/ScalingTests.cs" <<'EOF'
public sealed class ScalingTests
{
    [Xunit.Fact]
    public void Scales_by_the_default_factor() => Xunit.Assert.Equal(6, Fixture.Target.Scaling.Scale(2));
}
EOF

run() {
  dotnet "$cli" run --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
    --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
    "${@:2}" --output "$output/run" > "$output/$1.log" 2>&1 || { tail -n 30 "$output/$1.log"; exit 1; }
  jq -r '[.files[].mutants[] | "\(.location.start.line):\(.location.start.column) \(.replacement) \(.status)"] | sort | .[]' \
    "$output/run/reports/mutation-report.json" > "$output/$1.verdicts"
}
sources() { jq '[.files[].mutants[] | select(.engine == "source" and .status == "Killed")] | length' "$output/run/reports/mutation-report.json"; }
inherited() { grep -oE '前回の保存から [0-9]+ 件の判定を継承' "$output/$1.log" | grep -oE '[0-9]+' || echo 0; }

run first
[[ $(inherited first) == 0 ]]
(( $(sources) > 0 ))
# 成功した走行は次の走行が継承する判定だけを出力先に残し中間物を残さない扱い
[[ -s "$output/run/work/Fixture.Target/snapshot.json" && ! -e "$output/run/mutated" ]]
[[ -z $(find "$output/run" -maxdepth 1 -name 'run-*') ]]
run second --with-baseline
# 継承した判定の一部を実行し直して一致を確認(判定は一回目と同一)
(( $(inherited second) > 0 ))
grep -q '件を実行し直して一致を確認' "$output/second.log"
diff "$output/first.verdicts" "$output/second.verdicts"
(( $(sources) > 0 ))
# テスト assembly を変えると入力の閉包が変わり前回の判定を継承しない動作
printf '\npublic sealed class AddedLater { [Xunit.Fact] public void Passes() { } }\n' >> "$work/src/Fixture.Target.Tests/CalculatorTests.cs"
run third --with-baseline
grep -q '前回の保存から継承できる判定はない' "$output/third.log"
diff "$output/first.verdicts" "$output/third.verdicts"
echo 'ok: strict reused unchanged verdicts after an agreeing audit and reused nothing after a test changed'
