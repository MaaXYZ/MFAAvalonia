# SukiUI 上游同步记录

MFA 使用源码分支，不是官方 NuGet 包。2026-12-22 对照 `kikipoulet/SukiUI` 的 `main` 提交 `c1371e87caf5b1d65280d6de131c270a4efbd29a`（2026-12-04）**选择性移植**。这不是完整的上游快照，不能用上游目录覆盖本目录。

## 新功能入口

`SukiTheme` 仍从 `Theme/Index.axaml` 加载，原有 `suki` 命名空间不变。以下示例均可单独使用，不需要切换整套主题：

```xml
<CheckBox Classes="Animated" Content="启用" />
<TabControl Classes="Animated">
    <TabItem Header="任务" />
    <TabItem Header="设置" />
</TabControl>
<suki:GlassCard Classes="LiquidBorder" BlurBackground="True" />
<TextBox suki:TextBoxExtensions.ResetText="100" suki:TextBoxExtensions.Unit="ms" />
<NumericUpDown suki:NumericUpDownExtensions.Prefix="延时" suki:NumericUpDownExtensions.Unit="ms" />
<StackPanel suki:Compactness.Level="Compact" />
```

- 全局密度：`SukiTheme.GetInstance().ChangeCompactness(SukiCompactness.Compact)`，可选 `SuperCompact`、`Compact`、`Normal`、`Big`。只影响接入密度资源的控件，`Normal` 保留 MFA 常用尺寸。
- 动效：`SukiUI.ControlsAnimation.SukiAnimationTheme.Use(SukiAnimationProfile.Lite)`，可选 `Normal`、`Lite`、`Minimal`。只影响后续使用 Motion 的动画，不会接管 MFA 原有的过渡。
- `VerticalStepper.Steps` 可绑定 `VerticalStepItem` 列表。`PropertyGrid` 只显示带 `[Category]` 的属性，支持 `[PropertyGridIgnore]` 和 `[PropertyGridOptions(nameof(选项源))]`。
- `SukiSideMenu.UseCustomContent` 默认为 `false`，选择项提供 `PageContent`；设为 `true` 后，侧栏选中项与 `Content` 独立。`SukiDialog.BackgroundStyle` 默认 `Flat`，可选 `Blur`。
- 窗口 `WindowChromeMode` 默认 `Auto`，可选 `Windows`、`MacOS`。`ShowTitle` 只控制内置标题文本，`IsTitleBarVisible` 控制整条标题栏。保留 `NonClientAreaContent`、`NonClientAreaContentIsHitTestVisible` 和 `RightWindowTitleBarControls`。`RenderScaleX` / `RenderScaleY` 默认为 1，背景、内容和窗口内的 Hosts 共用一次缩放，不额外套用 MFA 自身的 DPI 缩放。

## 同步边界

| 上游改动 | MFA 兼容策略 |
| --- | --- |
| `SukiWindow` / `SukiMainHost`，原生 macOS 窗口操作、新窗框及缩放 | 以同一上游提交的 `Controls/Suki/Windowing` 为基础重构。`WindowDecorationsTheme` 仅应用于 `SukiWindow`，避免 Avalonia 12 重复画标题和按钮，不覆盖普通窗口装饰。保留 MFA 自定义标题、置顶等交互、背景图层、全屏还原与 Linux 缩放边缘；Windows 最大化按钮使用 Avalonia 的 `MaximizeButton` 角色替代手写命中测试。 |
| `SukiSideMenu` / `SukiSideMenuItem` | 采用上游 `Controls/Suki/Navigation/SukiSideMenu` 模板、Motion 与密度资源。接回 `FooterMenuItems`、`FooterMenuItemsSource`、`FooterActionsContent`、`ClosePaneLength` 和触控导航；底部入口与操作区独立于折叠的 Footer。`RootViewContent.axaml` 局部覆盖行距、内边距等资源，保留 150 宽的展开布局与 `Glass` 背景部件。收起时只缩小 `PART_HoverPlate` 和 `PART_SelectionPlate`，不改变菜单行的布局宽度。 |
| `ComboBox` / `ComboBoxItem` | 采用上游 `Controls/Standard/Pickers/ComboBox` 的 `ControlTheme`、可编辑输入、按压和下拉动效，接回 `PART_SearchBox`、搜索字段、滚轮与方向键防误选、`LimitWidth`（1.2 倍）和选中指示条。仅启用搜索时使用非虚拟化列表，确保视口外条目可搜索。 |
| `AutoCompleteBox` | 采用上游 `Controls/Standard/TextInput/AutoCompleteBox` 的编辑器、验证和毛玻璃弹层，保留清空按钮和 MFA 圆角。使用原生 `PART_Popup`，不接管其开关。 |
| `SettingsLayout` / `ListBox` | 保留本地模板，包括设置页窄屏顶部导航。 |
| `CheckBox` / `TabControl` / `GlassCard` | 默认保留 MFA 的勾选/三态部件、标签页布局和单边框；上游绘制勾选、滑动指示器及深色渐变边框按上述类名启用。 |
| 主题、字体及包拆分 | 保留 `CultureInfo`、简繁中/英/日/韩、阿里巴巴普惠体、自定义主题删除，以及内置 DataGrid、ColorPicker 和 ConditionalXAML。`SukiUI.Motion/*.cs` 纳入 `SukiUI/Motion`，不新增运行时程序集。未引入 Demo、Dock、HyperGraphics 等独立项目。 |

## Avalonia 12 对照记录

上游 PR #598（`e710911`）用 `git diff -w e710911^1 e710911 -- SukiUI` 核对净改动。下列记录指功能移植，不表示本仓库合并了上游 Git 历史。

- `a8e0712`、`21077a6`、`a359ee2`：窗口使用审查点的新版实现，见上表。已核对剪贴板、顶层窗口访问、文件选择器、触控弹窗及树节点缩进；树节点主题在 `Controls/Standard/Collections/TreeView`。项目仍使用 MFA 的 `net10.0`、Avalonia `12.2.2` 和 SkiaSharp 依赖，不照搬上游打包配置。
- `b9800a0`、`a1d28d5` 的输入部分：模板改用 `PlaceholderText`、`UseFloatingPlaceholder`，传递提示色、光标及输入属性。`PasswordBox.Watermark`、`NumericUpDownExtensions.UseFloatingWatermark` 是本地兼容别名；`ComboBoxExtensions.SearchWatermark` 仍控制搜索框而非选中项提示。
- 侧栏：PR #598 只涉及搜索提示与触控平台设置。高亮和页面不同步源于本地额外注册的 `SelectedItem`，现在仅用 `TreeView.SelectedItem`。主菜单由 `TreeView` 处理，底部独立 `ItemsControl` 的点击和轻触也写回同一选中项。参照 `a1d28d5`、`9bf6565` 对齐动态筛选、展开状态和按钮位置枚举。使用继承的 `TreeViewItem.Header`（`object`），搜索时转为文本；不重新注册同名属性。
- `c3a661d`：`GlassCard` 和模糊弹窗使用 Avalonia 12.2 的 `BackdropEffect`，不替换 MFA 窗口背景。
- `27a3ddf`、`50a9464`、`a7ce56d` 的侧栏动效和布局已按审查点移植。初始收起时用菜单模板的名称作用域定位按钮内的 `PART_ExpandIcon`，避免首次布局时图标还未进入视觉树。
- 下拉弹层（含 `e948771`）：`ComboBox` 的空 `PART_Popup` 只为满足原生模板契约，实际弹层为 `PART_SukiPopup`，开关由 `SukiPopupMotion` 独占。不要再绑定 `IsOpen` 或另加关闭处理。两个下拉控件的真实弹层均显式设置 `InheritsTransform=True`：在 MFA 窗口内，弹层宿主位于缩放区域外。不要为所有 Overlay 全局启用该设置。

## 下一轮同步

1. 在独立上游仓库获取新目标，先运行 `git diff -M --name-status c1371e87caf5b1d65280d6de131c270a4efbd29a <目标提交> -- SukiUI SukiUI.Motion`。这是**上次审查点**，不是所有本地文件的共同祖先。上表跳过的重构需要单独比对完整模板和代码。
2. 本地 `3f3736c` 是上一次部分同步，旧版结构可参考上游 `5968d156cb67cc47360f3b727df11f664dfe55ca`。上游 `SukiTheme.axaml*` 对应 `Theme/Index.axaml*`；`Controls/Standard` 下已有的标准控件多在 `Theme/`，`Controls/Suki` 下已有的控件多在 `Controls/`、`Dialogs/`、`Toasts/`、`MessageBox/`。新增的模块尽量沿用上游相对路径。调整文件名后检查资源 URI 及 `SukiCompactnessCatalog.axaml`。
3. 核对 `MFAAvalonia/Assets/Style/ScenicBackgroundStyles.axaml` 的模板部件和 `MFAAvalonia/Views/Mobile/RootViewContent.axaml` 的底部导航。在项目根目录运行：

```powershell
dotnet build MFAAvalonia.Desktop
dotnet test MFAAvalonia.Background.Tests
dotnet test MFAAvalonia.Controller.Tests
dotnet test MFAAvalonia.OptionDefaults.Tests
```

`MFAAvalonia.Background.Tests/SukiCompatibilityTests.cs` 覆盖新旧模板共存、主题、导航、输入、弹窗及通知。设置 `MFAA_STYLE_EVIDENCE` 为输出目录可导出明暗主题、普通和自定义背景下的控件截图。验证下拉时分别检查窗口缩放和 MFA 内容缩放两种路径（125% 下弹层应为 125%，不是 100% 或 156.25%）。检查重复标题栏时应从 `SukiWindow` 的最外层视觉祖先检查，Avalonia 的装饰层与窗口是兄弟节点。原生窗框、GPU 模糊及 Android 触控仍需在目标系统实测。
