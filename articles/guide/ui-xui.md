# XUI（XML UI 层）

XUI（`com.xengine.xui`）是构建在 [XGUI](ui-xgui.md) 之上的界面应用层：界面写成紧凑的
`.xui` XML 文档，运行时装配成 XGUI 层级；逻辑与结构严格分离，且整份文档可以离线校验。
这一层面向的典型工作流是"由人或 AI agent 编写文档，由脚手架生成绑定，由控制器承载逻辑"。

## `.xui` 文档语言

一个 `.xui` 文件只承载结构、布局与颜色——没有事件处理器、没有绑定表达式；一切行为都
在 C# 里通过这里声明的 `id` 访问。文档根元素是 `<XUI version="1">`，其下只允许四种元素：

| 元素 | 用途 |
|---|---|
| `<Import src="..." as="ui"/>` | 引入另一份文档的模板，以 `ui.模板名` 引用 |
| `<Theme name="dark">` | 命名色板；子元素为 `<Color name="..." value="#..."/>`，`base` 可继承 |
| `<Screen name="Login">` | 一个界面一棵 Canvas，按名字打开；`name` 同时是控制器类型名 |
| `<Template name="TitledPanel">` | 可复用子树，体内恰好一个根元素 |

`<Screen>` 的常用属性：`reference="1920x1080"`（设计分辨率，缺省则不缩放）、
`scale-mode="auto|pixel"`（`pixel` 对齐整数物理像素，适合像素美术）、
`layer="Normal|Fixed|PopUp|Other"`（决定路由器能否关闭它）、`canvas="overlay|camera|world"`。

## 元素与 id 前缀

元素集覆盖常用控件：`Frame`、`Image`、`RawImage`、`Text`、`VStack`、`HStack`、`Grid`、
`Btn`、`Toggle`、`Slider`、`InputField`、`ScrollList`、`SafeArea`、`Show`、`Progress`、
`TabBar`/`Tab`，以及附着在父元素上、不产生节点的 `<Anim>` 过渡标签。`Slider`、
`InputField`、`ScrollList` 装配出的子层级与 XGUI 控件模板完全一致，行为相同。

`id` 是"C# 属性名的雏形"：前缀编码组件类型（`Btn`→`XBtn`、`Text`→`XTxt`），`XBtnLogin`
会被脚手架生成为属性 `BtnLogin`。短 id 自动补全前缀；同一界面内 id 必须唯一。常用属性
（`anchor`、`size`、`pos`、`color`、`padding`、`spacing`、`mask`、`sprite`、`font` 等）
有严格语法：`size="400x_"` 中 `_` 表示该轴交给布局，布尔只接受 `true`/`false`，颜色可以
是字面量、CSS 颜色名或主题 token。

过渡写法：

```xml
<Image id="XImgCard" anchor="center" size="400x200" color="accent">
  <Anim on="show" move="0,-120:0,0" fade="0:1" duration="0.25" ease="out-quad"/>
  <Anim on="hide" move=":0,-120" fade=":0" duration="0.15"/>
</Image>
```

## 逻辑 / 渲染分离

一个界面是三个文件，各有不同的作者、生命周期与修改原因：

| 文件 | 由谁写 | 何时重写 | 承载 |
|---|---|---|---|
| `Assets/UI/{feature}/{Name}.xui` | 人或 agent | 手工维护 | 结构、锚点、颜色、层级 |
| `{Name}View.g.cs` | 脚手架 | 每次生成 | 每个 `id` 一个强类型属性 |
| `{Name}.cs` | 人或 agent | 从不自动改写 | 生命周期、事件、业务数据 |

绑定是**生成的真实代码**而非反射：`View.BtnLogin` 背后是按 id 的 `Require<T>()` 查找。
重命名 id 并重新脚手架后，所有过期引用都会变成编译错误而不是无处追溯的运行时 null；
生成文件可 grep、可 diff、无反射，NativeAOT 下照常工作。

控制器生命周期：

```
OnInitCoreData → (装配 IR → XGUI 层级) → OnBuildView
             → OnRegisterEvents（每个控制器恰好一次）
             → OnShow(context) ⇄ OnHide → BeforeUnload
```

事件订阅写在 `OnRegisterEvents`（只跑一次）；写在 `OnShow` 里会在每次重新显示时叠加
重复处理器——症状（动作触发 N 次）往往出现在离原因很远的地方。

`Runtime/App` 层还提供 `Xui`、`XuiView`、`XuiController`、路由器、模态与 Toast；
`PopUp` 层之上的界面由路由器按层级管理开闭。

## 翻译（i18n）

**源字符串即键**：`<Text>Sign in</Text>` 按 `"Sign in"` 查找词条，缺失时直接显示原文。
未运行过抽取器的工程显示正确；翻译到 40% 的语言就显示 40% 译文加 60% 原文，而不是一屏
`MENU_TITLE_1`。可翻译的只有展示内文的标签与 `InputField` 的 `placeholder`/`text`；
`translate="false"` 可继承地整体豁免，子节点可再单独选回。目录采用 `.po` 格式，代码侧
用 `Xui.Tr("Saved")` 查询。

## 像素美术与 `.pxl`

`.pxl` 是文本网格式的像素精灵语言：用字符行描述一张小图（含双态九宫格皮肤这类 UI 素材），
由包的解析器导入。包内示例 **Pixel Button** 展示了用 `.pxl` 编写两态九宫格按钮皮肤。

## 校验、工具与示例

- `Runtime/Core`（IR、解析器、lint 规则、`.pxl`/`.po` 解析）是纯 BCL 代码：可以脱离
  引擎进程离线校验文档——语法错误在编辑器打开之前就能发现。
- 编辑器内 MCP 工具（`runtime_xui_*`）支持在运行中的编辑器里检查与操作界面。
- agent 技能 `authoring-xui-xml`、`scripting-xui-csharp`、`authoring-xui-pxl`、
  `run-xui-live` 提供逐步创作指引（见 `xengine_capabilities` 与 cli/skills）。
- 把分层设计稿（PSD）直接转为界面：安装 PSD Importer 后可用
  `xengine-cli xui-from-psd` 按命名约定（`btn_*`/`txt_*`/`input_*`/`img_*`）生成
  `.xui`，详见 [2D 套件](2d-suite.md)。
- Package Manager → **XUI** → 内置示例页提供三个官方示例：Login Screen（主题 token、
  内容自适应栈、模板复用）、Settings Flow（标签页、过渡、控制器、模态、Toast、翻译）与
  Pixel Button（`.pxl` 皮肤）。

## 安装

`com.xengine.xui` 是官方可选包：Package Manager 列出后点击 Install，或直接在
`Packages/manifest.json` 声明。它硬依赖 `com.xengine.xgui`，会一并安装（见
[包概览](../packages/index.md)）。
