"""Build an isolated copy and run the animation and skinning probes on macOS."""
import argparse
import os
from pathlib import Path
import shutil
import signal
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('scope', choices=('all', 'cpu', 'solution', 'metal'), nargs='?', default='all')
parser.add_argument('--preview', type=Path, help='Export a new PNG of the four Metal frames after verification.')
args = parser.parse_args()
scope = args.scope
if args.preview and (scope not in ('metal', 'all') or args.preview.exists()):
    parser.error('Preview requires metal/all and a new output file.')

repo = Path(__file__).resolve().parents[3]
volume = Path('/Volumes/MacData')
base = volume / 'tmp'
if not (volume.is_mount() and os.access(base, os.W_OK) and shutil.disk_usage(base).free > 16 * 1024**3):
    raise SystemExit('Mount MacData and reserve at least 16 GiB in its writable tmp folder.')


def stop(*_):
    raise KeyboardInterrupt


signal.signal(signal.SIGTERM, stop)
signal.signal(signal.SIGHUP, stop)
with tempfile.TemporaryDirectory(dir=base, prefix='xengine-skin.') as path:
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
        diagnostics = [l for l in lines if 'warning ' in l and any(s in l for s in ('Animation2D/', 'SpriteRenderer.Skin.cs', 'SkinProbe.cs(', 'SpriteSkinEditor.cs', 'SpriteSkinSceneEditor.cs', 'Animator2D.Bones.cs', 'SkinChecks.cs('))]
        for line in list(dict.fromkeys(diagnostics))[:14] + report:
            print(line.replace(str(work) + '/', ''))
        if code:
            raise SystemExit(code)

    run('rsync', '-a', '--exclude=/.git', '--exclude=/Build', '--exclude=obj/', '--exclude=bin/',
        str(repo) + '/', work, cwd=root)
    if cache.exists():
        run('cp', '-cR', cache, root / 'packages', cwd=root)
    opts = ['--disable-build-servers', '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', '-v:q']
    tests = work / 'Packages/com.xengine.2d.animation/Tests~'
    if scope in ('all', 'solution'):
        run('dotnet', 'build', 'XEngine.sln', *opts)
    if scope in ('all', 'cpu'):
        run('dotnet', 'build', 'AnimationProbe.csproj', '-c', 'Release', *opts, cwd=tests)
        run('dotnet', 'bin/Release/net11.0/AnimationProbe.dll', cwd=tests)
    if scope in ('all', 'metal'):
        run('dotnet', 'build', 'SkinProbe.csproj', '-c', 'Debug', *opts, cwd=tests)
        extra = ['--preview'] if args.preview else []
        run('dotnet', 'bin/Debug/net11.0/XEngine.Editor.Test.dll', *extra, cwd=tests)
        if args.preview:
            with (tests / 'poses.png').open('rb') as src, args.preview.open('xb') as dst:
                shutil.copyfileobj(src, dst)
if root.exists():
    raise SystemExit(f'Cleanup failed: {root}')
print('Temporary tree cleaned.')
