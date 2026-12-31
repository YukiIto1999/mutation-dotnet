{ pkgs, ... }:

let
  # 出力が止まった走行の打ち切り。どの入口も終わらない走行をこれで止め、全体の時間の上限は置かない。
  # 固定の上限は、他の作業と重なって遅いだけの走行を落とす。打ち切った走行は終了 status 124 で、合格でも不合格でもない
  # 1800 秒は、負荷の下で測った最も長い E2E の suite 全体の所要 543 秒 (2026-12-27) の約 3 倍。suite は途中でも確かめた件ごとに一行を出し、
  # engine は判定の進みを 1 分ごとに出すので、進んでいる走行の出力がこの長さ途切れることは無い
  # 走行は自分の session で走らせ、打ち切りと中断では残った子孫まで、猶予の 30 秒の後に止める。端末の中断はその session に届かないので渡す
  # 出力は file を経て写す。pipe で写すと、走行の後に残る build の server が pipe を持ち続け、走行の終わりを知れない
  whileActive = pkgs.writeShellScript "while-active" ''
    export PATH=${pkgs.lib.makeBinPath [ pkgs.coreutils pkgs.util-linux ]}:$PATH
    silence=1800
    stopped=
    log=$(mktemp)
    trap 'stopped=130' INT TERM HUP
    setsid "$@" > "$log" 2>&1 &
    pid=$!
    # 起動した直後の走行はまだ自分の group を持たないので、group に送れなければ走行の process に送る
    signal() {
      kill "-$1" -- "-$pid" 2>/dev/null || kill "-$1" "$pid" 2>/dev/null
    }
    tail --pid="$pid" -n +1 -s 0.5 -f "$log" &
    viewer=$!
    while [ -z "$stopped" ] && kill -0 "$pid" 2>/dev/null; do
      sleep 1
      [ "$(($(date +%s) - $(stat -c %Y "$log")))" -lt "$silence" ] || stopped=124
    done
    if [ -n "$stopped" ]; then
      signal TERM
      for _ in $(seq 30); do
        signal 0 || break
        sleep 1
      done
      signal KILL
    fi
    status=0
    wait "$pid" 2>/dev/null || status=$?
    wait "$viewer"
    rm -f "$log"
    [ "$stopped" != 124 ] || echo "出力が $silence 秒途切れたので止めた。未完了" >&2
    exit "''${stopped:-$status}"
  '';

  # 重い走行を、呼び手の session と別の資源の枠(systemd の scope)で走らせる。session の枠で走らせると、memory が尽きたときに走行でなく session ごと止まる
  # 枠を作るのは作業機が持つ heavy-run で、無い環境(CI など)ではそのまま走らせる。heavy-run の枠の中から呼ばれたときは、heavy-run がその枠を使う
  # $1 から `--` までは heavy-run に渡す種類と上限、残りは走行
  inOwnScope = pkgs.writeShellScript "in-own-scope" ''
    ! command -v heavy-run >/dev/null || exec heavy-run "$@"
    while [ "$1" != -- ]; do shift; done
    shift
    exec "$@"
  '';

  # 検証の memory の上限 (GB)。10 GB の枠で、Small と受入の suite の全てが収まった (2026-12-27)
  verifyMemory = "12";

  # HEAD の commit を用途ごとの専用の clone($DEVENV_STATE/<用途>/mutation-dotnet)へ取り出し、その中の devenv で候補自身の入口を走らせる
  # $1 は用途の名前、残りは入口と引数。作業木の未 commit の変更は含めず、走行の間も作業木で作業を続けられる
  # build は隣の typemodeling-dotnet を相対の path で参照するので、その clone と同じ親へ、typemodeling-dotnet の最新の release(main)の clone を置く。
  # 隣の live checkout では、作業中の版が結果を左右し、別の作業の build と clean が走行の途中で参照先の assembly を消す。
  # 版を固定すると、隣で進んだ版との食い違いが現れない
  # どちらの clone も走行をまたいで使い回して build の続きを使い、追跡外で無視されない file は走行の前に消す
  # 二つの走行が同じ clone を同時に使わないよう、repository の錠を用途ごとに取る。走行が残す build の server が錠を持ち続けないよう、錠は子へ渡さない
  runApart = pkgs.writeShellScript "run-apart" ''
    set -euo pipefail
    purpose=$1
    shift
    candidate=$(git rev-parse --verify 'HEAD^{commit}')
    common=$(git rev-parse --path-format=absolute --git-common-dir)
    exec 9> "$common/mutation-$purpose.lock"
    if ! ${pkgs.util-linux}/bin/flock --nonblock 9; then
      echo "$1: 同じ専用の clone を使う別の走行の終わりを待つ" >&2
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
    [ -d "$tree/.git" ] || git clone --quiet --no-checkout "$DEVENV_ROOT" "$tree"
    git -C "$tree" fetch --quiet --force --prune --update-head-ok "$DEVENV_ROOT" '+refs/*:refs/*' "$candidate"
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

  # 検査を一つずつ走らせて結果を控える。落ちた検査の後も続け、その成果物を使う検査だけを未実行にして、一回の走行で落ちた検査を全て返す
  # check <名前> <使う成果物を作る検査の名前か -> <command…>
  # report <入口> は、落ちた検査と走らせなかった検査を出し、一つでもあれば非零で終わる
  collectedChecks = pkgs.writeText "collected-checks.sh" ''
    declare -A cause=()
    unmet=()
    check() {
      local name=$1 needs=$2 status=0
      shift 2
      if [ -n "''${cause[$needs]-}" ]; then
        cause[$name]=''${cause[$needs]}
        unmet+=("未実行 $name（原因 ''${cause[$needs]}）")
        return 0
      fi
      "$@" || status=$?
      if [ "$status" -ne 0 ]; then
        cause[$name]=$name
        unmet+=("不合格 $name（終了状態 $status）")
      fi
    }
    report() {
      [ "''${#unmet[@]}" -gt 0 ] || return 0
      printf "$1: %s\n" "''${unmet[@]}" >&2
      return 1
    }
  '';

  # 書式の照合、analyzer 込みの build、Small のテスト。実際の SDK の build を使う Medium のテストは受入で走らせる
  # global.json(dotnet test の実行器の宣言)が無い理由は、下の directory にも効く宣言による tests/e2e の VSTest の fixture の dotnet test の失敗
  verifyChecks = ''
    check csharpier - ${pkgs.lib.getExe pkgs.csharpier} check .
    check build restore dotnet build Mutation.slnx
    check "Small のテスト" build \
      dotnet tests/Mutation.Tests/bin/Debug/net10.0/Mutation.Tests.dll --no-ansi --disable-logo --no-progress --treenode-filter "/*/*/*/*[Category!=Medium]"
  '';
  verifySteps = pkgs.writeShellScript "verify-steps" ''
    set -euo pipefail
    . ${collectedChecks}
    ${verifyChecks}
    report verify
  '';

  # 受入の中身。作業中の確認の中身と、実際の SDK の build を使う Medium のテストと、fixture の repository へ CLI を走らせる E2E の suite
  # suite は順に走らせる。suite どうしが build の出力と fixture の作業場所を共有しないことを確かめていないので、並列にも、変更の影響での選択にもしない。
  # 影響で選ばないので受入はこの全量を一回として走らせ、選択の見逃しを照らす全量回帰を別に持たない
  # 開始と終了で、作業木が送る候補(HEAD)と同じであることを確かめ、外れたら不成立にする
  verifyPushSteps = pkgs.writeShellScript "verify-push-steps" ''
    set -euo pipefail
    . ${collectedChecks}

    tree=$(git rev-parse 'HEAD^{tree}')
    candidate() {
      local dirty
      dirty=$(git status --porcelain --untracked-files=normal) \
        || { echo "verify-push: 不成立。$1に git の状態を読めない" >&2; return 1; }
      if [ -n "$dirty" ] || [ "$(git rev-parse 'HEAD^{tree}')" != "$tree" ]; then
        echo "verify-push: 不成立。$1に作業木が送る候補(HEAD)と違う。変更を commit か stash して、送る候補の木で走らせる" >&2
        printf '%s\n' "$dirty" >&2
        return 1
      fi
    }
    candidate 開始時

    # .NET SDK は build のたびに空の一時 directory を消さずに残す(dotnet/sdk#35353)。走行の一時 file を一か所に集め、成立したら消す
    # 不成立なら、失敗した検査の作業先を調べられるよう残す
    scratch=$(mktemp -d)
    export TMPDIR="$scratch"

    # lock file と依存の宣言の食い違いは restore の失敗
    check restore - dotnet restore Mutation.slnx --locked-mode
    check scan-dependencies - scan-dependencies
    ${verifyChecks}
    check "Medium のテスト" build \
      dotnet tests/Mutation.Tests/bin/Debug/net10.0/Mutation.Tests.dll --no-ansi --disable-logo --no-progress --treenode-filter "/*/*/*/*[Category=Medium]"
    for suite in \
      tests/e2e/medium/verification/verify.sh \
      tests/e2e/medium/verification/verify-evidence.sh \
      tests/e2e/medium/verification/verify-fixtures.sh \
      tests/e2e/medium/verification/verify-xunit-collections.sh \
      tests/e2e/medium/verification/verify-walk.sh \
      tests/e2e/medium/verification/verify-memory.sh \
      tests/e2e/medium/frameworks/verify-frameworks.sh \
      tests/e2e/medium/data-source/verify-data-source.sh \
      tests/e2e/medium/verification/verify-mtp-roster.sh \
      tests/e2e/medium/verification/verify-mtp-deployment.sh \
      tests/e2e/medium/verification/verify-native-assets.sh \
      tests/e2e/medium/target-frameworks/verify-target-frameworks.sh \
      tests/e2e/medium/reference/verify-reference.sh \
      tests/e2e/medium/reference/verify-reference-uid.sh \
      tests/e2e/medium/reference/verify-reference-build-failure.sh \
      tests/e2e/medium/build-inputs/verify-build-inputs.sh \
      tests/e2e/medium/reference/verify-source-cohort.sh \
      tests/e2e/medium/reference/verify-source-roster.sh \
      tests/e2e/medium/reference/verify-compiler-fallback.sh \
      tests/e2e/medium/reference/verify-compiler-probe.sh \
      tests/e2e/medium/reference/verify-assembly-swap.sh \
      tests/e2e/medium/solution/verify-solution.sh \
      tests/e2e/medium/verification/verify-recheck.sh \
      tests/e2e/medium/verification/verify-trait-exclusion.sh \
      tests/e2e/medium/changed-lines/verify-changed-lines.sh \
      tests/e2e/medium/detection-matrix/verify-detection-matrix.sh \
      tests/e2e/medium/interruption/verify-interruption.sh \
      tests/e2e/medium/reuse/verify-reuse.sh \
      tests/e2e/medium/reuse/verify-strict-reuse.sh \
      tests/e2e/medium/impact/verify-impact.sh
    do
      check "$suite" build bash "$suite"
    done
    # 梱包の検査は Release を自分で組むので、Debug の build が落ちても走らせる
    check tests/e2e/medium/packaging/verify-tool.sh restore bash tests/e2e/medium/packaging/verify-tool.sh

    check "終了時の候補の木の確認" - candidate 終了時
    report verify-push
    rm -rf "$scratch"
  '';

  # 分析の中身。比較元から変わった src/Mutation の行に重なる変異を review で判定し、変わった行の未検出を一覧にする
  # $1 は結果を残す checkout、続く引数は mutation-select が受けた比較元と engine の引数
  # Mutation.Tests は process の外の資源を共有しないので 2 本重ねる。Medium のテストは一件ごとに実際の SDK の build を数回走らせ、
  # 基準実行を数倍に延ばすので外す。Medium だけが通る変異は NoCoverage に出る
  mutationSelectSteps = pkgs.writeShellScript "mutation-select-steps" ''
    set -euo pipefail

    out="$1/.mutation-output/select"
    shift
    if [ "$#" -gt 0 ] && [ "''${1#-}" = "$1" ]; then
      base=$(git merge-base "$1" HEAD)
      shift
    else
      base=$(git merge-base origin/develop HEAD)
    fi
    echo "mutation-select: 比較元 $base から変わった行を調べる"
    # 前の走行の結果を、途中で止まったこの走行の結果と読み違えないよう、build の前に消す。
    # 止まった走行が診断のために残した中間物は、続きから走るときに要らない
    rm -rf "$out/reports" "$out/undetected.txt" "$out"/run-*
    dotnet build Mutation.slnx

    cli=src/Mutation.Cli/bin/Debug/net10.0/Mutation.Cli.dll
    status=0
    dotnet "$cli" run \
      --project src/Mutation/Mutation.csproj \
      --test-project tests/Mutation.Tests/Mutation.Tests.csproj \
      --exclude-test-trait Medium \
      --since "$base" --changed-lines --mode review --with-baseline \
      --concurrency 2 --output "$out" "$@" || status=$?
    # 終了 status 3 は、判定できない変異が残っただけで、確定した判定は読める
    [ "$status" -eq 0 ] || [ "$status" -eq 3 ] || exit "$status"

    gate=0
    dotnet "$cli" changed-lines --report "$out/reports/mutation-report.json" --since "$base" > "$out/undetected.txt" || gate=$?
    cat "$out/undetected.txt"
    # 判定できない変異が残った走行では、変わった行の検査も判定できずに 1 を返すので、走行の終了 status を返す
    [ "$status" -eq 3 ] || [ "$gate" -eq 0 ] || [ "$gate" -eq 2 ] || exit "$gate"
    echo "mutation-select: 未検出の一覧 $out/undetected.txt、報告 $out/reports/"
    exit "$status"
  '';

  # coverlet.MTP の設定。file で渡すのは、引数で渡すと、テストの process が読み込み済みの assembly を外す既定が効き、
  # テストから直接参照する計測の対象が全て外れるため
  coverletConfig = pkgs.writeText "coverlet.testconfig.json" (builtins.toJSON {
    platformOptions.Coverlet = {
      include = "[Mutation]*,[Mutation.Cli]*,[Mutation.CompilerProbe]*,[Mutation.Worker]*";
      excludeByAttribute = "ExcludeFromCodeCoverage,ExcludeFromCodeCoverageAttribute,GeneratedCodeAttribute,CompilerGeneratedAttribute";
      format = "cobertura";
    };
  });

  # カバレッジの分析の中身。Small のテストが実行していない行と、一部の側だけ実行した分岐を一覧にする
  # Medium のテストと E2E だけが実行する行も一覧に出る。実際の SDK の build と process を要る経路は、そこで確かめている
  # 計測の後の assembly は書き換わっているので、終わりに元へ戻すのは coverlet が行い、止めた走行の後は build がやり直す
  coverageSteps = pkgs.writeShellScript "coverage-steps" ''
    set -euo pipefail

    out=.coverage-output
    rm -rf "$out"
    mkdir -p "$out"
    dotnet build Mutation.slnx
    dotnet tests/Mutation.Tests/bin/Debug/net10.0/Mutation.Tests.dll --no-ansi --disable-logo --no-progress \
      --treenode-filter "/*/*/*/*[Category!=Medium]" --results-directory "$out" --coverlet --config-file ${coverletConfig}

    report=$(find "$out" -name 'coverage.cobertura.*xml' -print -quit)
    if [ -z "$report" ] || ! grep -q '<line ' "$report"; then
      echo "coverage: Cobertura の報告が無いか、行を一つも持たない" >&2
      exit 1
    fi

    # 一行に、file、行、種類(line か branch)、到達(行は 0、分岐は到達した数/全ての数)を tab で区切って書く
    ${pkgs.gawk}/bin/gawk -v root="$PWD/" '
      match($0, /<source>([^<]*)<\/source>/, m) { source = m[1] }
      match($0, /<class [^>]*filename="([^"]*)"/, m) {
        file = (m[1] ~ /^\// ? m[1] : source m[1])
        if (index(file, root) == 1) file = substr(file, length(root) + 1)
      }
      match($0, /<line [^>]*number="([0-9]+)"[^>]*hits="([0-9]+)"/, m) {
        key = file "\t" m[1]
        hits[key] += m[2]
        if (match($0, /condition-coverage="([0-9.]+)% \(([0-9]+\/[0-9]+)\)"/, c) && (!(key in branch) || c[1] + 0 > best[key])) {
          best[key] = c[1] + 0
          branch[key] = c[2]
        }
      }
      END {
        for (key in hits) {
          if (hits[key] == 0) print key "\tline\t0"
          else if ((key in branch) && best[key] < 100) print key "\tbranch\t" branch[key]
        }
      }' "$report" | sort -t "$(printf '\t')" -k1,1 -k2,2n > "$out/uncovered"
    echo "coverage: 実行していない行と一部の側だけ実行した分岐、計 $(wc -l < "$out/uncovered") 件を $out/uncovered に書いた"
  '';
in
{
  packages = [
    # csharpier も .NET 10 の runtime で起動することによる、SDK 一つだけの構成(csharpier の rollForward は Major)
    # csharpier の runtime(.NET 8)を同梱しない理由は、同じ Major の worker(net8.0)の実行の .NET 8 への変化
    pkgs.dotnet-sdk_10
    pkgs.csharpier
    pkgs.git
    # E2E の script での報告の JSON の照合
    pkgs.jq
    pkgs.osv-scanner
    # E2E の verify-mtp-deployment.sh での、対象の DLL の本来の配備先へのマウント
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

  # lock file の依存と OSV の既知脆弱性の照合
  # 検出があるときと lock file が無いときは非零の終了
  # git が無視しないファイルを外へ写して走査する。osv-scanner は外側の repository の .gitignore まで適用し、
  # .devenv の下に置く clone では lock file を一つも見つけない
  # 作業木で消した追跡ファイルは写さず、読めないファイルがあれば失敗する
  scripts.scan-dependencies.exec = ''
    set -euo pipefail
    tree=$(mktemp -d)
    trap 'rm -rf "$tree"' EXIT
    cd "$DEVENV_ROOT"
    export LC_ALL=C
    comm -z -23 \
      <(git ls-files -z --cached --others --exclude-standard | sort -z -u) \
      <(git ls-files -z --deleted | sort -z -u) \
      | tar --create --null --files-from=- \
      | tar --extract --directory="$tree"
    osv-scanner scan source --recursive "$tree"
  '';

  # 作業中の確認。触れた性質が build、analyzer、Small のテストに収まるときに使う
  scripts.verify.exec = ''
    exec ${inOwnScope} verify --memory ${verifyMemory} -- ${whileActive} ${verifySteps}
  '';

  # 受入。この入口が受入を決め、送る候補(develop への統合、リリース)に一度走らせ、同じ内容で繰り返さない
  # 送る候補は HEAD の commit で、受入専用の clone で候補自身の verify-push-run を走らせる
  scripts.verify-push.exec = ''
    exec ${inOwnScope} verify --memory ${verifyMemory} -- ${runApart} accept verify-push-run
  '';

  # 受入の中身。verify-push が受入専用の clone の中で呼ぶ
  # mutation は検出力の分析で、受入の合否に結ばない
  scripts.verify-push-run.exec = ''
    exec ${whileActive} ${verifyPushSteps}
  '';

  # 分析。引数は、あれば比較元の commit(既定は origin/develop との分岐点)と、engine の run へ渡す引数
  # 未検出は作業の手がかりで、終了 status に出さず、受入、commit、push、統合を止めない
  # 前回の分析からの差を比較元にしない。間に合わなかった分析の範囲が次へ積み上がり、いつまでも終わらない範囲になる
  # engine 全体を調べる入口は持たない。engine の変異は一万件を超え、2026-12-26 の走行は 5 時間で終わらなかった
  scripts.mutation-select.exec = ''
    exec ${inOwnScope} analysis -- ${runApart} analysis mutation-select-run "$DEVENV_ROOT" "$@"
  '';

  # 分析の中身。mutation-select が分析専用の clone の中で、受入と作業中の確認より低い優先度で呼ぶ
  scripts.mutation-select-run.exec = ''
    exec ${whileActive} ${pkgs.coreutils}/bin/nice -n 19 ${mutationSelectSteps} "$@"
  '';

  # 分析。テストを足す箇所を探す手掛かりで、受入、commit、push、統合を止めない
  # 作業中の変更にも使えるよう、専用の clone でなく作業木で走らせる
  scripts.coverage.exec = ''
    exec ${inOwnScope} analysis -- ${whileActive} ${pkgs.coreutils}/bin/nice -n 19 ${coverageSteps}
  '';
}
