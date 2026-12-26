#!/usr/bin/env bash
set -euo pipefail

fixture="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$fixture/../../../.." && pwd)"
cli="$repo/src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll"
source "$repo/tests/e2e/medium/scratch.sh"
if [[ $# == 0 ]]; then root="$(mktemp -d)"; discard_on_success "$root"; else root="$(realpath -m "$1")"; fi

for scenario in original-fail shared-pass; do
  out="$root/$scenario"; status=0
  MUTATION_FIXTURE_STATE="$scenario" dotnet "$cli" run \
    --project "$fixture/FixtureState.Target/FixtureState.Target.csproj" \
    --test-project "$fixture/FixtureState.Target.Tests/FixtureState.Target.Tests.csproj" \
    --ignore-operators LiteralMutator,MethodBodyNullifier --mode strict --evidence --output "$out" || status=$?
  report="$out/reports/mutation-report.json"
  evidence="$out/reports/$(jq -er .run.evidencePath "$report")"
  if [[ "$scenario" == original-fail ]]; then
    test "$status" = 1
    jq -se '
      any(.[]; .request.cmd == "init" and (.request | has("instruction") and .instruction == null))
      and ([.[] | select(.request.cmd == "baseline") | .request] | length == 1
        and .[0].attributeCoverage == false and (.[0].testIds | length) == 2)
      and all(.[]; .request.cmd != "run")
      and any(.[]; .response.kind == "baselined" and any(.response.tests[]; .status == "failed"))
    ' "$evidence"/*/*.jsonl >/dev/null
    jq -e '.run.state == "failed" and (.files | length) == 0 and any(.run.failureReasons[]; contains("original baseline"))' "$report" >/dev/null
  else
    test "$status" = 0
    jq -e '.run.complete and ([.testFiles[].tests[]] | length == 2)
      and ([.files[].mutants[] | select(.replacement == "value - 0") | [.status, has("coveredBy"), .killedBy]] == [["Survived", false, []]])
      and ([.files[].mutants[] | select(.replacement == "value - 1") | .status] == ["NoCoverage"])' "$report" >/dev/null
    reached="$(jq -er '.files[].mutants[] | select(.replacement == "value - 0") | .id | split(":")[-1] | tonumber' "$report")"
    unreached="$(jq -er '.files[].mutants[] | select(.replacement == "value - 1") | .id | split(":")[-1] | tonumber' "$report")"
    jq -ne --argjson reached "$reached" --argjson unreached "$unreached" '
      [inputs | . + {worker: input_filename}] | group_by(.worker) as $workers
      | map(select(.request.cmd == "baseline") | .request) as $requests
      | ($requests | map(select(.attributeCoverage == false))) as $controls
      | ($controls | length) == 2 and all($controls[]; (.testIds | length) == 2)
      and $controls[0].testIds == $controls[1].testIds
      and ([.[] | select(.response.kind == "baselined" and .response.batchMs != null) | .response] | length == 2
        and all(.[]; .batchMs > 0 and all(.tests[]; .status == "passed" and .hits == [] and .staticHits == [])))
      and ([.[] | select(.request.cmd == "serial-control")] | length) == 1
      and ([.[] | select(.response.kind == "serial-controlled") | .response.units | map(length)]) == [[2]]
      and any($workers[];
        any(.[]; .request.cmd == "init" and .request.instruction != null)
        and any(.[]; .response.kind == "baselined" and .response.batchMs != null and (.response.ambient
          | index($reached) != null and index($unreached) == null)))
      and any(.[]; .request.cmd == "step" and .request.mutantId == $reached and (.request.testIds | length) == 2)
      and any(.[]; .response.kind == "stepped" and .response.outcome == "survived" and .response.reached == true and .response.changes == [])
      and all(.[]; (.request.cmd | IN("run", "step") | not) or .request.mutantId != $unreached)
    ' "$evidence"/*/*.jsonl >/dev/null
  fi
  echo "PASS strict NUnit fixture $scenario"
done
