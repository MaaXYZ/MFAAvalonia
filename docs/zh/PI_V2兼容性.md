# 桌面端 ProjectInterface V2 兼容性

本次适配以 MaaFramework PI v2.13.0 为目标。`interface.json` 顶层的 `interface_version` 仍是数字 `2`。子进程收到的 `PI_INTERFACE_VERSION` 不是原生模块能力列表；能否连接还取决于平台、运行时和项目打包的模块。

## 资源作者需要注意的变化

- 桌面 Agent 和 `pretask` 都会收到 `PI_USER_DATA_DIR`。这是用户数据根目录的绝对路径，不要假定它和子进程工作目录相同。
- `hotkey` 保存如 `Ctrl+Shift+A` 的字符串。`{start}` 和 `{start}.primary` 均替换为主键整数，`{start}.modifier1` 和 `{start}.modifier2` 按保存顺序取修饰键。仍接受 `{start.primary}` 等旧写法。引用不存在的修饰键或没有映射的按键会报错，不会补 `0`。当前支持常用 Win32 VK、Android KeyEvent 和 Linux evdev 键码；Linux 可设置 `use_win32_vk_code`。
- `win32.deferred_binding: true` 跳过选窗和连接后的截图测速。不能同时指定 `class_regex` 或 `window_regex`。任务应先执行不依赖截图的节点，再用 `BindTarget` 绑定窗口。普通 Win32 控制器仍需有效窗口。
- Win32 鼠标支持 `AnchoredTouch`，不应用于键盘。旧项目或保存配置里的 `PostThreadMessage` 改用 `PostMessage`，因为原生实现已移除。
- `Custom` 可用 `platforms` 筛选宿主。`custom.library` 使用相对于入口清单目录的路径，不接受绝对路径、越界路径或符号链接。列出控制器时不加载动态库。连接会以客户端权限执行项目代码，只应连接受信任的项目。
- Linux `Weston` 从所选窗口的 `class_name` 获取 socket。`PipeWire` 支持选择 Gamescope 实例（`pipewire_source` 默认为 `Gamescope`）；`Libei` 使用所选 Gamescope 实例提供的 EIS socket。只保存显示编号及需要选择的 Wayland socket，连接时重新枚举 PipeWire 节点与 EIS socket，不将它们写进项目配置。使用 `Wlr` 输入时仍需 Wayland socket。
- iOS 支持预设 `udid` 或用托管 Toolkit 枚举选择设备，需自行准备 xdb Server、配对及 DDI。
- `Node.*.Cancelled` 只显示同名 focus 模板，默认不追踪。任务级取消记为停止，不按失败继续执行。

## 运行时限制

托管绑定 `Maa.Framework`、桌面 `Maa.Framework.Runtimes` 与 Android arm64/x64 原生运行时已统一为 `6.0.0`。Win32 延迟绑定、Custom、Linux 和 iOS 使用官方托管接口；任务取消直接读取 `MaaJobStatus.Cancelled`。Android 仍沿用自己的平台控制器与 Agent 启动流程。

PI `main` 文档中的 Browser、HarmonyOS、Win32ChildSession 和 macOS Gesture 尚不在 MaaFramework 6.0.0 原生发行版中。Linux PipeWire 的 `Portal` 模式也暂不开放：6.0.0 虽提供 Portal Helper，但文件描述符要到原生连接阶段才被接管，前置初始化失败时没有可靠的回收约定。`Portal` 不会回退为 `Gamescope`。这些不可用的控制器不列入选择列表；项目显式声明了控制器但全部不可用时，不会自动补入 Adb 或 Win32。
