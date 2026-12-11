#!/usr/bin/env python3
"""実 project の固定 commit 全体へ、mutation-dotnet と Stryker.NET を範囲の指定なしの既定で一回ずつ cold に実行し、資源と判定別件数を記録する。

一回の組は観測であり、条件を揃えた性能の主張ではない。変異ごとの判定の突き合わせは paired.py が行う。

usage:
  whole.py RESULTS --cli CLI --stryker STRYKER --repo REPO --revision SHA --project PROJECT --test-project TEST
           [--framework net10.0] [--configuration Release] [--stryker-test-runner mtp|vstest] [--concurrency 2]
           [--timeout 4800]
"""
import argparse, collections, ctypes, json, os, shutil, signal, subprocess
from pathlib import Path

import paired


def arguments():
    parser = argparse.ArgumentParser(description=(__doc__ or '').split('\n', 1)[0])
    parser.add_argument('results', help='まだ無い結果の directory')
    parser.add_argument('--cli', required=True, help='Mutation.Cli.dll か apphost')
    parser.add_argument('--stryker', required=True, help='dotnet-stryker の apphost か Stryker.CLI.dll')
    parser.add_argument('--repo', required=True, help='固定 commit を持つ既存の git 作業木')
    parser.add_argument('--revision', required=True, help='40 桁の commit ID')
    parser.add_argument('--project', required=True, help='repo root からの変異対象 csproj')
    parser.add_argument('--test-project', required=True, help='repo root からのテスト csproj')
    parser.add_argument('--framework', default='net10.0')
    parser.add_argument('--configuration', default='Release')
    parser.add_argument('--stryker-test-runner', choices=('mtp', 'vstest'), default='mtp')
    parser.add_argument('--concurrency', type=int, default=2)
    parser.add_argument('--timeout', type=float, default=4800, help='一走行の秒数の上限')
    return parser.parse_args()


def command(tool, args, tree, config, outputs):
    if tool == 'stryker':
        stryker = Path(args.stryker).resolve()
        base = ['dotnet', str(stryker)] if stryker.suffix == '.dll' else [str(stryker)]
        return base + ['--config-file', str(config), '--skip-version-check', '--output', str(outputs)], (tree / args.test_project).parent
    cli = Path(args.cli).resolve()
    base = ['dotnet', str(cli)] if cli.suffix == '.dll' else [str(cli)]
    return base + ['run', '--project', str(tree / args.project), '--test-project', str(tree / args.test_project),
                   '--configuration', args.configuration, '--framework', args.framework,
                   '--concurrency', str(args.concurrency), '--output', str(outputs)], tree


def summarize(record, outputs, out, tool):
    reports = list(outputs.rglob('mutation-report.json')) if outputs.exists() else []
    record['report'] = str(reports[0].relative_to(out)) if len(reports) == 1 else None
    if not record['report']:
        return
    report = json.loads(reports[0].read_bytes())
    record['byStatus'] = dict(collections.Counter(m['status'] for f in report['files'].values() for m in f['mutants']))
    record['tests'] = sum(len(f['tests']) for f in report.get('testFiles', {}).values())
    record['complete'] = report.get('run', {}).get('complete')
    if tool == 'product':
        record['phases'] = json.loads((outputs / 'reports' / 'timings.json').read_bytes())['phases']


def main():
    args = arguments()
    out = Path(args.results).resolve()
    out.mkdir(parents=True)
    tree, tmp, config = out / 'tree', out / 'tmp', out / 'stryker.json'
    config.write_text(json.dumps({'stryker-config': {
        'project': Path(args.project).name, 'configuration': args.configuration, 'target-framework': args.framework,
        'test-runner': args.stryker_test_runner, 'reporters': ['json'], 'concurrency': args.concurrency}}))
    cg = paired.cgroup_dir()
    if ctypes.CDLL(None, use_errno=True).prctl(paired.PR_SET_CHILD_SUBREAPER, 1, 0, 0, 0) != 0:
        paired.fail('subreaper にできない')
    signal.signal(signal.SIGTERM, paired.interrupted)
    env = os.environ | paired.CONTROL_ENVIRONMENT | {
        'DOTNET_PROCESSOR_COUNT': str(len(os.sched_getaffinity(0))), 'TMPDIR': str(tmp), 'DOTNET_ROOT': paired.dotnet_root()}
    paired.save(out / 'plan.json', {
        'revision': args.revision, 'repo': str(Path(args.repo).resolve()), 'project': args.project, 'testProject': args.test_project,
        'sdk': subprocess.check_output(['dotnet', '--version'], text=True).strip(),
        'identities': paired.identities(Path(args.cli).resolve(), Path(args.stryker).resolve()),
        'affinity': sorted(os.sched_getaffinity(0)),
        'resources': {str(p): {name: paired.read(p / name).strip() for name in ('memory.max', 'memory.high', 'cpu.max')}
                      for p in (cg, *cg.parents) if p.is_relative_to('/sys/fs/cgroup')},
        'cache': 'new checkout and tmp, shared OS/NuGet, no previous mutation results'}, new=True)
    for tool in ('stryker', 'product'):
        tmp.mkdir()
        folder = out / tool
        folder.mkdir()
        outputs = folder / 'output'
        subprocess.run(['git', 'clone', '--quiet', '--local', '--no-checkout', args.repo, str(tree)], check=True)
        subprocess.run(['git', '-C', str(tree), 'checkout', '--quiet', '--detach', args.revision], check=True)
        try:
            leaked = paired.outside_settings(tree, [(tree / args.project).parent, (tree / args.test_project).parent])
            if leaked:
                paired.fail(f'clone の外の設定が対象の build に及ぶ: {", ".join(leaked)}。RESULTS をこれらの及ばない場所に置く')
            cmd, cwd = command(tool, args, tree, config, outputs)
            record = paired.measure(cmd, cwd, env, folder / 'tool.log', cg, args.timeout)
            record.update(command=cmd, retained=paired.tree_bytes(outputs) if outputs.exists() else 0)
            summarize(record, outputs, out, tool)
            paired.save(folder / 'record.json', record, new=True)
            print(tool, {k: record.get(k) for k in ('exit', 'wall', 'cpuCgroup', 'memoryPeak', 'byStatus', 'tests', 'complete')}, flush=True)
        finally:
            shutil.rmtree(tree)
            shutil.rmtree(tmp)


if __name__ == '__main__':
    main()
