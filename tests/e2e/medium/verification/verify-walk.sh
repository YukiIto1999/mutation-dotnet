#!/usr/bin/env bash
# strict の証明付き共有実行が、状態を共有するテストの変異を新規 process に回し、残りを一つの常駐 worker で確定すること
# 所要時間の短い順では失敗するテストがあるとき、名簿の順で採り直した対照を根拠にすること
# 期待する判定は、全変異を新規 process で全件検査した strict の結果と同じ
set -euo pipefail
repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../.." && pwd)
cli=${MUTATION_CLI_DLL:-$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll}
fixture=$repo/tests/performance/redesign/workloads/oracle
source "$repo/tests/e2e/medium/scratch.sh"
root=$(mktemp -d); discard_on_success "$root"
out=$(realpath -m "${1:-$root/out}"); mkdir -p "$root/Oracle.Target" "$root/Oracle.Target.Tests"
cp "$fixture/Directory.Build.props" "$root/"; printf '<Project/>\n' >"$root/Directory.Packages.props"
for p in Oracle.Target Oracle.Target.Tests; do cp "$fixture/$p/$p.csproj" "$root/$p/"; done
cd "$root"
cat >Oracle.Target/Code.cs <<'CS'
namespace Pollution.Target;

public static class Switches
{
    public static int Left(int x) => x + 1;
    public static int Right(int x) => x + 1;
}

public static class Functions
{
    public static int Warm(int x) => x + 1;
    public static int Value(int x) => x + 1;
}

public static class Cache
{
    static Cache() => Saved = Functions.Value(0);
    public static readonly int Saved;
}

public static class Counter
{
    public static int Count;
    public static int Next(int step) => Count += step;
}

public static class Pure
{
    public static int Twice(int x) => x * 2;
    public static bool IsPositive(int x) => x > 0;
}

public static class Words
{
    static readonly System.Text.RegularExpressions.Regex Digits = new("[0-9]+");
    public static bool HasDigit(string text) => Digits.IsMatch(text);
    public static int Half(int x) => x / 2;
}

public static class Relay
{
    public static int Generic(int x) => x + 1;
    public static int Nested(int x) => x + 1;
    public static int Thread(int x) => x + 1;
    public static int File(int x) => x + 1;
    public static int Once(int x) => x + 1;
    public static int ClassFixture(int x) => x + 1;
    public static int CollectionFixture(int x) => x + 1;
}
CS
cat >Oracle.Target.Tests/Tests.cs <<'CS'
using Pollution.Target;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

public sealed class ByName : ITestCaseOrderer
{
    public IEnumerable<T> OrderTestCases<T>(IEnumerable<T> tests) where T : ITestCase => tests.OrderBy(t => t.TestMethod.Method.Name);
}

// A が Left の結果を保存し、B がそれを Right と照合する。Left の変異は A しか通らないが、B が検出する
// A は B より長く掛かるので、短い順の対照では B が先に走って失敗する
[TestCaseOrderer("ByName", "Oracle.Target.Tests")]
public class C
{
    static int saved; static bool ready;
    [Fact] public void A() { Thread.Sleep(500); saved = Switches.Left(0); ready = true; }
    [Fact] public void B() { Assert.True(ready); Assert.Equal(Switches.Right(0), saved); }
}

// 閉じた generic 型の static と thread ごとの値に A が保存し、B が照合する。Relay の変異は A しか通らないが、B が検出する
public static class Cell<T> { public static int Value; }
public static class Outer<T> { public static void Save(int value) => Cell<List<T>>.Value = value; }

[TestCaseOrderer("ByName", "Oracle.Target.Tests")]
public class GenericCell
{
    [Fact] public void A() => Cell<string>.Value = Relay.Generic(0);
    [Fact] public void B() => Assert.Equal(1, Cell<string>.Value);
}

[TestCaseOrderer("ByName", "Oracle.Target.Tests")]
public class NestedCell
{
    [Fact] public void A() => Outer<int>.Save(Relay.Nested(0));
    [Fact] public void B() => Assert.Equal(1, Cell<List<int>>.Value);
}

[TestCaseOrderer("ByName", "Oracle.Target.Tests")]
public class ThreadCell
{
    static readonly ThreadLocal<int> Value = new(trackAllValues: true);
    [Fact] public void A() => Value.Value = Relay.Thread(0);
    [Fact] public void B() => Assert.Contains(1, Value.Values);
}

// 状態の指紋が見ない directory。テストの配備先の一つ上に置く
public static class Unseen
{
    public static string At(string name) => Path.Combine(Path.GetDirectoryName(typeof(Unseen).Assembly.Location)!, "..", name);
}

// 指紋に見えない file を介して A の書いた値を B が照合する。Relay.File の変異は A しか通らず状態も戻って見えるが、B が検出する
[TestCaseOrderer("ByName", "Oracle.Target.Tests")]
public class FileCell
{
    static readonly string Saved = Unseen.At("saved.txt");
    [Fact] public void A() => File.WriteAllText(Saved, Relay.File(0).ToString());
    [Fact] public void B() => Assert.Equal("1", File.ReadAllText(Saved));
}

// 指紋に見えない file のために process で一度しか成功しない。Relay.Once の値は照合しないので、その変異は生存する
public class OncePerProcess
{
    [Fact] public void Runs_once()
    {
        _ = Relay.Once(0);
        using var marker = new FileStream(Unseen.At($"marker-{Environment.ProcessId}"), FileMode.CreateNew);
    }
}

// fixture の instance に A が保存し、B が照合する。fixture を共有するテストを一つの単位で走らせるので、常駐 worker で検出する
public sealed class Box { public int Value; }

[TestCaseOrderer("ByName", "Oracle.Target.Tests")]
public class ClassBox(Box box) : IClassFixture<Box>
{
    [Fact] public void A() => box.Value = Relay.ClassFixture(0);
    [Fact] public void B() => Assert.Equal(1, box.Value);
}

[CollectionDefinition("boxed")] public class Boxed : ICollectionFixture<Box>;
[Collection("boxed")] public class CollectionBoxA(Box box) { [Fact] public void Saves() => box.Value = Relay.CollectionFixture(0); }
[Collection("boxed")] public class CollectionBoxB(Box box) { [Fact] public void Reads() => Assert.Equal(1, box.Value); }

// 型の初期化で保存した値と直接の呼び出しが一致する。Value の変異は両辺を変えるので生存する
public class Agreement
{
    [Fact] public void Cached_and_direct_call_agree() { _ = Functions.Warm(0); Assert.Equal(Cache.Saved, Functions.Value(0)); }
}

// 実行のたびに共有の数を進める
public class Counting
{
    [Fact] public void Advances() { Assert.True(Counter.Next(1) > 0); }
}

public class PureFacts
{
    [Fact] public void Twice_doubles() => Assert.Equal(4, Pure.Twice(2));
    [Fact] public void Positive() => Assert.True(Pure.IsPositive(3));
}

// 照合で正規表現の作業用の cache が埋まっても、状態の変化とはみなさない
public class WordFacts
{
    [Fact] public void Digit_and_half() { Assert.True(Words.HasDigit("a1")); Assert.Equal(2, Words.Half(4)); }
}
CS
dotnet "$cli" run --project Oracle.Target/Oracle.Target.csproj --test-project Oracle.Target.Tests/Oracle.Target.Tests.csproj \
    --mode strict --operators BinaryOperatorMutator,AssignmentMutator --evidence --output "$out" >"$root/run.log" 2>&1 || { cat "$root/run.log"; exit 1; }
report="$out/reports/mutation-report.json"
evidence="$out/reports/$(jq -er .run.evidencePath "$report")"
jq -e '[.files[].mutants[] | "\(.location.start.line)|\(.replacement)|\(.status)"] | sort == ([
    "5|x - 1|Killed", "6|x - 1|Killed", "11|x - 1|Survived", "12|x - 1|Survived", "24|Count -= step|Killed",
    "29|x / 2|Killed", "30|x >= 0|Survived", "30|x <= 0|Killed", "30|x < 0|Killed", "37|x * 2|Killed",
    "42|x - 1|Killed", "43|x - 1|Killed", "44|x - 1|Killed",
    "45|x - 1|Killed", "46|x - 1|Survived", "47|x - 1|Killed", "48|x - 1|Killed"] | sort)' "$report" >/dev/null || { jq -c '[.files[].mutants[] | "\(.location.start.line)|\(.replacement)|\(.status)"]' "$report"; exit 1; }
id() { jq -er --argjson line "$1" --arg replacement "$2" \
    '.files[].mutants[] | select(.location.start.line == $line and .replacement == $replacement) | .id | split(":")[-1] | tonumber' "$report"; }
# 状態を書き換えるテスト (C.A、Counting) と型の初期化の中だけが通る変異は新規 process で全件を検査し、純粋な関数の変異は常駐 worker の一件ずつの実行で確定する
# 正規表現を使うテスト (WordFacts) の変異も常駐 worker で確定する
# fixture を介して検出する変異も、fixture を共有するテストの単位で確定する
# 指紋に見えない状態を通す変異は、常駐 worker での扱いを後の不活性の実行の失敗で取り下げ、新規 process で検査し直す
jq -ne --argjson left "$(id 5 'x - 1')" --argjson value "$(id 12 'x - 1')" --argjson counter "$(id 24 'Count -= step')" \
    --argjson twice "$(id 29 'x / 2')" --argjson positive "$(id 30 'x >= 0')" --argjson half "$(id 37 'x * 2')" \
    --argjson file "$(id 45 'x - 1')" --argjson once "$(id 46 'x - 1')" \
    --argjson class_fixture "$(id 47 'x - 1')" --argjson collection_fixture "$(id 48 'x - 1')" '
    [inputs | . + {worker: input_filename}] | group_by([.worker, .seq]) | map(add)
    | [.[] | .request | select(.cmd == "run") | .mutantId] as $isolated
    | [.[] | .request | select(.cmd == "step" and .mutantId >= 0) | .mutantId] as $stepped
    | ([.[] | select(.request.cmd == "serial-control") | [.request.costsMs != null, .response.kind]] | sort)
        == [[false, "serial-controlled"], [true, "failed"]]
      and ($isolated | index($left) and index($value) and index($counter))
      and ([$twice, $positive, $half, $class_fixture, $collection_fixture]
        | all(. as $settled | ($stepped | index($settled)) and ($isolated | index($settled) == null)))
      and ($stepped | index($left) == null)
      and ([$file, $once] | all(. as $refuted | ($stepped | index($refuted)) and ($isolated | index($refuted))))' "$evidence"/*/*.jsonl >/dev/null
echo "PASS strict certified walk isolates state-sharing tests and settles the rest in one worker"
