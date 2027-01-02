"""Build an isolated copy and run the lighting regression probe on macOS."""
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile

repo = Path(__file__).resolve().parents[3]
volume = Path('/Volumes/MacData')
base = volume / 'tmp'
if not (volume.is_mount() and os.access(base, os.W_OK) and shutil.disk_usage(base).free > 16 * 1024**3):
    raise SystemExit('Mount MacData and reserve at least 16 GiB in its writable tmp folder.')


def stop(*_):
    raise KeyboardInterrupt


signal.signal(signal.SIGTERM, stop)
signal.signal(signal.SIGHUP, stop)
with tempfile.TemporaryDirectory(dir=base, prefix='xengine-lights.') as path:
    root = Path(path)
    work = root / 'engine'
    cache = Path(os.environ.get('NUGET_PACKAGES', Path.home() / '.nuget/packages')).resolve()
    env = dict(os.environ, TMP=path, TEMP=path, TMPDIR=path, HOME=path, CFFIXED_USER_HOME=path,
               NUGET_PACKAGES=str(root / 'packages'), DOTNET_CLI_HOME=path, DOTNET_CLI_TELEMETRY_OPTOUT='1',
               MSBUILDDISABLENODEREUSE='1', DOTNET_NOLOGO='1', XDG_CACHE_HOME=str(root / 'cache'),
               NUGET_HTTP_CACHE_PATH=str(root / 'http'), NUGET_PLUGINS_CACHE_PATH=str(root / 'plugins'))

    def run(*args, cwd=work):
        with (root / 'log').open('w') as log:
            proc = subprocess.Popen(args, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
            try:
                code = proc.wait(timeout=360)
            finally:
                try:
                    os.killpg(proc.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                proc.wait()
        lines = (root / 'log').read_text(errors='replace').splitlines()
        errors = list(dict.fromkeys(l for l in lines if ' error ' in l))
        report = errors[:30] + lines[-(14 if code else 8):] if 'build' in args else lines[-50:]
        for line in report:
            print(line.replace(str(work) + '/', ''))
        if code:
            raise SystemExit(code)

    run('rsync', '-a', '--exclude=/.git', '--exclude=/Build', '--exclude=obj/', '--exclude=bin/',
        str(repo) + '/', work, cwd=root)
    if cache.exists():
        run('cp', '-cR', cache, root / 'packages', cwd=root)
    opts = ['--disable-build-servers', '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '-v:q']
    scope = sys.argv[1] if len(sys.argv) > 1 else 'all'
    if scope != 'probe':
        run('dotnet', 'build', 'XEngine.Runtime' if scope == 'runtime' else 'XEngine.sln', *opts)
    if scope in ('probe', 'all'):
        tests = work / 'Packages/com.xengine.2d.tilemap/Tests~'
        run('dotnet', 'build', 'LightingProbe.csproj', '-c', 'Debug', *opts, cwd=tests)
        run('dotnet', 'bin/Debug/net11.0/XEngine.Editor.Test.dll', cwd=tests)
if root.exists():
    raise SystemExit(f'Cleanup failed: {root}')
print('Temporary tree cleaned.')
