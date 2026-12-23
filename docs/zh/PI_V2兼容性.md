# 桌面端 ProjectInterface V2 兼容性

本次适配以 MaaFramework PI v2.13.0 为目标。`interface.json` 顶层的 `interface_version` 仍是数字 `2`。子进程收到的 `PI_INTERFACE_VERSION` 不是原生模块能力列表；能否连接还取决于平台、运行时和项目打包的模块。

## 资源作者需要注意的变化

- 桌面 Agent 和 `pretask` 都会收到 `PI_USER_DATA_DIR`。这是用户数据根目录的绝对路径，不要假定它和子进程工作目录相同。
- `hotkey` 保存如 `Ctrl+Shift+A` 的字符串。`{start}` 和 `{start}.primary` 均替换为主键整数，`{start}.modifier1` 和 `{start}.modifier2` 按保存顺序取修饰键。仍接受 `{start.primary}` 等旧写法。引用不存在的修饰键或没有映射的按键会报错，不会补 `0`。当前支持常用 Win32 VK、Android KeyEvent 和 Linux evdev 键码；Linux 可设置 `use_win32_vk_code`。
- `win32.deferred_binding: true` 跳过选窗和连接后的截图测速。不能同时指定 `class_regex` 或 `window_regex`。任务应先执行不依赖截图的节点，再用 `BindTarget` 绑定窗口。普通 Win32 控制器仍需有效窗口。
- `Custom` 可用 `platforms` 筛选宿主。`custom.library` 使用相对于入口清单目录的路径，不接受绝对路径、越界路径或符号链接。列出控制器时不加载动态库。连接会以客户端权限执行项目代码，只应连接受信任的项目。
- Linux `Weston` 从所选窗口的 `class_name` 获取 socket。iOS 支持预设 `udid` 或枚举选择设备，需自行准备 xdb Server、配对及 DDI。
- `Node.*.Cancelled` 只显示同名 focus 模板，默认不追踪。任务级取消记为停止，不按失败继续执行。

## 运行时限制

桌面端保留 Maa.Framework 5.10.0 和 Maa.Framework.Runtimes 6.0.0。`PiNativeController` 暂用稳定版 C API 接入 Win32 延迟绑定、Custom、Linux 和 iOS，待托管绑定提供对应工厂后替换。

Browser、HarmonyOS、Win32ChildSession、macOS Gesture、Linux PipeWire / Libei 暂未接入。当前不可用的控制器不列入选择列表。项目显式声明了控制器但全部不可用时，不会自动补入 Adb 或 Win32。Android 的平台控制器与 Agent 启动路径独立，不在本次桌面适配范围内。
