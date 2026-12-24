// Run with Node 20+ on a desktop with a built editor. Uses only disposable projects.
// node editor_smoke.mjs /absolute/path/to/xengine [--reload]
import assert from 'node:assert/strict'
import { spawn, execFile } from 'node:child_process'
import { once } from 'node:events'
import { existsSync, mkdtempSync, mkdirSync, realpathSync, readFileSync, writeFileSync, symlinkSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { createInterface } from 'node:readline'
import { setTimeout as delay } from 'node:timers/promises'
import { promisify } from 'node:util'

const cli = resolve(process.argv[2])
const cwd = realpathSync(mkdtempSync(join(tmpdir(), 'xengine-smoke-')))
const root = join(cwd, '月光 MoonDemo')
const evidence = { root }
const save = () => writeFileSync(join(cwd, 'evidence.json'), JSON.stringify(evidence, null, 2))
console.error('Test directory', cwd)
async function run(...args) {
  const { stdout } = await promisify(execFile)(cli, args, { cwd, timeout: 150000, maxBuffer: 8 << 20 })
  return JSON.parse(stdout)
}
const cmd = (...args) => run(...args, '--project', root)
async function fails(code, ...args) {
  await assert.rejects(cmd(...args), e => e.code === 1 && JSON.parse(e.stdout).error.code === code)
}
async function until(probe) {
  for (let attempt = 0; attempt < 180; attempt++) {
    const result = await probe()
    if (result) return result
    await delay(750)
  }
  throw Error('Timeout waiting for editor state')
}

// Two clients intentionally reuse the same request ID sequence.
async function client(mode) {
  const child = spawn(cli, ['serve', '--project', root, '--editor-mode', mode], { cwd, stdio: ['pipe', 'pipe', 'inherit'] })
  const output = createInterface({ input: child.stdout })[Symbol.asyncIterator]()
  const write = frame => child.stdin.write(JSON.stringify({ jsonrpc: '2.0', ...frame }) + '\n')
  let id = 0
  async function request(method, params) {
    write({ method, params, id: ++id })
    const timer = setTimeout(() => child.stdin.end(), 130000)
    try {
      for (;;) {
        const line = await output.next()
        assert(!line.done, 'MCP server stopped before response')
        const msg = JSON.parse(line.value)
        if (msg.method) {
          if (msg.method === 'notifications/tools/list_changed') evidence.notifications++
          continue
        }
        assert.equal(msg.id, id)
        assert(!msg.error && !msg.result.isError, JSON.stringify(msg).slice(0, 600))
        return msg.result
      }
    } finally { clearTimeout(timer) }
  }
  await request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'smoke', version: '1' } })
  write({ method: 'notifications/initialized' })
  return {
    async list() { return (await request('tools/list', {})).tools.map(t => t.name).sort() },
    async call(name, args = {}) {
      const r = await request('tools/call', { name, arguments: args })
      return r.structuredContent ?? JSON.parse(r.content[0].text)
    },
    async close() {
      if (child.exitCode != null) return
      const exit = once(child, 'exit')
      child.stdin.end()
      assert.equal((await exit)[0], 0)
    }
  }
}

let first, second
try {
  const create = ['project', 'create', '--idempotency-key', 'smoke-1', '--intent', '创建空白测试工程']
  assert.equal((await cmd(...create, '--dry-run')).status, 'dry_run')
  assert(!existsSync(root))
  mkdirSync(root)
  const creations = await Promise.all([cmd(...create), cmd(...create)])
  assert.deepEqual(creations[0], creations[1])
  evidence.created = creations[0]
  assert.deepEqual(await cmd(...create), evidence.created)
  assert.equal((await cmd('project', 'info')).engineVersion, evidence.created.engineVersion)
  // A project wrapper appends its root and edition even when the user supplied --project.
  await fails('invalid_arguments', 'project', 'open', '--project', cwd)
  await fails('IDEMPOTENCY_CONFLICT', ...create.slice(0, -1), 'different')
  await fails('TARGET_NOT_EMPTY', 'project', 'create')
  await fails('EDITOR_NOT_FOUND', 'project', 'open', '--editor', join(cwd, 'missing'))
  assert(!existsSync(join(root, '.codex')))
  assert(!existsSync(join(root, '.xengine/game.json')))
  assert.equal((await cmd('editor', 'status')).status, 'offline')
  assert.equal((await cmd('tool', 'call', 'scene_list')).total, 1)
  const config = join(root, '.mcp.json')
  const settings = JSON.parse(readFileSync(config))
  const old = settings.mcpServers.xengine
  old.args.splice(old.args.indexOf('--editor-mode'))
  old.env = { CUSTOM: 'keep' }
  settings.mcpServers.other = { command: 'leave-me' }
  const original = JSON.stringify(settings)
  writeFileSync(config, original)
  evidence.preview = await cmd('harness', 'upgrade', '--dry-run')
  assert(evidence.preview.changed)
  assert(!JSON.stringify(evidence.preview).includes('CUSTOM'))
  assert.equal(readFileSync(config, 'utf8'), original)
  await cmd('harness', 'upgrade')
  const updated = readFileSync(config, 'utf8')
  assert.equal(JSON.parse(updated).mcpServers.xengine.env.CUSTOM, 'keep')
  assert.equal(JSON.parse(updated).mcpServers.other.command, 'leave-me')
  await cmd('harness', 'upgrade')
  assert.equal(readFileSync(config, 'utf8'), updated)
  assert(!(await cmd('harness', 'upgrade', '--dry-run')).changed)
  const custom = JSON.stringify({ mcpServers: { xengine: { command: 'custom', args: ['secret'] } } })
  writeFileSync(config, custom)
  await fails('HARNESS_CONFLICT', 'harness', 'upgrade')
  assert.equal(readFileSync(config, 'utf8'), custom)
  writeFileSync(config, updated)
  const offline = await client('off')
  try {
    const tools = await offline.list()
    assert(tools.includes('scene_list') && !tools.includes('project_open') && !tools.includes('runtime_state'))
  } finally { await offline.close() }
  save()

  const nested = async (...args) => JSON.parse((await promisify(execFile)(cli, args, {
    cwd: join(root, 'Assets/Scenes'), timeout: 30000, maxBuffer: 8 << 20,
    env: { ...process.env, XENGINE_PROJECT_ROOT: '' }
  })).stdout)
  assert.equal((await nested('info')).projectRoot, root)
  assert.equal((await run('info', root)).projectRoot, root)
  assert.equal((await run('projects', 'create', 'NewDemo', '--dry-run')).projectRoot, join(cwd, 'NewDemo'))
  const opens = await Promise.all(Array.from({ length: 10 }, () => cmd('project', 'open')))
  const ready = opens.find(s => !s.reused)
  assert(ready && opens.filter(s => !s.reused).length === 1)
  assert(opens.every(s => s.status === 'ready' && s.instanceId === ready.instanceId && s.pid === ready.pid))
  assert.equal((await nested('open')).instanceId, ready.instanceId)
  assert.equal((await nested('status')).instanceId, ready.instanceId)
  assert.equal((await run('open', '--wait', 'ready', root)).instanceId, ready.instanceId)
  assert.equal((await run('status', '--project-path', root)).instanceId, ready.instanceId)
  assert.equal((await nested('command', 'runtime_state', '{}')).scenePath, ready.scenePath)
  assert((await nested('command')).some(tool => tool.name === 'runtime_state'))
  evidence.ready = ready
  evidence.concurrent = opens.map(({ instanceId, pid, reused }) => ({ instanceId, pid, reused }))
  const file = join(root, '月光 MoonDemo.xengine')
  const link = join(cwd, 'linked')
  symlinkSync(root, link, 'junction')
  for (const path of [file, link]) {
    assert.equal((await run('project', 'open', '--project', path)).instanceId, ready.instanceId)
    assert.equal((await cmd('project', 'open', '-p', path)).instanceId, ready.instanceId)
  }
  const wrapped = await promisify(execFile)(cli, [
    'project', 'open', '--project', './', '--project', root, '--edition', 'user'
  ], { cwd: root, timeout: 30000 })
  assert.equal(JSON.parse(wrapped.stdout).instanceId, ready.instanceId)
  evidence.attach = (await cmd('editor', 'attach')).instance
  assert.equal(evidence.attach.instanceId, ready.instanceId)
  await fails('GRAPHICS_MISMATCH', 'project', 'open', '--graphics', ready.graphicsBackend === 'Metal' ? 'vulkan' : 'metal')
  evidence.scenes = await cmd('scene-list')
  evidence.state = await cmd('tool', 'call', 'runtime_state', '--args', '{}')
  assert.equal(evidence.state.scenePath, ready.scenePath)
  assert((await cmd('health')).engineOnline)
  assert((await cmd('play', 'enter')).isPlayingNow)
  evidence.backend = (await cmd('tool', 'call', 'runtime_stats')).backendName
  evidence.screenshot = await cmd('editor', 'screenshot')
  assert.equal(readFileSync(evidence.screenshot.path).subarray(0, 8).toString('hex'), '89504e470d0a1a0a')
  await cmd('editor', 'logs')
  assert(!(await cmd('play', 'exit')).isPlayingNow)
  await fails('EDITION_FORBIDDEN', 'tool', 'call', 'runtime_eval')
  await fails('TOOL_NOT_FOUND', 'tool', 'call', 'runtime_missing')
  await fails('PROJECT_BUSY', 'build', '--output', join(cwd, 'build'))
  save()

  evidence.notifications = 0
  first = await client('auto')
  second = await client('attach')
  const ids = await Promise.all([first, second].map(async c => (await c.call('editor_status')).instanceId))
  assert.deepEqual(ids, [ready.instanceId, ready.instanceId])
  evidence.sessions = ids
  await first.close()
  assert.equal((await second.call('tool_call', { name: 'runtime_state', args: {} })).scenePath, ready.scenePath)
  evidence.before = await until(async () => {
    const names = await second.list()
    if (names.includes('runtime_state')) return names
  })
  if (process.argv.includes('--reload')) {
    const path = join(root, 'Assets/Editor/SmokeTool.cs')
    mkdirSync(join(root, 'Assets/Editor'), { recursive: true })
    const source = `using System.Threading.Tasks;
using ModelContextProtocol.Server;
using XEngine.Ai.Server;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
public sealed class InputObserver : MonoBehaviour {
    public static bool SawInput, Sampled;
    public override void Update() {
        Sampled = true;
        if (Input.MousePosition.X == 237 && Input.MousePosition.Y == 271 &&
            Input.GetKey(KeyCode.F8) && Input.GetMouseButton(0)) SawInput = true;
    }
}
[McpServerToolType] public static class SmokeTool {
    [McpServerTool(Name="runtime_smoke")] public static int Test() => 42;
    [McpServerTool(Name="runtime_smoke_input")] public static bool InputAttached() =>
        Input.Handlers.Count == 1 && Input.Current is DefaultInputHandler;
    [McpServerTool(Name="runtime_smoke_route")] public static Task<bool> Route(MainThreadDispatcher dispatcher, bool install, bool injected = true) =>
        dispatcher.InvokeOnMainThreadAsync(() => {
            if (install) {
                InputObserver.Sampled = InputObserver.SawInput = false;
                var go = new GameObject("Input observer");
                go.AddComponent<InputObserver>();
                Scene.Current!.Add(go);
                return true;
            }
            return InputObserver.Sampled && InputObserver.SawInput == injected
                && Input.MousePosition.Equals(Input.Current.MousePosition)
                && Input.GetKey(KeyCode.F8) == Input.Current.GetKey(KeyCode.F8)
                && Input.GetMouseButton(0) == Input.Current.GetMouseButton(0);
        });
}`
    writeFileSync(path, source)
    const phase = async predicate => until(async () => {
      const state = await second.call('editor_status')
      assert.equal(state.instanceId, ready.instanceId)
      return predicate(state) && state
    })
    evidence.loaded = await phase(s => s.status === 'ready' && s.generation > ready.generation)
    evidence.after = await until(async () => {
      const names = await second.list()
      if (names.includes('runtime_smoke')) return names
    })
    assert.equal(await second.call('runtime_smoke'), 42)
    // A live MCP dispatcher and advancing FPS can hide a disconnected window.
    evidence.windowInputAfterReload = await second.call('runtime_smoke_input')
    assert.equal(evidence.windowInputAfterReload, true)
    await nested('play')
    await second.call('runtime_smoke_route', { install: true })
    await second.call('runtime_input', { action: 'mouse', mouseX: 237, mouseY: 271 })
    await second.call('runtime_input', { action: 'press', key: 'F8' })
    await second.call('runtime_input', { action: 'press', mouseButton: 0 })
    // Leave the client idle with an unfinished gesture. Only the game should see it.
    await delay(400)
    evidence.inputIsolated = await second.call('runtime_smoke_route', { install: false })
    assert.equal(evidence.inputIsolated, true)
    await nested('stop')
    await nested('play')
    await second.call('runtime_smoke_route', { install: true })
    await delay(400)
    evidence.inputCleared = await second.call('runtime_smoke_route', { install: false, injected: false })
    assert.equal(evidence.inputCleared, true)
    await nested('stop')
    assert.equal(await second.call('runtime_smoke_input'), true)
    save()
    writeFileSync(path, source + ' invalid syntax')
    evidence.failure = await phase(s => s.status === 'compile_failed')
    assert(evidence.failure.lastError)
    writeFileSync(path, 'public static class SmokeTool {}')
    evidence.fixed = await phase(s => s.status === 'ready' && s.generation > evidence.loaded.generation)
    evidence.restored = await until(async () => {
      const names = await second.list()
      if (names.includes('runtime_state') && !names.includes('runtime_smoke')) return names
    })
    assert.deepEqual(evidence.before, evidence.restored)
    assert(evidence.notifications > 0)
  }
  await second.close()
  assert.equal((await cmd('editor', 'status')).instanceId, ready.instanceId)
  const menu = await cmd('tool', 'call', 'runtime_menu', '--args', '{"action":"list"}')
  const cube = menu.paths.find(p => /3D Object\/Cube$/.test(p))
  if (cube) {
    await cmd('tool', 'call', 'runtime_menu', '--args', JSON.stringify({ action: 'invoke', path: cube }))
    await fails('EDITOR_DIRTY', 'project', 'close')
    await fails('EDITOR_DIRTY', 'editor', 'restart')
    await fails('EDITOR_DIRTY', 'script-create', '--path', 'Assets/Test.cs', '--content', 'class Test {}', '--idempotency-key', 'dirty')
    evidence.dirty = await cmd('editor', 'status')
    assert(evidence.dirty.isDirty && evidence.dirty.pid === ready.pid)
  }
  evidence.closed = await cmd('project', 'close', '--if-dirty', cube ? 'save' : 'fail')
  assert.equal(evidence.closed.status, 'closed')
  assert.equal((await cmd('editor', 'status')).status, 'offline')
  assert(!existsSync(join(root, 'Temp/EditorInstance.json')))
  assert(!existsSync(join(root, '.codex')))
  first = await client('auto')
  const auto = await first.call('editor_wait')
  assert.equal(auto.status, 'ready')
  assert.notEqual(auto.instanceId, ready.instanceId)
  evidence.auto = auto
  await fails('IDEMPOTENCY_CONFLICT', ...create, '--open')
  assert.equal((await first.call('project_close')).status, 'closed')
  await delay(1600)
  assert.equal((await first.call('editor_status')).status, 'offline')
  console.log('PASS', join(cwd, 'evidence.json'))
} finally {
  save()
  await first?.close()
  await second?.close()
  await cmd('project', 'close', '--if-dirty', 'fail').catch(() => {})
}
