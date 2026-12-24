# Shader Graph 窗口

Shader Graph 窗口用节点图（Node Graph）构建着色器：左侧属性（blackboard）侧栏 +
中央节点画布 + 编译预览，产物是标准着色器资产，材质照常引用。菜单入口：
`Window/Rendering/Shader Graph`；在 Project 窗口**双击 `.shadergraph` 资产**也会打开
它。新建入口：`Assets/Create/Shader Graph/Standard/Lit Shader Graph`（或 Unlit）。

## 窗口布局

- **左侧属性侧栏**（宽度 140–360 可拖拽）：图的公开属性列表，即材质上暴露的参数；
- **中央画布**：节点与连线，支持拖动、缩放与框选（画布快捷键与通用图编辑器一致：
  Ctrl+S 保存、Delete 删除、Ctrl+C/V、F 取景、Space 回中）；
- **顶部工具条**：Compile、保存与状态文字（Compiled / Compile failed / Saved），
  编译错误会显示在窗口内。

## 属性（Blackboard）

侧栏添加属性后，画布中通过 Property 节点引用。支持六种类型：

| 类型 | 说明 |
|---|---|
| Float / Float2 / Float3 / Float4 | 数值与向量 |
| Color | 颜色 |
| Texture2D | 纹理采样输入 |

## 节点库

| 分类 | 节点 |
|---|---|
| 输入 | Color（输出 RGBA/RGB/R/G/B/A）、Float、Property、UV（输出 X/Y） |
| 采样 | Sample Texture 2D（UV 输入，输出 RGBA/RGB/A） |
| 数学 | Add、Subtract、Multiply、Divide、Lerp（A/B/T）、Power、Clamp（In/Min/Max）、Saturate、OneMinus、Abs、Split（拆 R/G/B/A/RGB）、Combine |
| 几何 | Position、Normal、View Direction、Vertex Color、Fresnel |
| UV 变换 | Tiling and Offset（UV/Tiling/Offset → Out） |
| 主节点（Master Stack） | **MasterLit**（受光）、**MasterUnlit**（不受光）、**MasterDecal**（贴花）、**MasterFullscreen**（全屏后处理） |

每个主节点暴露顶点/片元两级输出端口组；把计算结果连入对应端口即完成着色逻辑。
模板图（如默认 Unlit 模板）演示了 `Sample Texture 2D × Color → 主节点 Albedo` 的
最小连线。

## 编译

- **Compile** 把图确定性地编译为 XEngine 着色器 DSL：同一张图**同时生成
  GLSLPROGRAM 与 SLANGPROGRAM 两种程序块**，再经引擎着色器编译器（Slang/glslang
  工具链）跨六个图形后端使用；
- Lit 目标自动接入前向光照 include（光源列表、阴影采样与普通材质一致）；
- 编译失败时窗口显示错误信息，修正连线或端口类型后重试；
- 保存后，引用该着色器的材质即时生效。

## 工作流建议

1. 从 Create 菜单建 Lit 或 Unlit 模板起步；
2. 先在属性侧栏定好要对材质暴露的参数（Tiling、主色、强度等）；
3. 用数学节点把输入变换到主节点端口，随时 Compile 验证；
4. 复杂光照/后处理效果分别选 MasterLit / MasterFullscreen 目标。

## 相关页面

- 着色器 DSL 与材质系统：[着色器与材质](../guide/shader-material.md)
- 全屏图与后处理栈配合：[后处理与 Volume](../guide/postprocessing.md)
- 管线对接与渲染路径：[Standard Render Pipeline](../guide/rendering-pipeline.md)
- 着色器图资产 API：[ShaderGraphAsset](xref:XEngine.Runtime.Rendering.ShaderGraphAsset)
