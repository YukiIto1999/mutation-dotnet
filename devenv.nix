{ pkgs, ... }:

let
  # 一走行の上限(秒)。終わらない走行と資源の占有を止めるためだけに置き、時間の目標にしない。上限で取り消した走行は合格にしない
  # timeout は command を自分の process group で走らせ、端末の中断はその group に届かないので、受けた中断を渡す。
  # 起動の前に trap を置き、起動の途中で受けた中断も、起動の直後に渡す
  runLimited = pkgs.writeShellScript "run-limited" ''
    seconds=$1
    shift
    pid=
    interrupted=0
    trap 'interrupted=1; [ -z "$pid" ] || kill -TERM "$pid" 2>/dev/null' INT TERM HUP
    ${pkgs.coreutils}/bin/timeout --kill-after=30 "$seconds" "$@" &
    pid=$!
    if [ "$interrupted" = 1 ]; then
      kill -TERM "$pid" 2>/dev/null
    fi
    status=0
    wait "$pid" || status=$?
    if [ "$interrupted" = 1 ]; then
      wait "$pid" 2>/dev/null
      status=130
    fi
    # timeout は監視する子が終わると猶予の KILL を待たずに終わり、TERM を受けても準備を続ける子孫が残りうる。
    # timeout は自分の process group を作るので、上限か中断で止めた走行は、猶予の 30 秒の後に group に残った子孫を止める
    if [ "$status" -eq 124 ] || [ "$status" -eq 137 ] || [ "$status" -eq 130 ]; then
      for _ in $(${pkgs.coreutils}/bin/seq 30); do
        kill -0 -- "-$pid" 2>/dev/null || break
        ${pkgs.coreutils}/bin/sleep 1
      done
      kill -KILL -- "-$pid" 2>/dev/null
    fi
    exit "$status"
  '';
  limit = seconds: "${runLimited} ${toString seconds}";
  # 分析は受入と作業中の確認より低い優先度で走らせる
  lowPriority = "${pkgs.coreutils}/bin/nice -n 19";

  # HEAD の commit を用途ごとの専用の worktree($DEVENV_STATE/<用途>/mutation-dotnet)へ取り出し、その中の devenv で候補自身の入口を走らせる
  # $1 は用途の名前、残りは入口と引数。作業木の未 commit の変更は含めず、走行の間も作業木で作業を続けられる
  # build は隣の typemodeling-dotnet を相対の path で参照するので、worktree と同じ親へ、typemodeling-dotnet の最新の release(main)の clone を置く。
  # 隣の live checkout では、作業中の版が結果を左右し、別の作業の build と clean が走行の途中で参照先の assembly を消す。
  # 版を固定すると、隣で進んだ版との食い違いが現れない
  # worktree と clone は走行をまたいで使い回して build の続きを使い、追跡外で無視されない file は走行の前に消す
  # 二つの走行が同じ worktree を同時に使わないよう、repository の錠を用途ごとに取る。走行が残す build の server が錠を持ち続けないよう、錠は子へ渡さない
  runApart = pkgs.writeShellScript "run-apart" ''
    set -euo pipefail
    purpose=$1
    shift
    candidate=$(git rev-parse --verify 'HEAD^{commit}')
    common=$(git rev-parse --path-format=absolute --git-common-dir)
    exec 9> "$common/mutation-$purpose.lock"
    if ! ${pkgs.util-linux}/bin/flock --nonblock 9; then
      echo "$1: 同じ専用の worktree を使う別の走行の終わりを待つ" >&2
      ${pkgs.util-linux}/bin/flock 9
    fi
    tree="$DEVENV_STATE/$purpose/mutation-dotnet"
    upstream="$DEVENV_STATE/$purpose/typemodeling-dotnet"
    if [ ! -e "$upstream/.git" ]; then
      rm -rf "$upstream"
      mkdir -p "$(dirname "$upstream")"
      git clone --quiet --branch main --single-branch "$(git -C "$DEVENV_ROOT/../typemodeling-dotnet" remote get-url origin)" "$upstream"
    fi
    git -C "$upstream" fetch --quiet origin main
    release=$(git -C "$upstream" rev-parse --verify 'FETCH_HEAD^{commit}')
    git -C "$upstream" checkout --quiet --detach --force "$release"
    git -C "$upstream" clean -ffdq
    git worktree prune
    [ -e "$tree/.git" ] || git worktree add --quiet --detach "$tree" "$candidate"
    git -C "$tree" checkout --quiet --detach --force "$candidate"
    git -C "$tree" clean -ffdq
    echo "$1: HEAD の commit $candidate を $tree で、typemodeling-dotnet の最新の release $release の隣で走らせる"
    cd "$tree"

    # 錠は走行が終わるまで持つので exec にせず、受けた中断を渡して終わりを待つ
    pid=
    trap '[ -z "$pid" ] || kill -TERM "$pid" 2>/dev/null' INT TERM HUP
    devenv shell -- "$@" 9>&- &
    pid=$!
    status=0
    wait "$pid" || status=$?
    while kill -0 "$pid" 2>/dev/null; do
      status=0
      wait "$pid" || status=$?
    done
    exit "$status"
  '';

  # analyzer 込みの build と Small のテスト。実際の SDK の build を使う Medium のテストは受入で走らせる
  verifySteps = pkgs.writeShellScript "verify-steps" ''
    set -euo pipefail

    dotnet build Mutation.slnx
    dotnet tests/Mutation.Tests/bin/Debug/net10.0/Mutation.Tests.dll --no-ansi --disable-logo --no-progress --treenode-filter "/*/*/*/*[Category!=Medium]"
  '';

  # 受入の中身。作業中の確認の中身と、実際の SDK の build を使う Medium のテストと、fixture の repository へ CLI を走らせる E2E の suite
  # suite は順に走らせる。suite どうしが build の出力と fixture の作業場所を共有しないことを確かめていないので、並列にも、変更の影響での選択にもしない。
  # 影響で選ばないので受入はこの全量を一回として走らせ、選択の見逃しを照らす全量回帰を別に持たない
  # 開始と終了で、作業木が送る候補(HEAD)と同じであることを確かめ、外れたら不成立にする
  verifyPushSteps = pkgs.writeShellScript "verify-push-steps" ''
    set -euo pipefail

    tree=$(git rev-parse 'HEAD^{tree}')
    candidate() {
      local dirty
      dirty=$(git status --porcelain --untracked-files=normal) \
        || { echo "verify-push: 不成立。$1に git の状態を読めない" >&2; exit 1; }
      if [ -n "$dirty" ] || [ "$(git rev-parse 'HEAD^{tree}')" != "$tree" ]; then
        echo "verify-push: 不成立。$1に作業木が送る候補(HEAD)と違う。変更を commit か stash して、送る候補の木で走らせる" >&2
        printf '%s\n' "$dirty" >&2
        exit 1
      fi
    }
    candidate 開始時

    # .NET SDK は build のたびに空の一時 directory を消さずに残す(dotnet/sdk#35353)。走行の一時 file を一か所に集め、成立したら消す
    # 不成立なら、失敗した検査の作業先を調べられるよう残す
    scratch=$(mktemp -d)
    export TMPDIR="$scratch"

    ${verifySteps}
    dotnet tests/Mutation.Tests/bin/Debug/net10.0/Mutation.Tests.dll --no-ansi --disable-logo --no-progress --treenode-filter "/*/*/*/*[Category=Medium]"
    bash tests/e2e/medium/verification/verify.sh
    bash tests/e2e/medium/verification/verify-evidence.sh
    bash tests/e2e/medium/verification/verify-fixtures.sh
    bash tests/e2e/medium/verification/verify-xunit-collections.sh
    bash tests/e2e/medium/verification/verify-walk.sh
    bash tests/e2e/medium/packaging/verify-tool.sh
    bash tests/e2e/medium/frameworks/verify-frameworks.sh
    bash tests/e2e/medium/data-source/verify-data-source.sh
    bash tests/e2e/medium/verification/verify-mtp-roster.sh
    bash tests/e2e/medium/verification/verify-mtp-deployment.sh
    bash tests/e2e/medium/verification/verify-native-assets.sh
    bash tests/e2e/medium/target-frameworks/verify-target-frameworks.sh
    bash tests/e2e/medium/reference/verify-reference.sh
    bash tests/e2e/medium/reference/verify-reference-uid.sh
    bash tests/e2e/medium/reference/verify-reference-build-failure.sh
    bash tests/e2e/medium/build-inputs/verify-build-inputs.sh
    bash tests/e2e/medium/reference/verify-source-cohort.sh
    bash tests/e2e/medium/reference/verify-source-roster.sh
    bash tests/e2e/medium/reference/verify-compiler-fallback.sh
    bash tests/e2e/medium/reference/verify-compiler-probe.sh
    bash tests/e2e/medium/reference/verify-assembly-swap.sh
    bash tests/e2e/medium/solution/verify-solution.sh
    bash tests/e2e/medium/verification/verify-recheck.sh
    bash tests/e2e/medium/verification/verify-trait-exclusion.sh
    bash tests/e2e/medium/changed-lines/verify-changed-lines.sh
    bash tests/e2e/medium/detection-matrix/verify-detection-matrix.sh
    bash tests/e2e/medium/interruption/verify-interruption.sh
    bash tests/e2e/medium/reuse/verify-reuse.sh
    bash tests/e2e/medium/reuse/verify-strict-reuse.sh
    bash tests/e2e/medium/impact/verify-impact.sh

    candidate 終了時
    rm -rf "$scratch"
  '';

  # 全量の分析の build、mutation、前回からの差の集計。生の終了 status を .mutation-output/full/exit-status へ残し、
  # 前回の分析から増えた失敗と未検出の変異を work/backlog.md へ記録する
  mutationFullSteps = pkgs.writeShellScript "mutation-full-steps" ''
    set -euo pipefail

    out="$1/.mutation-output/full"
    analyzed="$1/.mutation-output/select/analyzed-commit"
    backlog="$1/work/backlog.md"
    cli=src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll
    mkdir -p "$out" "$(dirname "$backlog")" "$(dirname "$analyzed")"
    heading="## $(date +%F) mutation-full $(git rev-parse --short HEAD)"
    # 前の走行の報告を今回の問いと commit の隣に残さない。前回との比較は undetected.json が持つ
    # 上限で止まった走行が診断のために残した中間物(run-*)も、続きから走るときには要らない
    rm -rf "$out/exit-status" "$out/reports" "$out"/run-*
    printf '%s\n' "$2" > "$out/question"
    git rev-parse HEAD > "$out/commit"

    # 前回の分析と同じ段の失敗は記録し直さない。第 2 引数は終了 status
    failed() {
      if [ "$(cat "$out/failed-stage" 2>/dev/null)" != "$1" ]; then
        printf '\n%s\n\n- [ ] %s が失敗した\n' "$heading" "$1" >> "$backlog"
      fi
      printf '%s' "$1" > "$out/failed-stage"
      echo "mutation-full: $1 が失敗した" >&2
      exit "$2"
    }

    # 単独で実行しても engine の CLI と test project の成果物がそろうよう、build を先に通す
    dotnet build Mutation.slnx || failed "分析の前の build" 1
    # Mutation.Tests は既定で並列に走り process の外の資源を共有しないので、strict の検査も 2 本重ねる
    # Medium のテストは一件ごとに実際の SDK の build を数回走らせ、全名簿の一回を数倍に延ばすので外す。Medium だけが通る変異は NoCoverage に出る
    status=0
    dotnet "$cli" run \
      --project src/Mutation/Mutation.csproj \
      --test-project tests/Mutation.Tests/Mutation.Tests.csproj \
      --exclude-test-trait Medium --with-baseline \
      --concurrency 2 --strict-concurrency 2 --output "$out" || status=$?
    printf '%s\n' "$status" > "$out/exit-status"
    echo "mutation-full: 全量の mutation の終了 status $status"
    [ "$status" -eq 0 ] || failed "全量の mutation" "$status"
    mutants=$(jq '.counters.mutants' "$out/reports/timings.json") || failed "全量の mutation の報告の読み取り" 1
    [ "$mutants" -gt 0 ] || failed "全量の mutation(変異の生成が 0 件。対象の指定を確かめる)" 1
    rm -f "$out/failed-stage"

    # 未検出の変異は、ファイル・演算子・置換・変異前の行の文面で前回と突き合わせ、行番号のずれを新規と数えない
    # 同じ鍵の未検出が複数あり得るので多重集合として比べ、前回の件数を超えた分を新規と数える
    jq '[.files | to_entries[] | .key as $file | (.value.source | split("\n")) as $lines
        | .value.mutants[] | select(.status == "Survived" or .status == "NoCoverage")
        | { key: ([$file, .mutatorName, .replacement, (($lines[.location.start.line - 1] // "") | gsub("^\\s+|\\s+$"; ""))] | join("\t")),
            line: "\($file):\(.location.start.line) \(.status) \(.mutatorName): \(.replacement)" }]' \
      "$out/reports/mutation-report.json" > "$out/undetected.next.json"
    [ -f "$out/undetected.json" ] || echo '[]' > "$out/undetected.json"
    jq -r --slurpfile previous "$out/undetected.json" \
      '(reduce $previous[0][].key as $k ({}; .[$k] += 1)) as $known
        | reduce .[] as $m ({ known: $known, added: [] };
            if (.known[$m.key] // 0) > 0 then .known[$m.key] -= 1 else .added += [$m.line] end)
        | .added[]' \
      "$out/undetected.next.json" > "$out/delta.txt"
    # 比較の基点は backlog への追記の後に更新し、追記に失敗した走行を再実行で回復できるようにする
    if [ -s "$out/delta.txt" ]; then
      { printf '\n%s\n\n' "$heading"; sed 's/^/- [ ] /' "$out/delta.txt"; } >> "$backlog"
    fi
    mv "$out/undetected.next.json" "$out/undetected.json"
    # 全量は選択型の範囲を含むので、mutation-select の次の比較元もこの commit へ進める
    cp "$out/commit" "$analyzed"
    echo "mutation-full: 変異 $mutants 件、前回の分析から増えた未検出 $(wc -l < "$out/delta.txt") 件($backlog)"
  '';
in
{
  packages = [
    pkgs.dotnet-sdk_10
    pkgs.just
    pkgs.git
    pkgs.jq
  ] ++ pkgs.lib.optional pkgs.stdenv.isLinux pkgs.bubblewrap;

  env = {
    DOTNET_CLI_TELEMETRY_OPTOUT = "1";
    DOTNET_NOLOGO = "1";
    # csc などの apphost は PATH の dotnet でなく DOTNET_ROOT の runtime で動く。別の SDK を指す呼び出し元の値を引き継ぐと、
    # 同じ SDK の build でも compiler の runtime が変わり、PDB の内容が揃わない
    DOTNET_ROOT = "${pkgs.dotnet-sdk_10}/share/dotnet";
  };

  # DOTNET_ROOT より優先される、呼び出し元の host の指定を引き継がない
  enterShell = ''
    unset DOTNET_HOST_PATH DOTNET_ROOT_X64 DOTNET_ROOT_ARM64
  '';

  # 作業中の確認。触れた性質が build、analyzer、Small のテストに収まるときに使う
  # 上限 690 秒は、他の検証が並走して load average が 23 から 34 だった 2026-11-18 の最も遅い完走 229.2 秒の 3 倍
  scripts.verify.exec = ''
    exec ${limit 690} ${verifySteps}
  '';

  # 受入。この入口が受入を決め、送る候補(develop への統合、リリース)に一度走らせ、同じ内容で繰り返さない
  # 送る候補は HEAD の commit で、受入専用の worktree で候補自身の verify-push-run を走らせる
  scripts.verify-push.exec = ''
    exec ${runApart} accept verify-push-run
  '';

  # 受入の中身。verify-push が受入専用の worktree の中で呼ぶ
  # mutation は検出力の分析で、受入の合否に結ばない
  # 上限 7200 秒は、2026-12-08 に ef85382 を段ごとに測った所要(低い優先度の下で、Medium のユニットテストと E2E 26 段の合計 3002 秒。verify-impact は
  # 途中で止めたので下限)に、2026-12-07 の完走の verifySteps の分(約 400 秒)を足したおよそ 3400 秒の 2 倍。完走した走行の所要が上限の 2/3 を超えたら、
  # 所要の内訳を確かめて決め直す
  scripts.verify-push-run.exec = ''
    exec ${limit 7200} ${verifyPushSteps}
  '';

  # 分析: 全量の mutation。答える問いを一つの引数で渡し、それが要るときだけ明示して起動する。受入とは別の走行で、受入、commit、push、統合を止めない
  # 分析専用の worktree で HEAD の commit を走らせ、問いと commit と報告を呼び出し元の .mutation-output/full へ残す
  scripts.mutation-full.exec = ''
    if [ "$#" -ne 1 ] || [ -z "''${1//[[:space:]]/}" ]; then
      echo "mutation-full: 全量の mutation で答える問いを一つの引数で渡す(例: mutation-full '変更行の判定が見逃す変異はあるか')" >&2
      exit 2
    fi
    exec ${runApart} analysis mutation-full-run "$DEVENV_ROOT" "$1"
  '';

  # 全量の分析の中身。mutation-full が分析専用の worktree の中で呼ぶ。第 1 引数は結果を残す checkout、第 2 引数は問い
  # 上限 18000 秒は一回の占有を区切る値で、build と集計を含む全体に掛ける。全量の完走に足りる値ではない
  # 2026-12-26 に 33ee515 の 10,516 mutant (実行 5,330) を他の作業と並べて測ると、5 時間では終わらない速さ (1 時間に約 700 件) だった
  # 上限で止めた走行は確定した判定を記録に残し、同じ commit で起動し直せば --with-baseline がその続きから判定する
  # engine 自身の assembly が判定の同一性に入るので、違う commit の判定は継承しない
  scripts.mutation-full-run.exec = ''
    set -euo pipefail
    out="$1/.mutation-output/full"
    status=0
    ${limit 18000} ${lowPriority} ${mutationFullSteps} "$@" || status=$?
    # 上限で止めた走行は未完了として生の終了 status を残す
    if [ "$status" -eq 124 ] || [ "$status" -eq 137 ]; then
      mkdir -p "$out"
      printf '%s\n' "$status" > "$out/exit-status"
      echo "mutation-full: 上限 18000 秒で止めた未完了(終了 status $status)。同じ commit で起動し直すと、確定した判定の続きから走る" >&2
    fi
    exit "$status"
  '';

  # 分析: 選択型の mutation(受入の合否に結ばない)。比較元からの変更部分を engine の --since --changed-lines で選ぶ
  # 比較元は前回完了した分析(全量か選択型)の commit(記録)で 記録が無ければ upstream との merge-base で どちらも無ければ導入時点の HEAD
  # 既定 branch まで遡らない 遡ると記録の無い初回に 前回の分析からの変更でなく分岐からの全変更を分析することになるため
  # 導入時点の HEAD を使った走行は それより前の source を選択型の分析の対象外として selection.json の baseSource と未分析の範囲へ記録し 全量が要る問いには mutation-full を使う
  # 変更部分は engine が選ぶ変わった行に重なる mutant で 残した影響は engine が報告する未分析の関係と file(run.selection[].unanalysed)をそのまま記録
  # 影響の全体を選ぶ --since だけの走行は 変更が対象へ届けば対象の全範囲を候補にするので 費用も答える問いも mutation-full と同じになり ここでは使わない
  # 変わった行の判定は changed-lines の生の終了 status で残し 未検出(2)と分析の不成立(1、上限切れ)を分ける
  # 分析専用の worktree で HEAD の commit を走らせ、記録を呼び出し元の .mutation-output/select へ残す
  # 専用の worktree は branch の上に無いので、呼び出し元の branch の upstream を渡す。無ければ空を渡す
  scripts.mutation-select.exec = ''
    exec ${runApart} analysis mutation-select-run "$DEVENV_ROOT" \
      "$(git rev-parse --abbrev-ref --symbolic-full-name '@{upstream}' 2>/dev/null || true)"
  '';

  # 選択型の分析の中身。mutation-select が分析専用の worktree の中で呼ぶ。第 1 引数は結果を残す checkout、第 2 引数は upstream の名前か空
  # 上限 1800 秒で、上限で止まった分析は timeout の生の status のまま未完了として残す。受入と作業中の確認より低い優先度で走らせる
  # 1800 秒は、2026-11-16 に 1 file の変更から選んだ 7 mutant の走行が 146 秒、2026-11-07 の 64 mutant の走行が 263 秒(1 mutant 約 3.3 秒)だった実測から、
  # build と baseline の固定費約 50 秒を除き 1 mutant 5.5 秒で見て、約 300 mutant の変更までを完走させる値
  scripts.mutation-select-run.exec = ''
    set -uo pipefail

    out="$1/.mutation-output/select"
    backlog="$1/work/backlog.md"
    upstream=$2
    cli=src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll
    mkdir -p "$out" "$(dirname "$backlog")"
    limit=1800
    deadline=$((SECONDS + limit))
    head=$(git rev-parse HEAD) || { echo "mutation-select: HEAD を読めない" >&2; exit 1; }
    heading="## $(date +%F) mutation-select $(git rev-parse --short HEAD)"
    base="" base_source="" adoption="" engine="" mutants="" gate=""
    # 分析ごとの記録は上書きしない(比較元と HEAD、生の報告、未検出 mutant ごとの変更行との重なりと後から書く原因と重大度の欄)
    run_dir="$out/runs/$(date -u +%Y%m%dT%H%M%SZ)-$(git rev-parse --short HEAD)"
    mkdir -p "$run_dir"
    rm -f "$out/exit-status" "$out/selection.json" "$out/undetected.txt" "$out/engine.log"
    rm -rf "$out/reports" "$out"/run-*
    : > "$out/candidates.txt"

    # 選択の記録と生の終了 status の保存 失敗は前回と同じ結果なら backlog へ記録し直さない
    finish() {
      printf '%s\n' "$1" > "$out/exit-status"
      jq -n --arg head "$head" --arg base "$base" --arg baseSource "$base_source" --arg adoption "$adoption" \
        --arg outcome "$2" --arg summary "$3" --argjson limit "$limit" \
        --arg engine "$engine" --arg mutants "$mutants" --arg gate "$gate" \
        --rawfile candidates "$out/candidates.txt" \
        --slurpfile report <(cat "$out/reports/mutation-report.json" 2>/dev/null || echo null) \
        '{ scope: "selected", head: $head, base: $base, baseSource: $baseSource,
           outcome: $outcome, summary: $summary, limitSeconds: $limit,
           candidates: ($candidates | split("\n") | map(select(. != ""))),
           candidatesRole: "file 単位の候補の参考の記録で、生成対象の選択には使わない",
           targets: ($report[0].files // {} | keys),
           selection: "engine の --since --changed-lines が、比較元と head の差分のうち src/Mutation の変わった行に重なる mutant だけを生成する",
           changedLines: "生成した mutant の判定は changed-lines --report --since base の出力(runs/*/changed-lines.txt)と未検出の記録(runs/*/undetected.json)に残す",
           changedLinesExitStatus: ($gate | tonumber? // null),
           outsideScope: ((if $adoption == "" then [] else [$adoption] end) + [
             "src/Mutation の外の production(Mutation.Cli、Mutation.Worker)"
           ]),
           unanalysed: (if $report[0].run.selection then [$report[0].run.selection[].unanalysed[]] else null end),
           unanalysedRole: "engine が変更行の部分集合の外に残した影響の関係と file。null は engine が報告を書く前に分析が終わったことを示す。影響の全体を問うときは mutation-full を使う",
           engineExitStatus: ($engine | tonumber? // null),
           reportRun: ($report[0].run // null),
           mutants: ($mutants | tonumber? // null) }' > "$out/selection.json"
      jq -c . "$out/selection.json" >> "$out/history.jsonl"
      cp "$out/selection.json" "$run_dir/selection.json"
      cp "$out/candidates.txt" "$run_dir/candidates.txt"
      [ ! -f "$out/engine.log" ] || cp "$out/engine.log" "$run_dir/engine.log"
      [ ! -d "$out/reports" ] || cp -r "$out/reports" "$run_dir/reports"
      if [ "$1" -ne 0 ]; then
        if [ "$(cat "$out/failed-stage" 2>/dev/null)" != "$2" ]; then
          printf '\n%s\n\n- [ ] mutation-select: %s\n' "$heading" "$3" >> "$backlog"
        fi
        printf '%s' "$2" > "$out/failed-stage"
      else
        rm -f "$out/failed-stage"
      fi
      echo "mutation-select: $3(選択型の分析で全量ではない。終了 status $1、記録 $out/selection.json)"
      [ -z "$adoption" ] || echo "mutation-select: 範囲外: $adoption"
      exit "$1"
    }

    # 完了した分析の commit を次回の比較元にする
    completed() {
      printf '%s\n' "$head" > "$out/analyzed-commit"
    }

    # 走行全体の上限の残りで実行し 残りが無ければ実行せず timeout と同じ 124 を返す
    bounded() {
      local left=$((deadline - SECONDS))
      [ "$left" -gt 0 ] || return 124
      timeout --kill-after=30 "$left" ${lowPriority} "$@"
    }

    # 前回完了した分析の commit か導入時点の HEAD(記録) → upstream との merge-base → 導入時点の HEAD の順で比較元を選ぶ
    recorded=$(cat "$out/analyzed-commit" 2>/dev/null || true)
    missing="分析の記録が無く"
    [ -z "$recorded" ] || missing="記録した commit $recorded から HEAD との merge-base を得られず"
    if [ -n "$recorded" ] && base=$(git merge-base "$recorded" HEAD 2>/dev/null); then
      base_source="記録した commit $recorded(前回完了した分析か導入時点の HEAD)と HEAD との merge-base"
    elif [ -n "$upstream" ] && base=$(git merge-base "$upstream" HEAD); then
      base_source="$missing、upstream $upstream との merge-base"
    else
      # 記録も upstream も無ければ既定 branch まで遡らず HEAD を比較元にする。この走行が完了しなくても
      # 次の走行が同じ commit から測るよう、導入時点の HEAD は先に記録する
      base=$head
      base_source="$missing、upstream も無いので、導入時点の HEAD $head を比較元にした(既定 branch まで遡らない)"
      adoption="導入時点の HEAD $head より前の source(選択型の分析の対象外で、全量が要る問いには mutation-full を使う)"
      printf '%s\n' "$head" > "$out/analyzed-commit"
    fi

    # 候補は engine の --since と同じ範囲(比較元と HEAD の差分)の記録で 生成対象の選択には使わない
    git diff --name-status --no-renames "$base" HEAD -- > "$out/candidates.txt" || finish 1 diff-failed "不成立: 比較元 $base からの差分を取得できない"
    if [ ! -s "$out/candidates.txt" ]; then
      completed
      finish 0 no-change "変更なし: 比較元 $base から変更入力が無い"
    fi

    bounded dotnet build Mutation.slnx
    build=$?
    case $build in
      0) ;;
      124 | 137) finish "$build" incomplete "未完了: 上限 $limit 秒の中で分析の前の build が終わらなかった" ;;
      *) finish "$build" build-failed "不成立: 分析の前の build が失敗した" ;;
    esac
    bounded dotnet "$cli" run \
      --project src/Mutation/Mutation.csproj \
      --test-project tests/Mutation.Tests/Mutation.Tests.csproj \
      --exclude-test-trait Medium \
      --since "$base" --changed-lines --mode review --with-baseline \
      --concurrency 2 --output "$out" 2>&1 | tee "$out/engine.log"
    engine=''${PIPESTATUS[0]}
    case $engine in
      0) ;;
      124 | 137) finish "$engine" incomplete "未完了: 上限 $limit 秒で分析を止めた" ;;
      3) finish "$engine" incomplete "未完了: 競合で遅れた timeout か test runner の失敗で判定できない mutant が残った(reportRun を見る)" ;;
      *)
        if grep -qF -- "--since の差分を解決できない" "$out/engine.log"; then
          finish "$engine" diff-failed "不成立: engine が比較元 $base からの差分を取得できない"
        fi
        finish "$engine" engine-failed "不成立: 選択した範囲の mutation の終了 status $engine" ;;
    esac
    mutants=$(jq '.counters.mutants' "$out/reports/timings.json") \
      || finish 1 report-unreadable "不成立: 選択した範囲の mutation の報告を読めない"
    if [ "$mutants" -eq 0 ]; then
      completed
      finish 0 no-mutant "候補 $(wc -l < "$out/candidates.txt") 件はあるが、src/Mutation の変わった行に変異できる箇所が 0 件"
    fi

    jq -r '.files | to_entries[] | .key as $file | .value.mutants[]
        | select(.status == "Survived" or .status == "NoCoverage")
        | "\($file):\(.location.start.line) \(.status) \(.mutatorName): \(.replacement)"' \
      "$out/reports/mutation-report.json" > "$out/undetected.txt" \
      || finish 1 report-unreadable "不成立: 選択した範囲の mutation の報告を読めない"
    if [ -s "$out/undetected.txt" ]; then
      { printf '\n%s\n\n' "$heading"; sed 's/^/- [ ] /' "$out/undetected.txt"; } >> "$backlog"
    fi
    # 変わった行の未検出は道具の changed-lines の判定を使い、独自の差分の判定は持たない
    bounded dotnet "$cli" changed-lines --report "$out/reports/mutation-report.json" --since "$base" \
      > "$run_dir/changed-lines.txt" 2> "$run_dir/changed-lines.err"
    gate=$?
    printf '%s\n' "$gate" > "$run_dir/changed-lines-status"
    case $gate in
      0 | 2) ;;
      124 | 137) finish "$gate" incomplete "未完了: 上限 $limit 秒の中で changed-lines の判定が終わらなかった" ;;
      *) finish "$gate" changed-lines-failed "不成立: changed-lines が報告か比較元 $base からの差分を得られない(終了 status $gate)" ;;
    esac
    jq --arg root "$PWD/" --arg gate "$gate" --arg base "$base" --arg head "$head" \
      --rawfile blocked "$run_dir/changed-lines.txt" \
      '.projectRoot as $project
       | ($blocked | split("\n") | map(select(. != ""))) as $lines
       | { base: $base, head: $head,
           changedLinesExitStatus: ($gate | tonumber),
           overlap: "onChangedLine は changed-lines --report reports/mutation-report.json --since base が未検出として出した mutant かで、真なら受入に変更行の gate があれば止めていた。範囲は比較元から head までの変更行で、その間の push の変更行の和である",
           causeChoices: ["元の実装の欠陥", "検証の不足", "等価変異", "契約内の観測差", "別の保証への影響", "runner または実行環境の失敗"],
           causeStandard: "architecture-standard principles/verification/test-reliability.md の未検出の mutant の原因(検証の不足、元の実装の欠陥、等価な変異、契約が許す差)。cause、causeEvidence、severity は後から書く",
           mutants: [ .files | to_entries[] | .key as $file | .value.mutants[]
             | select(.status == "Survived" or .status == "NoCoverage")
             | ((($project + "/" + $file) | ltrimstr($root))) as $path
             | "\($path):\(.location.start.line):\(.location.start.column) \(.status) \(.mutatorName): \(.replacement)" as $line
             | { id, file: $path, line: .location.start.line, column: .location.start.column,
                 status, mutator: .mutatorName, replacement,
                 onChangedLine: any($lines[]; . == $line),
                 cause: null, causeEvidence: null, severity: null } ] }' \
      "$out/reports/mutation-report.json" > "$run_dir/undetected.json" \
      || finish 1 report-unreadable "不成立: 選択した範囲の mutation の報告を読めない"
    blocking=$(jq '[.mutants[] | select(.onChangedLine == true)] | length' "$run_dir/undetected.json")
    completed
    finish 0 analyzed "変わった行で変異 $mutants 件、未検出 $(wc -l < "$out/undetected.txt") 件($backlog)、そのうち changed-lines が変わった行の未検出とした $blocking 件(生の終了 status $gate、$run_dir/undetected.json)"
  '';
}
