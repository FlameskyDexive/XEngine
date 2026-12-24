// POSIX argument regression test. The stand-in editor never opens a window.
// node launch_smoke.mjs /absolute/path/to/xengine
import assert from 'node:assert/strict'
import { spawn, spawnSync } from 'node:child_process'
import { once } from 'node:events'
import { existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

const cli = resolve(process.argv[2])
const cwd = realpathSync(mkdtempSync(join(tmpdir(), 'xengine-launch-')))
const editor = join(cwd, 'mock editor')
writeFileSync(editor, '#!/bin/sh\nprintf "%s\\n" "$@" > "$2/args.txt"\nsleep 0.2\n', { mode: 0o700 })

for (const mode of ['background', 'focus', 'auto']) {
  const root = join(cwd, mode + ' Project')
  for (const dir of ['Assets', 'ProjectSettings', 'Packages']) mkdirSync(join(root, dir), { recursive: true })
  writeFileSync(join(root, 'Test.xengine'), '{"name":"Test","engine":"XEngine","version":"0.0.1"}')
  const file = join(root, 'args.txt')
  const opts = { cwd: root, encoding: 'utf8', timeout: 12000, env: { ...process.env, XENGINE_PROJECT_ROOT: '' } }
  const args = ['--editor', editor, '--timeout', '5']
  if (mode === 'auto') {
    const child = spawn(cli, ['serve', '--project', root, '--editor-mode', 'auto', ...args], opts)
    const exit = once(child, 'exit')
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'initialize', params: {
      protocolVersion: '2025-06-18', clientInfo: { name: 'launch-test', version: '1' }, capabilities: {}
    } }) + '\n')
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
    for (let i = 0; i < 100 && child.exitCode == null && !existsSync(file); i++) await delay(80)
    child.stdin.end()
    assert.equal((await exit)[0], 0)
  } else {
    if (mode === 'focus') args.push('--focus')
    const result = spawnSync(cli, ['open', './', ...args], opts)
    assert.equal(result.status, 1, result.stderr)
    assert.equal(JSON.parse(result.stdout).error.code, 'EDITOR_EXITED', result.stdout)
  }
  const launched = readFileSync(file, 'utf8').trimEnd().split('\n')
  assert.deepEqual(launched.slice(0, 3), ['--project', root, '--ipc'])
  assert.equal(launched.includes('--background'), mode !== 'focus', launched.join(' '))
}
console.log('PASS background launch, explicit --focus and MCP auto')
