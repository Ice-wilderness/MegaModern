# Proposal

## Why

MegaModern（v0.8.1）的底层下载、Meta-MAC 校验、事件驱动自动坏块修复与稀疏 6 帧视频预览引擎已经达到较高工程完成度，但前端 UI 与交互仍停留在传统“表单 + 多层模态弹窗”模式：新建下载、视频预览、放大看图、任务详情和偏好设置各自弹窗且割裂上下文，视频选片链路繁琐，队列密度与批量操作不足，视觉上也缺少 Windows 11 原生 Fluent / Mica 的现代桌面质感。通过一次系统性的四阶段界面与交互现代化升级，在不引入第三方 UI 依赖、不破坏现有下载内核的前提下，把专业能力转化为直观、顺手、现代化的桌面工作台体验。

## What Changes

- **Windows 11 原生 Fluent / Mica 窗口与视觉基础焕新**
  - 通过原生 Win32 / DWM 属性启用 Windows 11 圆角窗口、系统投影与 Mica / Mica Alt 背景材质（在不支持的系统版本平滑回退至纯色层次）。
  - 规范化自定义标题栏（关闭键红底悬停、最大化/还原图标实时同步、去除侧栏重复品牌标题、修复侧栏导航图标选中着色）。
  - 升级全局设计系统：用三层背景表面与极淡高光描边替代硬 1px 线框，移除文字发虚的 `Opacity` 悬停策略，启用等宽数字（Tabular Numerals）与按文件类型区分的低饱和语义色。
  - 接入 Windows 任务栏原生进度条（`TaskbarItemInfo`），以右下角非阻塞悬浮 Toast 替代挤压页面布局的提示横幅，并改为自动记忆窗口位置与尺寸（同时保留旧版 `settings.json` 兼容）。
- **下载队列工作台与任务检查器升级**
  - 瘦身顶部统计面板为紧凑状态带，新增 60 秒实时下载速度面积折线图（Sparkline），并将“限速”“并行/连接数”升级为可点击的原地快捷控制 Popover。
  - 为任务队列增加“舒适卡片 / 紧凑单行”双密度切换、多选（Ctrl/Shift）与底部悬浮批量操作栏、按分享批次/文件夹折叠分组以及拖拽调整排队优先级。
  - 新增主窗口右侧可收起的「任务检查器抽屉（Inspector Drawer）」，可视化呈现单任务实时速度、分块校验/自动修复依据、保存路径快捷操作与历史错误时间轴，替代纯文本 `MessageWindow` 详情弹窗。
- **内嵌式链接导入与媒体选片台重构**
  - 将“新建下载”与“视频截图预览”整合为主窗口内的全幅工作区视图（侧栏或顶栏一键切换，不阻断主界面状态感知），保留拖拽文本/`.txt` 导入与 `Ctrl+N` 快捷键。
  - 主界面获焦时提供非侵入式剪贴板链接感知胶囊（不自动弹窗，点击后一键粘贴并解析）。
  - 待下载列表支持“文件类型 / 原始目录树”双视图、关键字搜索与体积筛选/排序，并实时展示已选总大小与当前配额状态联动预警。
  - 视频行直接内嵌 6 帧横向电影胶片条（Filmstrip）并支持鼠标悬停扫帧（Hover Scrubbing）；提供左右分屏「选片台」模式与 `↑/↓`、`Space`、`Delete`、`Enter` 键盘极速筛选，点击帧图在当前窗口内打开半透明黑底 Lightbox 灯箱（支持左右切帧、滚轮缩放、`Esc` 关闭），消除多层嵌套弹窗。
- **内嵌式 Windows 11 卡片化偏好设置页**
  - 将独立模态 `SettingsWindow` 重构为侧栏内嵌设置视图，采用 Windows 11 风格分组卡片与右侧控件布局。
  - 以分段开关（Segmented Control）、数值步进器/滑块、限速快捷预设胶囊替换原有纯文本手填输入框；取消手填主窗口/新建窗口宽高像素项，改为自动记忆窗口几何并在设置中提供“重置窗口布局”。

## Capabilities

### New Capabilities
- `win11-fluent-shell`: 定义 Windows 11 原生 Fluent / Mica 窗口壳体、标题栏规范、三层表面与语义色设计系统、任务栏进度映射、悬浮 Toast 通知以及自动窗口几何持久化行为。
- `transfer-queue-workbench`: 定义下载队列顶部紧凑仪表盘与速度折线图、原地快捷参数 Popover、舒适/紧凑双密度视图、多选与底部批量操作栏、分享批次/文件夹折叠分组、拖拽优先级重排以及右侧任务检查器抽屉行为。
- `media-import-studio`: 定义主窗口内嵌式链接导入工作区、非侵入式剪贴板链接感知、目录树/分类/搜索/体积筛选、视频行 6 帧胶片条与悬停扫帧、左右分屏键盘选片台、页内 Lightbox 灯箱以及选中总大小与配额预警联动行为。
- `embedded-preferences`: 定义侧栏内嵌式 Windows 11 分组卡片偏好设置页、现代交互控件（分段选择器、步进器、限速预设）、即时生效与校验规则、重置窗口布局及旧版 `settings.json` 向后兼容行为。

### Modified Capabilities

## Impact

- **受影响源码**：仅限于 `src/MegaModern.App/`（`App.xaml`、`ThemeManager.cs`、`App.xaml.cs`、`MainWindow.xaml/.cs`、`MainViewModel.cs`、`Models.cs`、`AppStore.cs`、`AddFileRow.cs`，以及新增的内嵌工作区视图、检查器抽屉、灯箱覆盖层、Toast 与 Win32/DWM 辅助模块；原 `AddWindow`、`VideoPreviewWindow`、`SettingsWindow` 逐步退场或由内嵌视图替代）。
- **核心引擎与协议层**：`src/MegaModern.Core/` 保持稳定，仅在需要向任务检查器暴露已有分块修复进度/历史摘要时补充只读数据投影，不改动加密、传输与配额核心协议。
- **依赖策略**：保持零第三方 NuGet UI 框架依赖，继续纯 .NET 10 / WPF + Win32 DWM P/Invoke，确保便携发布包体积与可控性。
- **数据与兼容性**：`AppSettings` 与 `SavedTransfer` 新增字段提供安全默认值，旧版本 `settings.json` 与 `queue.dat`（DPAPI 加密）升级后无损加载。
- **验证与回归体系**：同步更新 `UiVerification`、`AppearanceVerification`、`InteractionVerification`、`PreviewBrowserVerification` 及 `--render-preview` 渲染截屏基线，确保 WPF 零数据绑定错误并覆盖新增交互路径。
