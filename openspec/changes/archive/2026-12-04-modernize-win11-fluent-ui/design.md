# Design

## Context

当前 `MegaModern.App`（见 `proposal.md` - Why）基于 `.NET 10` / `WPF` 构建，具有以下需要保留的关键工程约束：
- **零第三方 NuGet 业务与 UI 依赖**（`src/MegaModern.App/MegaModern.App.csproj` 仅引用 `MegaModern.Core`），用于保证 Windows x64 自包含便携目录分发的体积可控与长期可维护性。
- **既有持久化与安全边界**：`AppStore` 使用原子写入 + `.backup` 备份，`queue.dat` 通过 Windows DPAPI 加密保护分享密钥；视频预览严格限制每视频 ≤48 MiB 网络流量、128 MiB 内存 LRU 缓存，且确认前不创建下载任务。
- **进程内自动化验证体系**：项目通过 `--render-preview` 驱动 `Preview.RenderAsync` 与 `UiVerification`（148 项 UI/队列回归 + WPF 数据绑定错误监听 + 多场景截屏），所有新界面必须在无真实网络、无物理鼠标依赖的进程内自动化环境中稳定通过且零绑定错误。

## Goals / Non-Goals

**Goals:**
- 在保持纯 .NET 10 / WPF 零第三方 UI 库前提下，实现原生 Windows 11 Fluent / Mica 窗口质感与低版本安全降级。
- 将分散的模态窗口收敛为单主窗口多工作区架构（下载队列 + 导入选片台 + 偏好设置），并引入右侧任务检查器、页内 Lightbox 灯箱与悬浮 Toast。
- 保持 `MegaModern.Core` 加密、下载、校验、自动修复与稀疏预览内核稳定，仅按需增加只读状态投影。
- 保证旧版 `settings.json` 与 DPAPI 加密的 `queue.dat` 无损升级，并按四个独立可验证阶段增量交付。

**Non-Goals:**
- 不引入 `WPF-UI`、`ModernWpf`、WebView2、Electron 或第三方图表库。
- 不改动 MEGA 下载协议、AES-CTR 解密、Meta-MAC 校验算法、配额退避策略或引入账号登录/代理轮换功能。
- 不实现后台常驻全局剪贴板钩子（仅在主窗口获焦时做一次性非侵入式检测）。

## Decisions

### 1. 原生 Win32 / DWM 壳体扩展（而非第三方 Fluent 库）
- **决策**：扩展 `App.xaml.cs` 中的 `WindowTheme`，通过 `dwmapi.dll` P/Invoke 封装 Windows 11 外观属性：
  - `DWMWA_USE_IMMERSIVE_DARK_MODE (20)`：随主题同步系统深浅色；
  - `DWMWA_WINDOW_CORNER_PREFERENCE (33) = DWMWCP_ROUND (2)`：在 Windows 11（Build ≥ 22000）开启原生系统圆角与投影；
  - `DWMWA_SYSTEMBACKDROP_TYPE (38) = DWMSBT_MAINWINDOW (2)`（Mica）配合透明窗口背景与 `DwmExtendFrameIntoClientArea`（在 Build ≥ 22621 且系统开启透明效果时启用，否则自动回退至不透明三层纯色表面）。
  - 保留 `WindowChrome`（`CaptionHeight="40"`）承载自定义标题栏，关闭键使用标准红底悬停（`#C42B1C`），最大化键通过样式触发器同步 `\uE922` / `\uE923` 图标并在最大化时将窗口内容边距补偿为系统最大化边界，避免外框裁切。
- **理由**：零外部依赖、启动开销极低，且可控降级能确保 Windows 10 及 `--render-preview` 离屏 `RenderTargetBitmap` 截屏稳定不出现透明黑底。
- **备选方案**：引入 `WPF-UI` 或 `Fluent.WPF`。因引入额外 NuGet 依赖树、与现有高度定制的 `DynamicResource` 主题机制和进程内 UI 测试存在磨合成本而放弃。

### 2. 三层表面色板与无 `Opacity` 悬停设计系统
- **决策**：重构 `ThemeManager.cs` 与 `App.xaml` 资源字典，建立语义化设计令牌：
  - 表面层级：`CanvasBg`（主底色）、`SidebarBg`（侧栏/抽屉层）、`CardBg`（卡片层）、`CardHoverBg`、`ControlBg`、`ControlHoverBg`、`ControlPressedBg`、`ElevatedBg`（Popover/Toast/菜单层）；
  - 描边与状态：`HairlineStroke`（低对比半透明描边）、`FocusStroke`、`Danger`、`DangerHover`、`SuccessSoft`、`WarningSoft`；
  - 文件类型语义色：为 `Video / Audio / Archive / Document / Application / Image / Other` 各定义前景色与低饱和柔和底色（深/浅色双套配比，确保 WCAG 可读性）。
  - 彻底移除按钮模板的 `Opacity="0.82"` 悬停，改由背景色与细描边过渡反馈；为速率、进度、体积、时间文本定义统一样式 `TabularNumberText`，设置 `Typography.NumeralAlignment="Tabular"`。
- **理由**：解决现有界面“1px 硬线框 + 按钮悬停文字发虚 + 实时数字抖动”三大视觉短板，同时继续利用 `DynamicResource` 实现全应用即时主题切换。

### 3. 单壳体多工作区视图架构与非阻塞 Overlay 层
- **决策**：将 `MainWindow` 重构为“常驻侧栏 + 右侧动态工作区宿主 + 顶层覆盖层”结构：
  - `WorkspaceMode`：`Queue`（全部/进行中/已暂停/已完成/需要处理共用队列视图）、`Import`（内嵌式新建下载与视频选片台）、`Preferences`（内嵌式偏好设置）。
  - 拆分 3 个独立 `UserControl` 及其 ViewModel：`QueueWorkspaceView`、`ImportStudioView`（`ImportStudioViewModel`）、`PreferencesView`（`PreferencesViewModel`）。`ImportStudioViewModel` 随主窗口生命周期常驻，切换回队列时不销毁待选列表和进行中的视频预览任务；仅在显式退出应用或用户“清空列表”时取消未完成预览。
  - 顶层 `Grid` 叠加两层非阻塞 Overlay：`LightboxOverlay`（半透明遮罩 + 帧图缩放/左右切换 + `Esc` 优先拦截）与 `ToastHost`（右下角堆叠浮层，常规提示 3.5 秒自动淡出，持久性错误支持手动关闭）。
  - 保留 `RemoveTaskWindow`（扩展支持单任务与多任务汇总移除确认）和 `FolderPickerWindow`（同步应用 Win11 壳体样式）；逐步退场模态 `AddWindow`、`VideoPreviewWindow`、`SettingsWindow`。
- **理由**：消除 4 层模态弹窗嵌套，用户选片与改设置时始终保留配额与后台下载上下文，且整体状态流更清晰。
- **备选方案**：使用独立无模式子窗口（Modeless Windows）。在多窗口焦点管理、任务栏图标杂乱以及窄屏体验上不如单壳体工作台整洁。

### 4. 队列工作台：速度折线图、原地 Popover、双密度、分组、多选与检查器
- **决策**：
  - **60 秒速度折线图**：`MainViewModel` 维护固定容量 60 的环形采样缓冲区（每秒刷新），新增零依赖轻量控件 `SpeedSparkline` 继承 `FrameworkElement`，在 `OnRender` 中直接用 `StreamGeometry` 绘制平滑折线与纵向渐变填充区域。
  - **原地快捷 Popover**：顶栏限速胶囊与底栏并发胶囊使用 WPF `Popup`（`StaysOpen="False"`，跟随 `ElevatedBg` 样式），内部复用预设胶囊按钮与轻量步进器，修改后直接调用 `MainViewModel.ApplySettingsAsync` 生效并持久化。
  - **双密度与多选批量栏**：队列 `ListBox` 启用 `SelectionMode="Extended"` 并保留 `PointerScrollGuard` 防止半露出行点击跳动；通过 `DataTemplateSelector` 在舒适卡片与紧凑单行（约 52px 高）间切换。当选中项数 ≥2 时，队列底部以悬浮圆角卡片显示上下文批量操作栏（继续、暂停、置顶优先、移除、取消选择）。
  - **批次分组与拖拽排序**：`TransferItem` 与 `SavedTransfer` 新增可选字段 `BatchId`、`BatchTitle`、`SortOrder`。一次多文件/文件夹导入生成共享 `BatchId` 与顶层文件夹名 `BatchTitle`；开启分组视图时将同 `BatchId`（且 ≥2 项）聚合为可折叠组卡片（组头汇总进度、大小并提供整组暂停/继续/移除），单文件项直出。拖拽重排与“置顶优先”更新 `SortOrder` 并同步刷新 `Items` 顺序，调度器 `Pump()` 自然按序分配下载槽位。
  - **右侧任务检查器抽屉**：主工作区宽 ≥1160px 时作为右侧可收起分栏（~340px）展示；在 940–1159px 窄窗口下自动转为右侧覆盖式抽屉，避免挤压主队列。检查器展示文件元信息、完整路径快捷按钮、单任务近期速率、以及从 `TransferItem` / 续传事件摘要投影出的校验与自动坏块修复依据列表。
- **理由**：每项增强都直接复用现有 `MainViewModel` 调度与持久化闭环，不破坏虚拟化滚动性能（`VirtualizingPanel.ScrollUnit="Pixel"`）。

### 5. 媒体选片台：胶片条悬停扫帧、分屏键盘流与目录树双视图
- **决策**：
  - **位图解码与缓存联动**：在 `AddFileRow` 中懒加载冻结态 `IReadOnlyList<PreviewTile>`；沿用既有 128 MiB 预览字节 LRU 淘汰机制，当某行被淘汰或移除时同步释放其 `PreviewTile` 位图引用。
  - **胶片条与悬停扫帧**：新建 `FilmstripPreviewControl`，已生成预览时在行内展示当前帧缩略图 + 底部 6 段微进度指示条 + 时间戳徽标；鼠标移动按 `Math.Clamp((int)(x / width * frameCount), 0, frameCount - 1)` 切换显示帧，鼠标离开回落至封面帧（默认第 2 帧或首个有效帧），零网络请求、零重解码。
  - **左右分屏选片台 & 键盘流**：提供 `List` / `Studio` 视图切换。`Studio` 模式下左侧为紧凑虚拟化列表，右侧固定展示当前焦点项的 3×2 自适应帧网格、时长/体积/流量与快捷操作；通过 `PreviewKeyDown` 响应 `↑/↓`（切项）、`Space`（切换 `Included`）、`Delete`（移除并顺滑移交焦点）、`Enter`（打开页内 `LightboxOverlay`）。输入框获焦时自动让步，避免拦截正常打字。
  - **目录树视图**：根据 `RemoteFile.RelativeDirectory` 构建内存树 `ImportFolderNode`（三态 `bool? IsChecked` 与 `AddFileRow.Included` 双向同步），用户可在“文件类型”与“目录树”间自由切换，并与关键字搜索、最小体积过滤、排序器组合工作。
  - **非侵入式剪贴板感知**：在 `MainWindow.Activated` 时仅当 `Settings.ClipboardWatchEnabled` 为真且未处于导入编辑态时，受 `try/catch` 保护读取一次文本，调用 `MegaLink.ExtractCandidates` 与 `MegaLink.Parse` 校验有效链接数量，并用内容哈希去重（已忽略或已解析的同段文本不再弹出）。

### 6. 设置模型向后兼容与窗口几何记忆
- **决策**：
  - 在 `AppSettings` 记录类型末尾追加带默认值的可选属性：`double? WindowLeft = null`、`double? WindowTop = null`、`QueueDensity QueueDensity = QueueDensity.Comfortable`、`bool GroupByBatch = true`、`bool ClipboardWatchEnabled = true`。保留既有 `WindowWidth`、`WindowHeight`、`StartMaximized` 作为自动记忆存储字段（旧版 `AddWindowWidth` / `AddWindowHeight` / `AddStartMaximized` 保留为可忽略兼容字段以防旧 JSON 报错或直接依靠 `System.Text.Json` 默认忽略未知属性并放宽 `AppStore` 校验）。
  - 主窗口仅在非最小化状态下记录 `RestoreBounds`，并在 `SizeChanged`/`LocationChanged` 防抖后持久化；启动恢复时结合 `System.Windows.Forms.Screen.AllScreens`（项目已启用 `<UseWindowsForms>true</UseWindowsForms>`）检查窗口矩形是否与任一屏幕工作区有足够交集，否则自动约束并居中到主屏工作区。
  - 偏好设置页内嵌到侧栏，控件变更通过即时验证后立即调用 `ApplySettingsAsync` 落盘，并弹出轻量 Toast 提示；移除手填像素宽高字段，提供“重置窗口布局”按钮。

## Risks / Trade-offs

- **[Risk] Windows 11 Mica 材质与 WPF 离屏 `RenderTargetBitmap` 截屏兼容性差异** → **Mitigation**：在 `--render-preview` 模式或系统不支持/关闭透明时强制走纯色三层降级画刷，且在 `WindowTheme` 中做好 `DwmSetWindowAttribute` 返回值容错，不因 DWM 调用失败抛异常。
- **[Risk] 队列同时支持分组折叠、拖拽重排与虚拟化列表容易产生滚动跳动或性能回退** → **Mitigation**：分组模式采用扁平化展示投影列表（组头项 + 展开态子项同属一个虚拟化 `ItemsControl`/`ListBox`），避免嵌套 `ScrollViewer` 破坏虚拟化；拖拽排序仅在同层级或平铺视图生效并配合明确插入指示线，复用 `PointerScrollGuard` 防止半露出行跳动。
- **[Risk] 胶片条列表同时渲染大量已预览视频缩略图导致内存上涨** → **Mitigation**：列表启用 UI 虚拟化回收容器，位图严格执行 `DecodePixelWidth` 限制与 `Freeze()`，并与既有 128 MiB 预览 LRU 淘汰机制联动清理，当前选中/查看项受 LRU 保护。
- **[Risk] 移除旧模态窗口（`AddWindow` / `VideoPreviewWindow` / `SettingsWindow`）会破坏现有 148 项进程内 UI 自动化回归** → **Mitigation**：按四阶段增量推进——第 1、2 阶段保持旧窗口完整可跑，第 3、4 阶段完成内嵌工作区并同步迁移 `UiVerification` / `AppearanceVerification` / `InteractionVerification` / `PreviewBrowserVerification` 及 `--render-preview` 截屏矩阵后再清理旧窗口，确保每个阶段结束时 `.\build.ps1 -Target Verify` 全绿。
- **[Risk] 剪贴板在 Windows 上被其他程序短暂锁定时调用 `Clipboard.GetText()` 抛出 `COMException`** → **Mitigation**：所有剪贴板读取包裹在带异常吞咽的轻量工具函数中，锁定时静默跳过本次检测，不弹窗报错也不阻塞 UI 线程。

## Migration Plan

1. **按四阶段独立交付、逐阶段验收**：
   - 阶段 1（Win11 Fluent 壳体与视觉基础）：完成 `WindowTheme`、`ThemeManager`、`App.xaml`、标题栏规范、任务栏进度、Toast、窗口几何自动记忆，跑通全量验证并核对深浅主题截屏。
   - 阶段 2（队列工作台与检查器）：完成紧凑状态带 + 速度折线图、原地限速/并发 Popover、双密度视图、多选批量栏、批次分组、拖拽排序与右侧任务检查器，同步新增对应 UI 回归用例。
   - 阶段 3（内嵌导入与视频选片台）：引入 `ImportStudioView` + 剪贴板胶囊 + 目录树/搜索/体积筛选 + 胶片条扫帧 + 分屏键盘选片台 + 页内 Lightbox，迁移原 `AddWindow` / `VideoPreviewWindow` 相关测试后下线旧窗口。
   - 阶段 4（内嵌卡片化偏好设置页）：引入 `PreferencesView` 分组卡片与现代控件，验证 v0.8.1 旧版 `settings.json` 升级兼容并迁移原 `SettingsWindow` 测试后下线旧窗口，最后统一做全套深浅色与最小窗口截屏审查。
2. **数据与回滚安全**：新增配置与队列字段均向后兼容且保留 `.backup` 自动备份；若某阶段需要回退，只需回退对应提交即可恢复，无需手动迁移用户 `%LOCALAPPDATA%\MegaModern` 数据目录。
