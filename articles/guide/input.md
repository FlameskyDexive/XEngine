# 输入系统

输入分两层：**平台层**（`XEngine.Runtime.InputManagement`，随引擎内置）把键鼠、手柄、
触控与文本输入抽象为统一接口；**动作层**由 `com.xengine.inputsystem` 包提供
（InputActionAsset、多动作表、控制方案、交互式重绑定）。两层可独立使用，也可叠加。

## 平台层：Input 门面

[Input](xref:XEngine.Runtime.Input) 是静态门面，直接轮询当前平台状态：

- 键盘：`GetKey` / `GetKeyDown` / `GetKeyUp`；文本输入用 `InputString` /
  `GetPressedChar`（IME 组合文本经 `TextInputState` 与 `SetTextInputEnabled` 管理，
  支持软键盘类型与安全输入选项）。
- 鼠标：`GetMouseButton(Down/Up)`、`MousePosition`、`MouseDelta`、`MouseWheelDelta`；
  锁定光标时仍有增量值可用。
- 手柄：`GetGamepadButton(Down/Up)(gamepadIndex, button)`，多手柄按索引区分。
- 触控：`HasTouchSupport` / `TouchCount` / `GetTouch(i)`；支持触点历史采样
  （`GetTouchHistory`），为手势识别提供轨迹数据。
- 事件式回调：`OnKeyEvent`、`OnMouseEvent`、`OnTextInput`。
- `Clipboard` 读写剪贴板。

### 处理器栈

平台后端实现 `IInputHandler` 并压入 `Input.PushHandler` 栈：UI 覆盖层、暂停菜单、
输入框可以临时压入自己的处理器截获输入，弹出后 `PopHandler` 恢复；XGUI 的
[EventSystem](ui-xgui.md) 也消费这条链路上的输入。`InputInjector` 支持程序化注入输入
事件，`InputReplay` 把输入流录制为可回放数据（自动化测试与演示模式的基础设施）。

## 动作层：InputAction

引擎 Runtime 自带轻量动作抽象（[InputAction](xref:XEngine.Runtime.InputAction) /
[InputActionMap](xref:XEngine.Runtime.InputActionMap) /
[InputBinding](xref:XEngine.Runtime.InputBinding)）：

```csharp
var jump = new InputAction("Jump", InputActionType.Button);
jump.AddBinding(KeyCode.Space);
jump.AddBinding(GamepadButton.A);
jump.Performed += ctx => DoJump();
jump.Enable();

// 轮询：仅本帧按下
if (jump.WasPressedThisFrame()) ...
```

要点：

- 事件三相位：`Started` / `Performed` / `Canceled`；也支持 `ReadValue<T>()` 读取
  轴类值（InputActionType.Value/Axis）。
- 绑定可挂键盘键、鼠标键、手柄键或**复合绑定**（`InputCompositeBinding`，如 2D 向量
  的 WASD 组合）；交互样式由 `InputInteractionType` 配置：`Default`、`Press`、
  `Release`、`Hold`（长按）、`MultiTap`（连击）、`PressAndRelease`。
- 动作按 `InputActionMap` 分组（"玩家"/"UI"），运行时整组启停。

## Input System 包

`com.xengine.inputsystem` 把动作层产品化为资产工作流（可选安装，见
[包概览](../packages/index.md)）：

- **InputActionAsset**：多动作表 + 控制方案（control scheme，区分键鼠/手柄/触控）的
  单一资产，编辑器内可视化管理。
- **导入 `.inputactions` JSON**：直接导入该 JSON 格式的动作表文件，已有的动作配置
  平移进来。
- **PlayerInput** 组件：挂到玩家对象上，指定资产与默认动作表，自动启用并路由事件；
  `FindAction(name)` 查询动作，`SwitchCurrentActionMap(map)` 切换动作表。
- **交互式重绑定**：运行时监听下一个按下的键完成重绑定（改键位界面），覆盖项以 JSON
  持久化。
- **`.triggered` 轮询扩展**：动作上的语法糖式轮询接口。

## 跨平台差异

| 输入 | 桌面 | 移动/鸿蒙 | Web |
|---|---|---|---|
| 键鼠 | 全量支持 | 外设可用时支持 | 浏览器事件桥接 |
| 触控 | 视设备 | 一等公民（含触点历史） | 支持手势 |
| 手柄 | 即插即用 | 平台手柄接口 | 视浏览器 API |
| IME 文本 | 系统输入法 | 软键盘类型选择 | 浏览器 IME 事件 |

移动端文本输入与 XGUI `InputField` 协同：焦点进入输入框时选择软键盘类型，焦点切换
时重启软键盘（详见[XGUI](ui-xgui.md)）。

## 实践建议

- gameplay 判定用动作层（`WasPressedThisFrame` / `Performed`），不要在 Update 里散落
  `GetKey` 硬编码——改键位、换手柄时代价最小。
- UI 打开时压入处理器截获输入，而不是到处检查 `if (!uiOpen)`。
- 录制一段真实输入做回归测试：`InputReplay` 回放 + 帧一致性断言。
