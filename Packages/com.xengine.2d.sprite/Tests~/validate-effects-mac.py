"""Build an isolated copy and run the 2D effects checks on macOS."""
import argparse
import os
from pathlib import Path
import shutil
import signal
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('scope', choices=('all', 'regression', 'solution', 'effectsai', 'probe', 'bench', 'combatbench', 'aibench', 'combat', 'related', 'project', 'player', 'beacon'), nargs='?', default='all')
scope = parser.parse_args().scope
repo = Path(__file__).resolve().parents[3]
volume = Path('/Volumes/MacData')
base = volume / 'tmp'
if not (volume.is_mount() and os.access(base, os.W_OK) and shutil.disk_usage(base).free > 16 * 1024**3):
    raise SystemExit('Mount MacData and reserve at least 16 GiB in its writable tmp folder.')


def stop(*_):
    raise KeyboardInterrupt


signal.signal(signal.SIGTERM, stop)
signal.signal(signal.SIGHUP, stop)
with tempfile.TemporaryDirectory(dir=base, prefix='xengine-effects.') as path:
    root = Path(path)
    work = root / 'engine'
    cache = Path(os.environ.get('NUGET_PACKAGES', Path.home() / '.nuget/packages')).resolve()
    env = dict(os.environ, TMP=path, TEMP=path, TMPDIR=path, HOME=path, CFFIXED_USER_HOME=path,
               NUGET_PACKAGES=str(root / 'packages'), DOTNET_CLI_HOME=path, DOTNET_CLI_TELEMETRY_OPTOUT='1',
               MSBUILDDISABLENODEREUSE='1', DOTNET_NOLOGO='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false', NuGetAudit='false', XDG_CACHE_HOME=str(root / 'cache'),
               NUGET_HTTP_CACHE_PATH=str(root / 'http'), NUGET_PLUGINS_CACHE_PATH=str(root / 'plugins'))

    def run(*args, cwd=work):
        if shutil.disk_usage(base).free < 16 * 1024**3:
            raise SystemExit('Insufficient MacData free space for the next step')
        print(*args, flush=True)
        with (root / 'log').open('w') as log:
            proc = subprocess.Popen(args, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
            try:
                code = proc.wait(timeout=720 if '--filter' in args or any(str(arg).endswith('validate-player.py') for arg in args) else 360)
            finally:
                # Normal exit has already reaped the foreground group leader. Only
                # interrupt a live process group on timeout, cancellation or failure.
                if proc.poll() is None or proc.returncode:
                    try:
                        os.killpg(proc.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                    except PermissionError:
                        if proc.poll() is None:
                            raise
                    proc.wait()
        lines = (root / 'log').read_text(errors='replace').splitlines()
        errors = list(dict.fromkeys(l for l in lines if ' error ' in l))
        report = errors[:30] + lines[-(14 if code else 8):] if 'build' in args else lines[-(112 if '--filter' in args else 190):]
        passed = sum(line.startswith("PASS ") for line in lines)
        if passed:
            print(f"{passed} checks passed in {cwd.name}", flush=True)
            # Keep early assertions visible even when the graphics log pushes them out of the tail.
            report = [line for line in lines[:-len(report)] if line.startswith("PASS ")] + report
        diagnostics = [l for l in lines if 'warning ' in l and any(s in l for s in
            ('PR0002','PR0003','PR0004','PR0005','PR0006','PR0007', 'EffectRibbon2D.cs', 'EffectsProbe.cs', 'CombatProbe.cs', 'com.xengine.2d.combat/Runtime/', 'com.xengine.2d.encounters/', 'com.xengine.2d.levels/', 'com.xengine.progression/', 'Combat2DBenchmarks.cs', 'Encounter2DBenchmarks.cs', 'SpriteAtlasImporter.cs', 'Effects2DBenchmarks.cs', 'BattleEffects2D.cs'))]
        for line in list(dict.fromkeys(diagnostics))[:14] + report:
            print(line.replace(str(work) + '/', ''), flush=True)
        if any(l.startswith('// ERROR:') for l in lines) or ('--filter' in args and
                not any(f'executed benchmarks: {expected[args[-1]]}' in l for l in lines)):
            raise SystemExit('Benchmark failed or incomplete')
        if code:
            raise SystemExit(code)
        if '--metal' in args:
            failures = [line for line in lines if '() threw:' in line]
            if failures:
                raise SystemExit('Gameplay callback failure: ' + failures[0])

    run('rsync', '-a', '--exclude=/.git', '--exclude=/Build', '--exclude=obj/', '--exclude=bin/',
        str(repo) + '/', work, cwd=root)
    if cache.exists():
        run('cp', '-cR', cache, root / 'packages', cwd=root)
    opts = ['--disable-build-servers', '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '-v:q']
    tests = work / 'Packages/com.xengine.2d.sprite/Tests~/Effects'
    env.update(PATH=str(work / 'Tools/XEngine.Ai.Host/bin/Debug/net11.0') + os.pathsep + env['PATH'],
               XENGINE_ENGINE_ROOT=str(work), XENGINE_NPM_DISABLE='1',
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1', NUGET_CERT_REVOCATION_MODE='offline')

    def check(package, probe, *args):
        location = work / ('Packages/com.xengine.2d.' + package) / 'Tests~'
        run('dotnet', 'build', probe + '.csproj', *opts, cwd=location)
        run('dotnet', 'bin/Debug/net11.0/XEngine.Editor.Test.dll', *args, cwd=location)

    suites = {'bench': ('*Effects2DBenchmarks*', 8), 'combatbench': ('*Combat2DBenchmarks*', 24),
              'aibench': ('*Encounter2DBenchmarks*', 6)}
    expected = dict(suites.values())

    def validate(scope):
        if scope in ('all', 'regression', 'combat', 'beacon'):
            run('python3', '-B', 'Tools/validate_2d_packages.py')
        if scope in ('all', 'regression', 'solution'):
            run('dotnet', 'build', 'XEngine.sln', *opts)
            run('dotnet', 'test', 'XEngine.sln', '--no-build', '--disable-build-servers', '-v:q')
        if scope in ('all', 'regression', 'probe'):
            run('dotnet', 'build', 'EffectsProbe.csproj', *opts, cwd=tests)
            run('dotnet', 'bin/Debug/net11.0/XEngine.Editor.Test.dll', cwd=tests)
        if scope in ('all', 'combat', 'beacon'):
            run('python3', '-B', 'Packages/com.xengine.feature.2d/Tests~/sync-beacon.py')
        if scope in ('all', 'combat'):
            (root / 'Library/Application Support').mkdir(parents=True, exist_ok=True)
            check('combat', 'CombatProbe', '--metal')
        if scope in ('all', 'regression', 'related'):
            check('animation', 'SkinProbe')
            check('tilemap', 'LightingProbe')
        if scope in ('all', 'bench', 'combatbench', 'aibench', 'effectsai'):
            bench = work / 'Tools/XEngine.Runtime.Benchmarks'
            env['XENGINE_BENCH_IN_PROCESS'] = '1'
            run('dotnet', 'build', 'XEngine.Runtime.Benchmarks.csproj', '-c', 'Release', *opts, cwd=bench)
            for kind, (pattern, _) in suites.items():
                if scope in ('all', kind) or (scope == 'effectsai' and kind != 'combatbench'):
                    run('dotnet', 'bin/Release/net11.0/XEngine.Runtime.Benchmarks.dll',
                        '--filter', pattern, cwd=bench)
        if scope in ('all', 'regression', 'project', 'player', 'beacon'):
            run('dotnet', 'build', 'XEngine.Editor/XEngine.Editor.csproj', *opts)
            run('dotnet', 'build', 'Tools/XEngine.Ai.Host/XEngine.Ai.Host.csproj', *opts)
            if scope not in ('player', 'beacon'):
                run('python3', '-B', '-u', 'Packages/com.xengine.2d.sprite/Tests~/validate.py')
            if scope in ('all', 'player'):
                run('python3', '-B', '-u', 'Packages/com.xengine.2d.sprite/Tests~/validate-player.py')
            if scope in ('all', 'beacon'):
                run('python3', '-B', '-u', 'Packages/com.xengine.feature.2d/Tests~/validate-player.py')

    validate(scope)
if root.exists():
    raise SystemExit(f'Cleanup failed: {root}')
print('Temporary tree cleaned.')
