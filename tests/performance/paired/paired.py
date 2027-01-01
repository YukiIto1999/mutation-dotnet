#!/usr/bin/env python3
"""実 project の固定 commit へ mutation-dotnet と Stryker.NET を同じ条件で交互に実行し、資源と編集ごとの判定を突き合わせる。

usage:
  paired.py run RESULTS --cli CLI --stryker STRYKER --repo REPO --revision SHA
            --project PROJECT --test-project TEST --mutate FILE [--mutate FILE ...]
            [--stryker-config JSON] [--stryker-test-runner mtp|vstest] [--product-args 'ARGS']
            [--framework net10.0] [--configuration Release] [--concurrency 2] [--cpus 0-3]
            [--pairs N] [--start-pair K] [--first product|stryker] [--timeout SECONDS] [--dry-run]
  paired.py compare --repo REPO --revision SHA --project PROJECT --mutate FILE [...]
            PRODUCT_REPORT STRYKER_REPORT OUT

run は各走行の前に RESULTS/tree へ固定 commit を clone し直し、両製品を同じ絶対 path で cold に動かす。
変異の対応は、判定の元になったソースを固定し、編集後の文書全体の UTF-16 の SHA-256 を鍵にする。
空白は正規化せず、行と列は Roslyn と同じ UTF-16 の単位で解釈する。
"""
import argparse, codecs, collections, ctypes, hashlib, json, os, posixpath, re, resource, shlex, shutil, signal
import statistics, subprocess, sys, time
from pathlib import Path, PurePosixPath

TOOLS = ('product', 'stryker')
REFERENCE_KEY = re.compile(r'(.*)@([0-9a-f]{64}):(\d+)-(\d+):([^:]+):([0-9a-f]{64})')
GLOB_CHARACTERS = set('*?[]{}!,')
# 両製品で同じ値に揃える Stryker の設定(外部の設定は同じ値の時だけ受け入れ)
FIXED_STRYKER = ('project', 'configuration', 'target-framework', 'mutate', 'reporters', 'concurrency')
# 判定の継承・別の名簿・別の出力先を持ち込む Stryker の設定
FORBIDDEN_STRYKER = ('since', 'baseline', 'with-baseline', 'test-projects', 'solution', 'output')
# harness が両製品に揃えて渡す option と判定を継承する option
FORBIDDEN_PRODUCT = ('-p', '--project', '-t', '--test-project', '-m', '--mutate', '-f', '--framework', '--configuration',
                     '--concurrency', '--output', '--since', '--changed-lines', '--with-baseline', '--resume')
# 走行をまたいで常駐する build server を起こさない設定(両製品に渡す値は同一)
CONTROL_ENVIRONMENT = {'UseSharedCompilation': 'false', 'MSBUILDDISABLENODEREUSE': '1', 'DOTNET_CLI_USE_MSBUILD_SERVER': '0'}
RECORDED_ENVIRONMENT = {'DOTNET_PROCESSOR_COUNT', 'DOTNET_ROOT', 'MSBUILDDISABLENODEREUSE', 'MUTATION_MTP_BWRAP'}
RATIOS = ('wall', 'cpuCgroup', 'cpuWait4', 'memoryPeak', 'rssSumPeakKiB')
PR_SET_CHILD_SUBREAPER = 36


def fail(message):
    raise SystemExit('paired.py: ' + message)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def save(path, data, *, new=False):
    text = json.dumps(data, ensure_ascii=False, indent=2) + '\n'
    with path.open('xb' if new else 'wb') as f:
        f.write(text.encode('utf-8', 'surrogatepass'))


def git(repo, *args, binary=False):
    r = subprocess.run(['git', '-C', str(repo), *args], stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
    if r.returncode:
        fail(f'git {" ".join(args)}: {r.stderr.decode(errors="replace").strip()}')
    return r.stdout if binary else r.stdout.decode()


def relative(path, what):
    p = PurePosixPath(path.replace('\\', '/'))
    normal = posixpath.normpath(str(p))
    if p.is_absolute() or normal == '.' or normal.split('/')[0] == '..':
        fail(f'{what} は内側の相対 path が必要: {path}')
    return normal


class Scope:
    """固定 commit の project・テスト project と、両製品へ同じ文字列で渡す変異対象ファイル。"""

    def __init__(self, repo, revision, project, test_project, mutate):
        self.repo = Path(repo).resolve()
        if not re.fullmatch(r'[0-9a-f]{40}', revision):
            fail('--revision は 40 桁の commit ID')
        if git(self.repo, 'rev-parse', '--verify', '--quiet', revision + '^{commit}').strip() != revision:
            fail(f'{revision} は {self.repo} の commit ではない')
        self.revision = revision
        gitlinks = [line.split('\t', 1)[-1] for line in git(self.repo, 'ls-tree', '-r', revision).splitlines() if line.startswith('160000 ')]
        if gitlinks:
            fail('submodule は clone で再現しないので扱わない: ' + ', '.join(gitlinks[:5]))
        self.project = relative(project, '--project')
        self.test_project = relative(test_project, '--test-project') if test_project else None
        self.project_dir = posixpath.dirname(self.project)
        self.mutate = []
        self.documents = []
        for item in mutate:
            if GLOB_CHARACTERS & set(item):
                fail(f'--mutate は glob や区切りを含まない一つのファイル: {item}')
            name = relative(item, '--mutate')
            document = posixpath.normpath(posixpath.join(self.project_dir, name))
            if not document.endswith('.cs') or document in self.documents:
                fail(f'--mutate は重複しない .cs ファイル: {item}')
            self.mutate.append(name)
            self.documents.append(document)
        if not self.documents:
            fail('--mutate が一つも無い')
        for path in [self.project, *([self.test_project] if self.test_project else []), *self.documents]:
            if subprocess.run(['git', '-C', str(self.repo), 'cat-file', '-e', f'{revision}:{path}'], stderr=subprocess.DEVNULL).returncode:
                fail(f'{revision} に {path} が無い')

    def pinned_sources(self):
        """checkout と同じ属性変換を通した固定 commit の文書。"""
        return {d: git(self.repo, 'cat-file', '--filters', f'{self.revision}:{d}', binary=True) for d in self.documents}


# ---- 編集の鍵 ----

def line_starts(text):
    """Roslyn と同じ改行で区切った各行の先頭の UTF-16 位置と、全体の UTF-16 長。"""
    starts, units, i, n = [0], 0, 0, len(text)
    while i < n:
        c = text[i]
        if c == '\r' and i + 1 < n and text[i + 1] == '\n':
            units += 2
            i += 2
            starts.append(units)
            continue
        units += 2 if ord(c) > 0xFFFF else 1
        i += 1
        if c in '\r\n\x85\u2028\u2029':
            starts.append(units)
    return starts, units


def common_prefix(a, b):
    low, high = 0, min(len(a), len(b))
    while low < high:
        middle = (low + high + 1) // 2
        if a[:middle] == b[:middle]:
            low = middle
        else:
            high = middle - 1
    return low


def common_suffix(a, b, limit):
    low, high = 0, limit
    while low < high:
        middle = (low + high + 1) // 2
        if a[len(a) - middle:] == b[len(b) - middle:]:
            low = middle
        else:
            high = middle - 1
    return low


def utf16(text):
    return text.encode('utf-16-le', 'surrogatepass')


class Document:
    def __init__(self, path, data):
        self.path = path
        self.sha256 = sha256(data)
        self.bom = data.startswith(codecs.BOM_UTF8)
        self.text = data.decode('utf-8-sig')
        self.units = utf16(self.text)
        self.starts, self.length = line_starts(self.text)

    def offset(self, position):
        line, column = int(position['line']) - 1, int(position['column']) - 1
        if not 0 <= line < len(self.starts):
            raise ValueError(f'line out of range: {position}')
        end = self.starts[line + 1] if line + 1 < len(self.starts) else self.length
        if not 0 <= column <= end - self.starts[line]:
            raise ValueError(f'column out of range: {position}')
        return self.starts[line] + column

    def key(self, edited):
        return f'{self.path}#{sha256(edited)}'

    def describe(self, edited):
        """前方を最大に一致させてから後方を一致させた、文書全体での最小の置換。"""
        a = self.units
        head = common_prefix(a, edited) // 2 * 2
        tail = common_suffix(a, edited, min(len(a), len(edited)) - head) // 2 * 2
        return {'start': head // 2, 'end': (len(a) - tail) // 2,
                'inserted': edited[head:len(edited) - tail].decode('utf-16-le', 'surrogatepass'),
                'unchanged': edited == a}


def summary(m):
    return {k: m[k] for k in ('id', 'mutatorName', 'status', 'statusReason', 'location', 'killedBy', 'referenceKey', 'engine') if k in m}


def report_documents(report, scope):
    """報告のファイルを、clone の root からの相対 path の範囲内と範囲外に分ける。"""
    root = PurePosixPath(posixpath.normpath(report['projectRoot'].replace('\\', '/')))
    parts = PurePosixPath(scope.project_dir).parts if scope.project_dir else ()
    if parts and root.parts[len(root.parts) - len(parts):] != parts:
        raise ValueError(f'projectRoot {root} does not end with {scope.project_dir}')
    workspace = str(PurePosixPath(*root.parts[:len(root.parts) - len(parts)])).rstrip('/') + '/'
    inside, outside = {}, {}
    for name, entry in report['files'].items():
        p = PurePosixPath(name.replace('\\', '/'))
        absolute = posixpath.normpath(str(p if p.is_absolute() else root / p))
        document = absolute[len(workspace):] if absolute.startswith(workspace) else None
        if document in scope.documents:
            if document in inside:
                raise ValueError('duplicate document ' + document)
            inside[document] = (name.replace('\\', '/'), entry)
        else:
            outside[name] = entry
    return workspace.rstrip('/'), inside, outside


def stryker_edits(document, entry):
    keyed, unkeyed = [], []
    for m in entry.get('mutants', []):
        try:
            replacement = m['replacement']
            if not isinstance(replacement, str):
                raise ValueError('replacement absent')
            start, end = document.offset(m['location']['start']), document.offset(m['location']['end'])
            if end < start:
                raise ValueError('location end before start')
        except (KeyError, TypeError, ValueError) as e:
            unkeyed.append((m, f'location or replacement not applicable: {e}'))
            continue
        keyed.append((m, document.units[:2 * start] + utf16(replacement) + document.units[2 * end:]))
    return keyed, unkeyed


def product_edits(document, name, entry, candidates):
    """再現可能な編集は元ソースと鍵に照合し、古い報告に限り表示文字列などを鍵で検証する。"""
    keyed, unkeyed, unresolved = [], [], []
    for m in entry.get('mutants', []):
        match = REFERENCE_KEY.fullmatch(m.get('referenceKey') or '')
        if not match:
            unkeyed.append((m, 'referenceKey absent or malformed'))
            continue
        start, end = int(match[3]), int(match[4])
        reason = ('referenceKey document differs' if match[1] != name else
                  'referenceKey source hash differs from pinned document' if match[2] != document.sha256 else
                  'referenceKey operator differs from mutatorName' if match[5] != m.get('mutatorName') else
                  'referenceKey span out of range' if not 0 <= start <= end <= document.length else None)
        if reason:
            unkeyed.append((m, reason))
            continue
        head, tail = document.units[:2 * start], document.units[2 * end:]

        def fits(inserted):
            return sha256(f'{start}:{end - start}\n{inserted}'.encode('utf-8', 'surrogatepass')) == match[6]

        if 'sourceEdit' in m:
            patch = m['sourceEdit']
            if (not isinstance(patch, dict) or patch.get('documentSha256') != document.sha256
                    or type(patch.get('start')) is not int or patch['start'] != start
                    or type(patch.get('length')) is not int or patch['length'] != end - start
                    or not isinstance(patch.get('text'), str) or not fits(patch['text'])):
                unkeyed.append((m, 'sourceEdit differs from pinned document or referenceKey'))
            else:
                keyed.append((m, head + utf16(patch['text']) + tail))
            continue
        own = []
        original, replacement = m.get('original'), m.get('replacement')
        if isinstance(replacement, str):
            own.append(replacement)
            if isinstance(original, str):
                p = len(os.path.commonprefix([original, replacement]))
                s = 0
                while s < min(len(original), len(replacement)) - p and original[-s - 1] == replacement[-s - 1]:
                    s += 1
                own.append(replacement[p:len(replacement) - s])
        own.append('')
        edited = next((head + utf16(c) + tail for c in own if fits(c)), None)
        if edited is None:
            for other in candidates:
                if len(other) >= len(head) + len(tail) and other.startswith(head) and other.endswith(tail):
                    if fits(other[len(head):len(other) - len(tail)].decode('utf-16-le', 'surrogatepass')):
                        edited = other
                        break
        if edited is None:
            # どの Stryker の編集とも同じ文書にならないことは上の照合で確認済み
            # 鍵は製品自身の referenceKey
            unresolved.append((m, {'start': start, 'end': end, 'insertedSha256': match[6]}))
        else:
            keyed.append((m, edited))
    return keyed, unkeyed, unresolved


def roster(report):
    return [t.get('id') for f in (report.get('testFiles') or {}).values() for t in f.get('tests', [])]


def compare(scope, sources, product, stryker):
    documents = {d: Document(d, data) for d, data in sources.items()}
    groups = collections.OrderedDict()
    unkeyed = []
    outside = {}
    verified = {}
    tool_documents = {}
    for tool, report in (('product', product), ('stryker', stryker)):
        workspace, inside, others = report_documents(report, scope)
        tool_documents[tool] = inside
        outside[tool] = {'documents': sorted(n for n, e in others.items() if e.get('mutants')),
                         'statuses': dict(collections.Counter(m.get('status') for e in others.values() for m in e.get('mutants', [])))}
        verified[tool] = {'workspace': workspace, 'missing': [d for d in scope.documents if d not in inside],
                          'sourceDiffers': [d for d, (_, e) in inside.items()
                                            if not isinstance(e.get('source'), str) or e['source'].removeprefix('\ufeff') != documents[d].text]}

    def add(key, document, edit, tool, m):
        group = groups.setdefault(key, {'key': key, 'document': document, 'edit': edit, 'product': [], 'stryker': []})
        group[tool].append(summary(m))

    for d in scope.documents:
        document = documents[d]
        sides = {}
        for tool in TOOLS:
            name, entry = tool_documents[tool].get(d, (None, {'mutants': []}))
            if d in verified[tool]['sourceDiffers']:
                unkeyed.extend({'tool': tool, 'document': d, 'reason': 'report source differs from pinned document', **summary(m)} for m in entry.get('mutants', []))
                entry = {'mutants': []}
            sides[tool] = (name, entry)
        keyed, bad = stryker_edits(document, sides['stryker'][1])
        unkeyed.extend({'tool': 'stryker', 'document': d, 'reason': reason, **summary(m)} for m, reason in bad)
        for m, edited in keyed:
            add(document.key(edited), d, document.describe(edited), 'stryker', m)
        recovered, bad, unresolved = product_edits(document, sides['product'][0], sides['product'][1], [e for _, e in keyed])
        unkeyed.extend({'tool': 'product', 'document': d, 'reason': reason, **summary(m)} for m, reason in bad)
        for m, edited in recovered:
            add(document.key(edited), d, document.describe(edited), 'product', m)
        for m, span in unresolved:
            add(f'{d}#referenceKey:{m["referenceKey"]}', d, span, 'product', m)

    classes = {'same': collections.Counter(), 'mismatch': collections.Counter(), 'productOnly': collections.Counter(),
               'strykerOnly': collections.Counter(), 'duplicate': 0}
    rows = []
    for group in groups.values():
        a, b = group['product'], group['stryker']
        if len(a) > 1 or len(b) > 1:
            kind = 'duplicate'
            classes['duplicate'] += 1
        elif a and b:
            kind = 'same' if a[0]['status'] == b[0]['status'] else 'mismatch'
            classes[kind][a[0]['status'] if kind == 'same' else f'{a[0]["status"]} -> {b[0]["status"]}'] += 1
        else:
            kind = 'productOnly' if a else 'strykerOnly'
            classes[kind][(a or b)[0]['status']] += 1
        rows.append({'class': kind, **group})
    rows.sort(key=lambda r: (r['document'], r['edit']['start'], r['edit']['end'], r['key']))
    ids = {'product': roster(product), 'stryker': roster(stryker)}
    sets = {tool: set(v) for tool, v in ids.items()}
    rosters = {**{tool: {'entries': len(v), 'unique': len(sets[tool])} for tool, v in ids.items()},
               'equal': all(v and None not in v and len(v) == len(sets[t]) for t, v in ids.items()) and sets['product'] == sets['stryker'],
               'onlyProduct': sorted(map(str, sets['product'] - sets['stryker'])),
               'onlyStryker': sorted(map(str, sets['stryker'] - sets['product']))}
    statuses = {tool: dict(collections.Counter(m.get('status') for _, e in tool_documents[tool].values() for m in e.get('mutants', []))) for tool in TOOLS}
    # mutation-dotnet は変異の無い文書を報告に載せないので missing は不一致とせず別に残す扱い
    sources_ok = all(not v['sourceDiffers'] for v in verified.values())
    return {
        'revision': scope.revision,
        'documents': {d: {'sha256': documents[d].sha256, 'bom': documents[d].bom} for d in scope.documents},
        'comparable': {'sourcesVerified': sources_ok, 'rosterEqual': rosters['equal']},
        'sources': verified,
        'roster': rosters,
        'statuses': statuses,
        'classes': {k: (dict(v) if isinstance(v, collections.Counter) else v) for k, v in classes.items()},
        'unkeyed': unkeyed,
        'outsideScope': outside,
        'rows': rows,
    }


def describe_comparison(c):
    k = c['classes']
    return (f'same {k["same"]} mismatch {k["mismatch"]} productOnly {k["productOnly"]} strykerOnly {k["strykerOnly"]} '
            f'duplicate {k["duplicate"]} unkeyed {len(c["unkeyed"])} roster {"equal" if c["roster"]["equal"] else "DIFFERS"} '
            f'sources {"verified" if c["comparable"]["sourcesVerified"] else "UNVERIFIED"}')


# ---- 計測 ----

def read(path):
    try:
        return path.read_text()
    except OSError:
        return ''


def cgroup_dir():
    for line in read(Path('/proc/self/cgroup')).splitlines():
        if line.startswith('0::'):
            return Path('/sys/fs/cgroup') / line[3:].strip().lstrip('/')
    fail('cgroup v2 の自身の cgroup が見つからない')


def counters(cg):
    cpu = dict(line.split() for line in read(cg / 'cpu.stat').splitlines() if len(line.split()) == 2)
    result = {k: int(cpu[k]) for k in ('usage_usec', 'user_usec', 'system_usec', 'throttled_usec', 'nr_throttled') if k in cpu}
    io = collections.Counter()
    for line in read(cg / 'io.stat').splitlines():
        for field in line.split()[1:]:
            k, _, v = field.partition('=')
            if v.isdigit():
                io['io_' + k] += int(v)
    result.update(io)
    for name in ('cpu', 'memory', 'io'):
        for line in read(cg / f'{name}.pressure').splitlines():
            kind, *fields = line.split()
            metrics = dict(f.split('=') for f in fields)
            result[f'pressure_{name}_{kind}_usec'] = int(metrics.get('total', 0))
    for line in read(cg / 'memory.events').splitlines():
        k, v = line.split()
        result['memory_' + k] = int(v)
    return result


def parents(cg):
    pids = read(cg / 'cgroup.procs').split() or [p for p in os.listdir('/proc') if p.isdigit()]
    result = {}
    for pid in pids:
        stat = read(Path('/proc') / pid / 'stat')
        if stat:
            result[int(pid)] = int(stat[stat.rindex(')') + 2:].split()[1])
    return result


def descendants(cg, me):
    parent = parents(cg)
    found = []
    for pid in parent:
        p, depth = pid, 0
        while p in parent and depth < 256:
            p, depth = parent[p], depth + 1
            if p == me:
                found.append(pid)
                break
    return found


def reap(main=None):
    """終わった子を全て回収する。subreaper なので孤児になった孫もここで回収し、その CPU を wait4 に含める。"""
    status = None
    while True:
        try:
            pid, value = os.waitpid(-1, os.WNOHANG)
        except ChildProcessError:
            return status
        if pid == 0:
            return status
        if pid == main:
            status = value


def kill(pids):
    for pid in pids:
        try:
            os.kill(pid, signal.SIGKILL)
        except ProcessLookupError:
            pass


def cmdline(pid):
    return read(Path('/proc') / str(pid) / 'cmdline').replace('\0', ' ').strip()


def measure(command, cwd, environment, log, cg, timeout):
    me = os.getpid()
    mine = set(descendants(cg, me))
    others = [p for p in parents(cg) if p != me and p not in mine]
    before, usage = counters(cg), resource.getrusage(resource.RUSAGE_CHILDREN)
    peak = None
    try:
        peak = (cg / 'memory.peak').open('r+')
        peak.write('reset\n')
        peak.flush()
    except OSError:
        if peak:
            peak.close()
        peak = None
    rss = threads = alive = 0
    seen = set()
    status = None
    fired = False
    started = time.time()
    t0 = time.monotonic()
    try:
        with log.open('wb') as out:
            proc = subprocess.Popen(command, cwd=cwd, env=environment, stdin=subprocess.DEVNULL, stdout=out,
                                    stderr=subprocess.STDOUT, start_new_session=True)
            while True:
                status = reap(proc.pid)
                if status is not None:
                    wall = time.monotonic() - t0
                    break
                pids = descendants(cg, me)
                r = h = 0
                for pid in pids:
                    fields = dict(line.split(':', 1) for line in read(Path('/proc') / str(pid) / 'status').splitlines() if ':' in line)
                    r += int(fields.get('VmRSS', '0 kB').split()[0])
                    h += int(fields.get('Threads', '0'))
                    seen.add(pid)
                rss, threads, alive = max(rss, r), max(threads, h), max(alive, len(pids))
                if timeout and not fired and time.monotonic() - t0 >= timeout:
                    kill(pids)
                    fired = True
                time.sleep(0.05)
            proc.returncode = os.waitstatus_to_exitcode(status)
    finally:
        reap()
        residual = [{'pid': p, 'cmdline': cmdline(p)} for p in descendants(cg, me)]
        kill([r['pid'] for r in residual])
        deadline = time.monotonic() + 10
        while descendants(cg, me) and time.monotonic() < deadline:
            reap()
            time.sleep(0.05)
        reap()
    after, usage_after = counters(cg), resource.getrusage(resource.RUSAGE_CHILDREN)
    memory_peak = None
    if peak:
        peak.seek(0)
        value = peak.read().strip()
        peak.close()
        memory_peak = int(value) if value.isdigit() else None
    delta = {k: v - before.get(k, 0) for k, v in after.items()}
    return {
        'startedAt': time.strftime('%Y-%m-%dT%H:%M:%S%z', time.localtime(started)),
        'exit': proc.returncode,
        'wall': round(wall, 3),
        'cpuCgroup': (delta.get('user_usec', 0) + delta.get('system_usec', 0)) / 1e6,
        'cpuWait4': round((usage_after.ru_utime - usage.ru_utime) + (usage_after.ru_stime - usage.ru_stime), 3),
        'memoryPeak': memory_peak,
        'rssSumPeakKiB': rss,
        'threadsPeak': threads,
        'procsPeak': alive,
        'procsSeen': len(seen),
        'watchdogFired': fired,
        'residualDescendants': residual,
        'cgroupOtherProcesses': [{'pid': p, 'cmdline': cmdline(p)} for p in others],
        'cgroupDelta': delta,
    }


# ---- 走行 ----

def tree_bytes(root):
    total = 0
    for directory, names, files in os.walk(root):
        if Path(directory) == root and '.git' in names:
            names.remove('.git')
        for name in files:
            try:
                total += os.lstat(os.path.join(directory, name)).st_size
            except OSError:
                pass
    return total


def parse_cpus(text):
    cpus = set()
    for part in text.split(','):
        low, _, high = part.partition('-')
        cpus.update(range(int(low), int(high or low) + 1))
    return sorted(cpus)


def identities(cli, stryker):
    files = {}
    for p in sorted(cli.parent.rglob('Mutation*.dll')):
        files['product/' + str(p.relative_to(cli.parent))] = sha256(p.read_bytes())
    if 'product/Mutation.dll' not in files:
        fail(f'{cli.parent} に Mutation.dll が無い')
    if cli.suffix != '.dll':
        files['product/' + cli.name] = sha256(cli.read_bytes())
    base = stryker.parent if stryker.suffix == '.dll' else stryker.parent / '.store'
    found = sorted(base.rglob('Stryker*.dll'))
    if sum(p.name == 'Stryker.CLI.dll' for p in found) != 1:
        fail(f'{base} の Stryker.CLI.dll が一つに決まらない')
    for p in found:
        files['stryker/' + str(p.relative_to(base))] = sha256(p.read_bytes())
    if stryker.suffix != '.dll':
        files['stryker/' + stryker.name] = sha256(stryker.read_bytes())
    return files


def stryker_config(args, scope):
    config = {}
    if args.stryker_config:
        loaded = json.loads(Path(args.stryker_config).read_text(encoding='utf-8'))
        config = loaded.get('stryker-config', loaded) if isinstance(loaded, dict) else None
        if not isinstance(config, dict):
            fail('--stryker-config は JSON object')
        config = dict(config)
    fixed = {'project': PurePosixPath(scope.project).name, 'configuration': args.configuration,
             'target-framework': args.framework, 'mutate': scope.mutate, 'reporters': ['json'], 'concurrency': args.concurrency}
    if 'mutate' in config and config['mutate'] != scope.mutate:
        spans = config['mutate']
        if not isinstance(spans, list) or not spans:
            fail('Stryker の位置指定は固定文書内の空でない範囲の列が必要')
        lengths = {name: len(utf16(blob.decode('utf-8-sig'))) // 2 for name, blob in zip(scope.mutate, scope.pinned_sources().values(), strict=True)}
        covered = set()
        for span in spans:
            match = re.fullmatch(r'(.+)\{(\d+)\.\.(\d+)\}', span)
            if not match or match[1] not in lengths or not 0 <= int(match[2]) < int(match[3]) <= lengths[match[1]]:
                fail(f'選択した固定文書の範囲でない: {span}')
            covered.add(match[1])
        if covered != set(scope.mutate):
            fail('位置指定が対象文書を欠いている')
        fixed['mutate'] = spans
    for key in FORBIDDEN_STRYKER:
        if key in config:
            fail(f'--stryker-config の {key} は比較条件を変えるので受け入れない')
    for key, value in fixed.items():
        if key in config and config[key] != value:
            fail(f'--stryker-config の {key}={config[key]!r} が harness の値 {value!r} と違う')
    config.update(fixed)
    if args.stryker_test_runner:
        if config.get('test-runner', args.stryker_test_runner) != args.stryker_test_runner:
            fail('--stryker-test-runner と --stryker-config の test-runner が違う')
        config['test-runner'] = args.stryker_test_runner
    if 'test-runner' not in config:
        fail('Stryker の test-runner を --stryker-test-runner か --stryker-config で指定する')
    return config


def dotnet_root():
    if os.environ.get('DOTNET_ROOT'):
        return os.environ['DOTNET_ROOT']
    for line in subprocess.check_output(['dotnet', '--list-runtimes'], text=True).splitlines():
        if line.startswith('Microsoft.NETCore.App '):
            return str(Path(line.split('[', 1)[1].rstrip(']')).parent.parent)
    fail('Microsoft.NETCore.App の runtime が見つからない')


def command_for(tool, args, scope, cli, stryker, config_path, tree, output, extra):
    if tool == 'product':
        base = ['dotnet', str(cli)] if cli.suffix == '.dll' else [str(cli)]
        return base + ['run', '--project', str(tree / scope.project), '--test-project', str(tree / scope.test_project),
                       '--framework', args.framework, '--configuration', args.configuration, '--mutate', ','.join(scope.mutate),
                       '--concurrency', str(args.concurrency), '--output', str(output), *extra], tree
    base = ['dotnet', str(stryker)] if stryker.suffix == '.dll' else [str(stryker)]
    return base + ['--config-file', str(config_path), '--skip-version-check', '--output', str(output)], tree / posixpath.dirname(scope.test_project)


# 最初に見つかったものだけが効き clone の中に無ければ外の祖先から及ぶ設定
FIRST_FOUND_SETTINGS = ('Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'global.json')
EDITORCONFIG_ROOT = re.compile(r'^\s*root\s*=\s*true\s*$', re.IGNORECASE | re.MULTILINE)


def outside_settings(tree, directories):
    """clone の外の祖先から対象の build、SDK の選択、NuGet、analyzer の重大度に及ぶ設定 file。"""
    found = set()
    for directory in directories:
        for name in FIRST_FOUND_SETTINGS:
            holder = next((d for d in (directory, *directory.parents) if (d / name).exists()), None)
            if holder is not None and not holder.is_relative_to(tree):
                found.add(str(holder / name))
        for current in (directory, *directory.parents):
            config = current / '.editorconfig'
            if config.exists():
                if not current.is_relative_to(tree):
                    found.add(str(config))
                if EDITORCONFIG_ROOT.search(config.read_text(encoding='utf-8', errors='replace')):
                    break
    for ancestor in tree.parents:
        found.update(str(ancestor / name) for name in ('NuGet.config', 'nuget.config', 'NuGet.Config') if (ancestor / name).exists())
    return sorted(found)


def fresh_tree(scope, tree, tmp):
    for path in (tree, tmp):
        if path.exists():
            fail(f'既存の {path} は削除しない。未使用の RESULTS を指定する')
    tmp.mkdir()
    subprocess.run(['git', 'clone', '-q', '--local', '--no-checkout', str(scope.repo), str(tree)], check=True)
    subprocess.run(['git', '-C', str(tree), 'checkout', '-q', '--detach', scope.revision], check=True)
    if git(tree, 'rev-parse', 'HEAD').strip() != scope.revision:
        fail('clone の HEAD が固定 commit と違う')
    if git(tree, 'status', '--porcelain', '--ignored', '--untracked-files=all').strip():
        fail('clone 直後の作業木が clean でない')
    leaked = outside_settings(tree, [tree / posixpath.dirname(scope.project), tree / posixpath.dirname(scope.test_project)])
    if leaked:
        fail(f'clone の外の設定が対象の build に及ぶ: {", ".join(leaked)}。RESULTS をこれらの及ばない場所に置く')
    return {d: (tree / d).read_bytes() for d in scope.documents}


def ratios(metrics):
    result = {}
    for name in RATIOS:
        a, b = (metrics.get('product') or {}).get(name), (metrics.get('stryker') or {}).get(name)
        result[name] = round(a / b, 4) if isinstance(a, (int, float)) and isinstance(b, (int, float)) and b else None
    return result


def summarize(results):
    pairs = []
    for path in sorted((results / 'pairs').glob('p*.json')):
        data = json.loads(path.read_text(encoding='utf-8'))
        pairs.append({k: data.get(k) for k in ('pair', 'order', 'metrics', 'ratios', 'comparable', 'classes', 'statuses')})
    medians = {}
    for name in RATIOS:
        values = [p['ratios'][name] for p in pairs if p['ratios'].get(name) is not None]
        medians[name] = {'pairs': len(values), 'median': statistics.median(values) if values else None}
    save(results / 'summary.json', {'pairs': pairs, 'productOverStrykerMedian': medians})


METRICS = ('exit', 'wall', 'cpuCgroup', 'cpuWait4', 'memoryPeak', 'rssSumPeakKiB', 'threadsPeak', 'procsSeen', 'watchdogFired',
           'outputBytes', 'workspaceBytes', 'tmpBytes')


def interrupted(*_):
    """監督器の SIGTERM でも measure の後始末で子孫を止めてから終える。"""
    raise KeyboardInterrupt


def run(args):
    results = Path(args.results).resolve()
    scope = Scope(args.repo, args.revision, args.project, args.test_project, args.mutate)
    cli, stryker = Path(args.cli).resolve(), Path(args.stryker).resolve()
    for path, what in ((cli, '--cli'), (stryker, '--stryker')):
        if not path.is_file():
            fail(f'{what} が無い: {path}')
    available = sorted(os.sched_getaffinity(0))
    cpus = parse_cpus(args.cpus) if args.cpus else available[:4]
    if (len(cpus) != 4 and not args.cpus) or not set(cpus) <= set(available):
        fail(f'4 CPU を割り当てられない。利用可能 {available}、指定 {cpus}')
    config = stryker_config(args, scope)
    extra = shlex.split(args.product_args or '')
    for token in extra:
        if token.split('=', 1)[0] in FORBIDDEN_PRODUCT:
            fail(f'--product-args の {token} は harness が揃えるか判定を継承する option')
    if args.start_pair < 1 or args.pairs < 1:
        fail('--pairs と --start-pair は 1 以上')
    tree, tmp, config_path = results / 'tree', results / 'tmp', results / 'stryker-config.json'
    other = 'stryker' if args.first == 'product' else 'product'
    plan = {
        'harnessSha256': sha256(Path(__file__).read_bytes()),
        'repository': str(scope.repo), 'revision': scope.revision, 'project': scope.project, 'testProject': scope.test_project,
        'mutate': scope.mutate, 'documents': scope.documents, 'framework': args.framework, 'configuration': args.configuration,
        'concurrency': args.concurrency, 'cpus': cpus, 'first': args.first, 'timeout': args.timeout,
        'cli': str(cli), 'stryker': str(stryker), 'binaries': identities(cli, stryker),
        'strykerConfig': config, 'productArguments': extra, 'workspace': str(tree), 'tmpdir': str(tmp),
    }
    first_order = [args.first, other] if args.start_pair % 2 else [other, args.first]
    if args.dry_run:
        for tool in first_order:
            command, cwd = command_for(tool, args, scope, cli, stryker, config_path, tree,
                                       results / 'runs' / f'p{args.start_pair:03d}-{tool}' / 'output', extra)
            print(f'# {tool} (cwd {cwd})\n{shlex.join(command)}')
        print(json.dumps(plan, ensure_ascii=False, indent=2))
        return 0
    root = dotnet_root()
    overrides = {**CONTROL_ENVIRONMENT, 'DOTNET_PROCESSOR_COUNT': str(len(cpus)), 'TMPDIR': str(tmp), 'DOTNET_ROOT': root}
    environment = {**os.environ, **overrides}
    plan['environment'] = {'overrides': overrides, 'inherited': {k: v for k, v in sorted(os.environ.items())
                                                                 if k in RECORDED_ENVIRONMENT and k not in overrides}}
    plan['sdk'] = subprocess.check_output(['dotnet', '--version'], text=True, cwd=scope.repo, env=environment).strip()
    # cgroup は監督器の起動ごとに変わるので plan に入れず各走行の記録に残す項目
    cg = cgroup_dir()
    cgroup = {'path': str(cg), 'cpu.max': read(cg / 'cpu.max').strip(), 'memory.max': read(cg / 'memory.max').strip(),
              'cpuset.cpus.effective': read(cg / 'cpuset.cpus.effective').strip()}
    results.mkdir(parents=True, exist_ok=True)
    if (results / 'plan.json').exists():
        if json.loads((results / 'plan.json').read_text(encoding='utf-8')) != plan:
            fail(f'{results}/plan.json と今回の入力・版・環境が違う。別の RESULTS を使う')
    else:
        save(results / 'plan.json', plan, new=True)
        save(config_path, {'stryker-config': config}, new=True)
    (results / 'runs').mkdir(exist_ok=True)
    (results / 'pairs').mkdir(exist_ok=True)
    os.sched_setaffinity(0, cpus)
    if ctypes.CDLL(None, use_errno=True).prctl(PR_SET_CHILD_SUBREAPER, 1, 0, 0, 0) != 0:
        fail('subreaper にできない')
    signal.signal(signal.SIGTERM, interrupted)
    sources = None
    comparable = True
    for pair in range(args.start_pair, args.start_pair + args.pairs):
        order = [args.first, other] if pair % 2 else [other, args.first]
        records, reports = {}, {}
        for tool in order:
            label = f'p{pair:03d}-{tool}'
            directory = results / 'runs' / label
            if directory.exists():
                fail(f'{directory} は既にある。続きは未使用の --start-pair から始める')
            directory.mkdir()
            if identities(cli, stryker) != plan['binaries']:
                fail('走行の間に製品か Stryker の binary が変わった')
            checked = fresh_tree(scope, tree, tmp)
            if sources is None:
                sources = checked
            elif checked != sources:
                fail('clone ごとに変異対象の内容が違う')
            output = directory / 'output'
            command, cwd = command_for(tool, args, scope, cli, stryker, config_path, tree, output, extra)
            print(f'[{label}] $ (cd {shlex.quote(str(cwd))} && {shlex.join(command)})', flush=True)
            record = {'label': label, 'pair': pair, 'tool': tool, 'command': command, 'commandLine': shlex.join(command),
                      'cwd': str(cwd), 'affinity': sorted(os.sched_getaffinity(0)), 'cgroup': cgroup}
            record.update(measure(command, cwd, environment, directory / 'tool.log', cg, args.timeout))
            found = sorted(output.rglob('mutation-report.json')) if output.exists() else []
            record['outputBytes'] = tree_bytes(output) if output.exists() else 0
            record['workspaceBytes'] = tree_bytes(tree)
            record['tmpBytes'] = tree_bytes(tmp)
            record['report'] = str(found[0].relative_to(results)) if len(found) == 1 else None
            if len(found) == 1:
                try:
                    reports[tool] = json.loads(found[0].read_text(encoding='utf-8-sig'))
                    record['statuses'] = dict(collections.Counter(m.get('status') for f in reports[tool]['files'].values() for m in f.get('mutants', [])))
                except (ValueError, KeyError, AttributeError) as e:
                    reports.pop(tool, None)
                    record['reportError'] = repr(e)
            timings = output / 'reports' / 'timings.json'
            if tool == 'product' and timings.is_file():
                record['phases'] = json.loads(timings.read_text(encoding='utf-8')).get('phases')
            shutil.rmtree(tree)
            shutil.rmtree(tmp)
            save(directory / 'record.json', record, new=True)
            records[tool] = record
            print(f'[{label}] exit {record["exit"]} wall {record["wall"]}s cpu {record["cpuCgroup"]:.1f}s '
                  f'wait4 {record["cpuWait4"]}s peak {record["memoryPeak"]} rss {record["rssSumPeakKiB"]}KiB '
                  f'residual {len(record["residualDescendants"])} statuses {record.get("statuses")}', flush=True)
        metrics = {t: {k: records[t].get(k) for k in METRICS} for t in TOOLS}
        data = {'pair': pair, 'order': order, 'metrics': metrics, 'ratios': ratios(metrics)}
        if len(reports) == 2:
            try:
                comparison = compare(scope, sources, reports['product'], reports['stryker'])
            except (ValueError, KeyError, TypeError, AttributeError) as e:
                comparison = None
                data.update(comparable={'error': repr(e)}, classes=None, statuses=None)
                print(f'[p{pair:03d}] 突合できない: {e!r}', flush=True)
                comparable = False
            if comparison:
                comparison['comparable']['completed'] = all(records[t]['exit'] == 0 and not records[t]['watchdogFired'] for t in TOOLS) and reports['product'].get('run', {}).get('complete') is True
                comparison['comparable']['exactWork'] = bool(comparison['classes']['same'] or comparison['classes']['mismatch']) and not any(comparison['classes'][k] for k in ('productOnly','strykerOnly','duplicate')) and not comparison['unkeyed'] and not any(side['statuses'] for side in comparison['outsideScope'].values())
                accepted = {t: {row['key'] for row in comparison['rows'] if any(m['status'] != 'Ignored' for m in row[t])} for t in TOOLS}
                comparison['eligibleEditsEqual'] = bool(accepted['product']) and accepted['product'] == accepted['stryker'] and not comparison['unkeyed'] and not comparison['classes']['duplicate'] and not any(any(s != 'Ignored' for s in side['statuses']) for side in comparison['outsideScope'].values())
                data.update(comparable=comparison['comparable'], classes=comparison['classes'],
                            statuses=comparison['statuses'], comparison=comparison)
                print(f'[p{pair:03d}] {describe_comparison(comparison)}', flush=True)
                comparable = comparable and all(comparison['comparable'].values())
        else:
            data.update(comparable={'reports': sorted(reports)}, classes=None, statuses=None)
            print(f'[p{pair:03d}] 報告が揃わない: {sorted(reports)}', flush=True)
            comparable = False
        save(results / 'pairs' / f'p{pair:03d}.json', data, new=True)
        summarize(results)
    return 0 if comparable else 1


def compare_command(args):
    scope = Scope(args.repo, args.revision, args.project, None, args.mutate)
    product = json.loads(Path(args.product_report).read_text(encoding='utf-8-sig'))
    stryker = json.loads(Path(args.stryker_report).read_text(encoding='utf-8-sig'))
    comparison = compare(scope, scope.pinned_sources(), product, stryker)
    save(Path(args.out), comparison, new=True)
    print(describe_comparison(comparison))
    return 0 if all(comparison['comparable'].values()) else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n', 1)[0])
    commands_ = parser.add_subparsers(dest='command', required=True)
    for name in ('run', 'compare'):
        p = commands_.add_parser(name)
        p.add_argument('--repo', required=True, help='固定 commit を持つ既存の git 作業木')
        p.add_argument('--revision', required=True, help='40 桁の commit ID')
        p.add_argument('--project', required=True, help='repo root からの変異対象 csproj')
        p.add_argument('--mutate', action='append', required=True, help='project directory からの変異対象ファイル。繰り返し可')
        if name == 'compare':
            p.add_argument('product_report')
            p.add_argument('stryker_report')
            p.add_argument('out', help='まだ無い出力 JSON')
            continue
        p.add_argument('results', help='結果の directory。既存なら同じ plan.json の続き')
        p.add_argument('--test-project', required=True, help='repo root からのテスト csproj')
        p.add_argument('--cli', required=True, help='Mutation.Cli.dll か apphost')
        p.add_argument('--stryker', required=True, help='dotnet-stryker の apphost か Stryker.CLI.dll')
        p.add_argument('--stryker-config', help='追加する Stryker の設定 JSON。"stryker-config" で包んでも良い')
        p.add_argument('--stryker-test-runner', choices=('mtp', 'vstest'))
        p.add_argument('--product-args', help="mutation-dotnet に足す引数。例 --product-args='--operators BinaryOperatorMutator'")
        p.add_argument('--framework', default='net10.0')
        p.add_argument('--configuration', default='Release')
        p.add_argument('--concurrency', type=int, default=2)
        p.add_argument('--cpus', help='affinity の CPU。例 0-3。既定は利用可能な先頭 4 個')
        p.add_argument('--pairs', type=int, default=1)
        p.add_argument('--start-pair', type=int, default=1)
        p.add_argument('--first', choices=TOOLS, default='product', help='奇数番目の組で先に走る製品。偶数番目は逆順')
        p.add_argument('--timeout', type=float, default=0, help='一走行の秒数の上限。0 は無制限')
        p.add_argument('--dry-run', action='store_true', help='入力を検査し、command と plan を表示して終える')
    args = parser.parse_args()
    try:
        return run(args) if args.command == 'run' else compare_command(args)
    except KeyboardInterrupt:
        print('paired.py: interrupted', file=sys.stderr)
        return 130


if __name__ == '__main__':
    sys.exit(main())
