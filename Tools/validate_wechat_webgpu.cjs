// Run: node Tools/validate_wechat_webgpu.cjs path/to/xengine-web-player/wechat
// Exercise generated PAL and boot scripts in a fresh JS realm per case. We mock wx,
// the game canvas and Mono's exports. This does not instantiate GPU hardware or WASM.
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const zlib = require('node:zlib');

const root = path.resolve(process.argv[2]);
const read = (file, encoding) => fs.readFileSync(path.join(root, file), encoding);
const packageIndex = JSON.parse(read('cdn/package-index.json', 'utf8'));
const remoteFiles = new Set(packageIndex.files.filter(file =>
    /(?:_Startup_.*\.bundle|\.xenginepak)$/i.test(file)));
const wasmRelative = Object.values(JSON.parse(read('assembly-map.json', 'utf8')).files)
    .find(file => file.endsWith('.wasm.br'));
const makeFileApi = () => ({
    accessSync: file => fs.accessSync(path.join(root, file)),
    readFileSync: read,
    readCompressedFileSync({filePath, compressionAlgorithm}) {
        assert.equal(compressionAlgorithm, 'br');
        const data = zlib.brotliDecompressSync(read(filePath));
        return data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength);
    }
});

async function scenario(name) {
    const messages = [], preloads = [];
    let env, attached, requested = 0;
    const player = {
        SetAssetBase() {}, InitializeAudio() {}, ConfigurePlatform() {},
        AttachCanvas(w, h, useWebGpu) {
            assert.deepEqual([w, h], [960, 540]);
            if (name === 'attachFailure') throw new Error('simulated canvas failure');
            attached = useWebGpu;
        }
    };
    const dotnet = {
        withModuleConfig() { return this; },
        withConfig(o) { env = o.environmentVariables; return this; },
        async create() {
            return {
                getConfig: () => ({ mainAssemblyName: 'Test.Web' }),
                getAssemblyExports: async () => player,
                runMain: async () => 0
            };
        }
    };
    const device = { queue: {} }, requests = [];
    const compressed = ['texture-compression-etc2', 'texture-compression-astc'];
    const featured = ['compressed', 'retry', 'limited', 'opaqueDevice'].includes(name);
    const gpu = {
        async requestAdapter() {
            requested++;
            if (name === 'adapterUnavailable') return null;
            const features = !featured ? undefined :
                new Set(name === 'limited' ? [compressed[1]] : compressed);
            return { features, async requestDevice(options) {
                const asked = Array.from(options?.requiredFeatures || []);
                requests.push(asked);
                if (name === 'deviceRejected' || (name === 'retry' && options))
                    throw new Error('simulated adapter rejection');
                if (featured && name !== 'opaqueDevice') device.features = new Set(asked);
                return device;
            }};
        }
    };
    const wx = {
        getFileSystemManager: makeFileApi,
        createInnerAudioContext: () => ({}),
        getSystemInfoSync() {
            return { platform: 'android', windowWidth: 960, windowHeight: 540, pixelRatio: 1 };
        },
        createCanvas: () => ({ requestAnimationFrame: () => 1, cancelAnimationFrame() {} }),
        loadSubpackage: opts => opts.success({}),
        downloadFile(opts) {
            const url = new URL(opts.url);
            const file = decodeURIComponent(url.pathname.substring(1));
            preloads.push(file);
            opts.success({ statusCode: 200, tempFilePath: '../cdn-remote/' + file });
        }
    };
    if (name !== 'missing') wx.getGPU = () => {
        if (name === 'getGPUThrows') throw new Error('simulated unsupported platform');
        if (name === 'undefinedGPU') return undefined;
        return gpu;
    };
    const log = (...args) => messages.push(args.join(' '));
    const ctx = vm.createContext({
        wx, WXWebAssembly: WebAssembly, console: { log, warn: log, error: log },
        clearTimeout, setTimeout, TextEncoder, TextDecoder, URL, performance,
        requestAnimationFrame: () => 1, cancelAnimationFrame() {},
        require(file) {
            if (file === './dotnet/dotnet.js') return { dotnet };
            if (file === './first-screen.js') return {};
            // Without persistent storage the generated host uses its download queue.
            if (file === './xengine-cache-manager.js') return {};
            throw new Error('Unexpected module: ' + file);
        }
    });
    function load(file) {
        ctx.module = { exports: {} };
        new vm.Script(read(file, 'utf8'), { filename: file }).runInContext(ctx);
        return ctx.module.exports;
    }
    const pal = load('pal/xengine-pal.js');
    assert.equal(pal.allowWebGpu, true);
    if (wasmRelative) {
        const bytes = Buffer.from(pal.readFileSync(wasmRelative));
        assert.deepEqual(bytes, read('../publish/wwwroot/_framework/' + path.basename(wasmRelative).slice(0,-3)));
    }
    const boot = load('xengine-minigame-boot.js').start(pal);
    await new Promise(resolve => setImmediate(resolve));
    boot.stopLoop();
    if (packageIndex.deliveryMode === 'HybridFirstSceneAndCdn')
        assert.deepEqual(new Set(preloads), remoteFiles);
    if (name === 'attachFailure') {
        assert.match(ctx.__xengineWasmError, /simulated canvas failure/);
        assert(!ctx.__xengineMonoReady);
        return { scenario: name, error: ctx.__xengineWasmError, ready: false };
    }
    assert.equal(ctx.__xengineMonoReady, true, messages.join('\n'));
    const expected = name === 'available' || featured;
    assert.equal(env.XENGINE_WEBGPU_ETC2, name === 'compressed' ? '1' : '0');
    assert.equal(env.XENGINE_WEBGPU_ASTC, ['compressed', 'limited'].includes(name) ? '1' : '0');
    if (featured) {
        assert.deepEqual(requests, name === 'retry' ? [compressed, []] :
            [name === 'limited' ? [compressed[1]] : compressed]);
        assert.equal(requested, name === 'retry' ? 2 : 1);
    }
    assert.equal(ctx.__xengineHasWebGpu, expected);
    assert.equal(env.XENGINE_WEBGPU_READY, expected ? '1' : '0');
    assert.equal(attached, expected ? 1 : 0);
    assert.equal(ctx.__xengineWebGpu?.device || null, expected ? device : null);
    const warning = messages.find(m => m.includes('using WebGL2'));
    assert.equal(!!warning, !expected);
    return { scenario: name, adapterRequests: requested, backend: expected ? 'WebGPU' : 'WebGL2', warning };
}

(async () => {
    const results = [];
    for (const name of ['available', 'missing', 'undefinedGPU', 'getGPUThrows',
        'adapterUnavailable', 'deviceRejected', 'attachFailure', 'compressed', 'limited', 'retry', 'opaqueDevice']) results.push(await scenario(name));
    console.log(JSON.stringify({ test: 'Mock wx and Mono exports, generated PAL and boot scripts', results }, null, 2));
})().catch(err => { console.error(err); process.exitCode = 1; });
