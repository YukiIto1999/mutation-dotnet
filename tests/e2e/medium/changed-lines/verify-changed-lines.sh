#!/usr/bin/env bash
# 一時 repository に置いた検証フィクスチャへ run --since と changed-lines を通して変わった行の判定と終了コードを照合
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../../../.." && pwd)"
fixture_dir="$repo_root/tests/e2e/medium/verification"
cli="$repo_root/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"

source "$repo_root/tests/e2e/medium/scratch.sh"
work="$(mktemp -d)"
discard_on_success "$work"
mkdir -p "$work/src"
cp "$fixture_dir/Directory.Build.props" "$work/"
cp -r "$fixture_dir/Fixture.Target" "$fixture_dir/Fixture.Target.Tests" "$work/src/"
rm -rf "$work"/src/*/bin "$work"/src/*/obj
printf 'bin/\nobj/\nout/\n' > "$work/.gitignore"

# git の hook の中から起動されても一時 repository だけを操作するように呼び出し元の repository を指す環境変数を外す処理
mapfile -t repository_variables < <(git rev-parse --local-env-vars)
unset "${repository_variables[@]}"

# 基点の commit は hook を起こさない commit-tree で作成し利用者の git 設定はそのまま使用
export GIT_AUTHOR_NAME=fixture GIT_AUTHOR_EMAIL=fixture@example.invalid
export GIT_COMMITTER_NAME=fixture GIT_COMMITTER_EMAIL=fixture@example.invalid
git -C "$work" init -q
git -C "$work" add -A
base="$(git -C "$work" commit-tree -m base "$(git -C "$work" write-tree)")"

# 生存する 11 行目の書き換えと project の subdirectory に置く未追跡で未被覆のファイル
calculator="$work/src/Fixture.Target/Calculator.cs"
sed -i '11s|$| // changed|' "$calculator"
cat > "$work/src/Fixture.Target/Extra.cs" <<'EOF'
namespace Fixture.Target;

public static class Extra
{
    public static int Triple(int a) => a * 3;
}
EOF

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

judge() {
  local since="$1" report="${2:-$work/out/reports/mutation-report.json}"
  (cd "$work" && dotnet "$cli" changed-lines --report "$report" --since "$since" > "$work/stdout" 2> "$work/stderr") \
    && echo 0 || echo $?
}

dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --since "$base" --output "$work/out" > "$work/run.log" 2>&1 \
  || { echo "FAIL run --since"; tail -20 "$work/run.log"; exit 1; }

check "未検出あり の終了コード" 2 "$(judge "$base")"
check "変わった 11 行目の生存" 1 "$(grep -c '^src/Fixture.Target/Calculator.cs:11:[0-9]* Survived ' "$work/stdout" || true)"
check "未追跡ファイルの未被覆" 1 "$(grep -c '^src/Fixture.Target/Extra.cs:5:[0-9]* NoCoverage ' "$work/stdout" || true)"
check "変わっていない 9 行目の未被覆" 0 "$(grep -c 'Calculator.cs:9:' "$work/stdout" || true)"

dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --since "$base" --changed-lines --output "$work/out-lines" > "$work/run-lines.log" 2>&1 \
  || { echo "FAIL run --changed-lines"; tail -20 "$work/run-lines.log"; exit 1; }
lines_report="$work/out-lines/reports/mutation-report.json"
check "変更行だけの生成" 2 "$(jq '[.files[].mutants[]] | length' "$lines_report")"
check "未変更行の変異なし" 0 "$(jq '[.files[] | .mutants[] | select(.location.start.line == 9)] | length' "$lines_report")"
check "変更行の未検出は gate で失敗" 2 "$(judge "$base" "$lines_report")"
check "変更行の生存" 1 "$(grep -c '^src/Fixture.Target/Calculator.cs:11:[0-9]* Survived ' "$work/stdout" || true)"
check "未追跡ファイルの未被覆" 1 "$(grep -c '^src/Fixture.Target/Extra.cs:5:[0-9]* NoCoverage ' "$work/stdout" || true)"

# 変更行の変異が全て Pending で未検出がなければ合格にも未検出にもならず判定の外に残った影響範囲を失敗の説明に付記
pending_report="$work/pending-report.json"
jq '.files |= map_values(.mutants |= map(.status = "Pending"))
  | .run.selection = [{target: "Fixture.Target", scope: "changed-lines", reasons: [], unanalysed: [{relation: "test-changed", paths: ["tests/CalculatorTests.cs"]}]}]' \
  "$lines_report" > "$pending_report"
check "Pending だけの変更行の終了コード" 1 "$(judge "$base" "$pending_report")"
check "Pending だけの失敗の説明" 1 "$(grep -c '判定が確定しておらず' "$work/stderr" || true)"
check "Pending だけの失敗に残る未分析の影響範囲" 1 "$(grep -c '^未分析の影響範囲 Fixture.Target: test-changed 1 件' "$work/stderr" || true)"

if dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --changed-lines --output "$work/out-no-base" > "$work/run-no-base.log" 2>&1; then
  check "基点なしの run が失敗" 1 0
else
  check "基点なしの run の終了コード" 1 "$?"
fi
if dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --since no-such-ref --changed-lines --output "$work/out-bad-base" > "$work/run-bad-base.log" 2>&1; then
  check "無効な基点の run が失敗" 1 0
else
  check "無効な基点の run の終了コード" 1 "$?"
fi
check "無効な基点の失敗理由" 0 "$(grep -q 'no-such-ref' "$work/run-bad-base.log" && echo 0 || echo 1)"

# git の hook の中で GIT_DIR で export されるのは呼び出し元の repository
# その値に引かれずに読むのは報告の repository
check "呼び出し元の GIT_DIR の下での終了コード" 2 "$(GIT_DIR="$(git -C "$repo_root" rev-parse --absolute-git-dir)" judge "$base")"

# 基点を今の内容へ進めた後の書き換えは検出される 5 行目と 20 行目だけに限定
git -C "$work" add -A
next="$(git -C "$work" commit-tree -p "$base" -m next "$(git -C "$work" write-tree)")"
sed -i -e '5s|$| // changed|' -e '20s|$| // changed|' "$calculator"
check "検出だけ の終了コード" 0 "$(judge "$next")"
check "検出だけ の要約" 1 "$(grep -c '未検出 0 件' "$work/stdout" || true)"

check "解決できない基点 の終了コード" 1 "$(judge no-such-ref)"
check "解決できない基点 の説明" 1 "$(grep -c -- '--since の差分を解決できない' "$work/stderr" || true)"
check "報告なし の終了コード" 1 "$(judge "$next" "$work/missing.json")"

git -C "$work" add -A
empty_base="$(git -C "$work" commit-tree -p "$next" -m empty-base "$(git -C "$work" write-tree)")"
sed -i '2s|$| // changed|' "$calculator"
dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --since "$empty_base" --changed-lines --output "$work/out-empty" > "$work/run-empty.log" 2>&1 \
  || { echo "FAIL run with zero mutants"; tail -20 "$work/run-empty.log"; exit 1; }
check "変異不能行の生成 0 件" 0 "$(jq '.counters.mutants' "$work/out-empty/reports/timings.json")"
check "変異不能行の走行は全件の判定が確定した完了" completed "$(jq -r '.run.state' "$work/out-empty/reports/mutation-report.json")"
check "変異不能行の gate 成功" 0 "$(judge "$empty_base" "$work/out-empty/reports/mutation-report.json")"

# commit 済みのファイルを内容を変えずに移動すると移動先の全行が変わった行になり生成と gate の両方が拾う挙動
git -C "$work" add -A
moved_base="$(git -C "$work" commit-tree -p "$empty_base" -m moved-base "$(git -C "$work" write-tree)")"
mkdir -p "$work/src/Fixture.Target/moved"
git -C "$work" mv src/Fixture.Target/Calculator.cs src/Fixture.Target/moved/Calculator.cs
dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --since "$moved_base" --changed-lines --output "$work/out-moved" > "$work/run-moved.log" 2>&1 \
  || { echo "FAIL run with a moved file"; tail -20 "$work/run-moved.log"; exit 1; }
calculator_mutants() {
  jq '[.files | to_entries[] | select(.key | endswith("Calculator.cs")) | .value.mutants[]] | length' "$1"
}
check "移動したファイルの全行の生成" "$(calculator_mutants "$work/out/reports/mutation-report.json")" \
  "$(calculator_mutants "$work/out-moved/reports/mutation-report.json")"
check "移動したファイルの未検出は gate で失敗" 2 "$(judge "$moved_base" "$work/out-moved/reports/mutation-report.json")"
check "移動したファイルの生存" 1 "$(grep -c '^src/Fixture.Target/moved/Calculator.cs:11:[0-9]* Survived ' "$work/stdout" || true)"

# build が失敗した走行は同じ出力の成功した報告を失敗の報告に置き換えその報告は変更行の合格にならない扱い
printf 'this does not compile\n' > "$work/src/Fixture.Target/Broken.cs"
if dotnet "$cli" run \
  --project "$work/src/Fixture.Target/Fixture.Target.csproj" \
  --test-project "$work/src/Fixture.Target.Tests/Fixture.Target.Tests.csproj" \
  --since "$moved_base" --changed-lines --output "$work/out-moved" > "$work/run-broken.log" 2>&1; then
  check "build が失敗する run が失敗" 1 0
else
  check "build が失敗する run の終了コード" 1 "$?"
fi
rm "$work/src/Fixture.Target/Broken.cs"
broken_report="$work/out-moved/reports/mutation-report.json"
check "build の失敗で置き換わった報告の状態" failed "$(jq -r '.run.state' "$broken_report")"
check "build の失敗で置き換わった報告は完了でない" false "$(jq '.run.complete' "$broken_report")"
check "build の失敗で置き換わった報告に前の変異が残らない" 0 "$(jq '[.files[].mutants[]] | length' "$broken_report")"
check "失敗した走行の報告は gate の合格にならない" 1 "$(judge "$moved_base" "$broken_report")"
check "失敗した走行の報告の説明" 1 "$(grep -c '失敗した走行の報告' "$work/stderr" || true)"

exit "$fail"
