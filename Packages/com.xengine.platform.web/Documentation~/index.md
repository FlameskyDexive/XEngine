# Web & MiniGame Build Support (`com.xengine.platform.web`)

Locates and validates the prerequisites for building and launching **Browser (WebAssembly)**, **WeChat MiniGame (微信小游戏)**, and **Douyin MiniGame (抖音小游戏)** targets in XEngine.

## Prerequisites

1. **.NET 10 SDK + `wasm-tools` workload**:
   ```bash
   dotnet workload install wasm-tools
   ```
2. **WeChat DevTools** (for WeChat Build & Run):
   - Default Windows path: `C:\Program Files (x86)\Tencent\微信web开发者工具\cli.bat`
   - Default macOS path: `/Applications/wechatwebdevtools.app/Contents/MacOS/cli`
   - Override via `WECHAT_DEVTOOLS_CLI` environment variable.
3. **Douyin DevTools** (for Douyin Build & Run):
   - Override via `DOUYIN_DEVTOOLS_CLI` environment variable or install on `PATH`.

## Verification CLI

```bash
XEngine.Editor --verify-web-toolchain
```
