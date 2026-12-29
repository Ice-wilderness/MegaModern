# Design

## Context

当前 `MegaModern.App`（背景与动机见 `proposal.md` - Why）基于 `.NET 10` / `WPF` 构建，所有新增视觉、交互与动效设计必须遵守以下既有架构约束：
- **零第三方 NuGet UI 依赖**：`MegaModern.App.csproj` 仅依赖 `MegaModern.Core` 与原生 WPF / Win32 API，保持便携版单目录分发的纯净与可控。
- **高吞吐虚拟化列表性能**：主下载队列 `TransferList` 与导入文件列表 `FileList` / `StudioList` 均开启 `VirtualizingPanel.IsVirtualizing="True"`、`VirtualizationMode="Recycling"` 与像素级滚动，任何动效或悬停装饰不得破坏容器虚拟化或引发逐帧布局回流（Layout Thrashing）。
- **进程内无头自动化回归与截屏基线**：`.\build.ps1 -Target Verify` 会运行 `UiVerification` 等进程内测试套件以及 `Preview.RenderAsync`（`WindowTheme.PreviewRenderMode == true`）离屏 `RenderTargetBitmap` 截屏，要求零数据绑定错误、无动画时序竞态且截屏结果 100% 确定。
- **内核隔离**：`src/MegaModern.Core/` 协议、解密、校验、修复与稀疏抽帧引擎保持原样不动。

## Goals / Non-Goals

**Goals:**
- 构建统一、克制、GPU 合成友好的原生 WPF Fluent 2 动效层，并实现系统无障碍、用户开关与测试预览模式的三级瞬时降级。
- 解决工具栏对齐瑕疵、状态/图标视觉辨识度不足、缺少键盘与双击高频直达路径、拖拽缺乏落点反馈等交互痛点。
- 所有新增控件（`FluentToggleSwitch`、平滑 `SpeedSparkline`、增强型 `Toast`、拖拽插入线与流光骨架）均保持完整键盘可达性与 `AutomationProperties` 无障碍语义。

**Non-Goals:**
- 不引入 `WPF-UI`、`HandyControl`、`CommunityToolkit`、`Lottie` 或任何第三方动画/图表库。
- 不对虚拟化列表滚动条本身做接管式惯性物理模拟（避免破坏 `PointerScrollGuard` 与触控板原生滚轮精度）。
- 双击已完成任务不直接 `Process.Start` 执行下载产物，统一采用资源管理器高亮定位（`/select`）以规避误运行不可信可执行文件的安全风险。

## Decisions

### 1. 原生 `FluentMotion` 编排器与三级门控旁路架构
- **决策**：新增静态动效服务与附加行为模块 `Controls/FluentMotion.cs`，集中定义 Fluent 2 时长与缓动令牌：
  - `Fast`（120ms，`QuadraticEase EaseOut`）：按钮按压回弹、悬停快捷栏显隐、分组箭头旋转、拨动开关滑块；
  - `Standard`（180–220ms，`CubicEase EaseOut`）：三大工作区切换（`Opacity 0→1` + `TranslateY 10→0`）、右侧检查器抽屉滑入滑出（`TranslateX 28→0`）、底部多选批量栏升降（`TranslateY 18→0`）、顶栏胶囊与悬浮 Toast 进退场、灯箱遮罩与舞台缩放（`Scale 0.96→1.0`）。
  - **三级门控开关**：`FluentMotion.ShouldAnimate` 仅在 `AppSettings.EnableAnimations && !WindowTheme.PreviewRenderMode && SystemParameters.ClientAreaAnimation` 同时为真时返回 `true`；否则直接将目标属性同步赋值为终态并清除活动动画时钟（`BeginAnimation(dp, null)`）。
  - **仅驱动合成层属性**：过渡动画严格限制在 `Opacity` 与 `RenderTransform`（`TranslateTransform` / `ScaleTransform` / `RotateTransform`），禁止对 `Width`、`Height`、`Margin` 做逐帧 `DoubleAnimation`（抽屉收起采用滑出动画 `Completed` 后再切换 `Visibility.Collapsed` 释放列宽，并在快速反向点击时取消挂起回调）。
- **理由**：兼顾 60/120fps 渲染流畅度与进程内自动化测试的零等待确定性，无需在现有测试中插入脆弱的 `Task.Delay`。
- **备选方案**：在 XAML `ControlTemplate.Triggers` 中大量编写 `EnterActions` / `BeginStoryboard`。因纯 XAML `Storyboard` 无法统一读取 `PreviewRenderMode` 与 `AppSettings.EnableAnimations` 动态旁路，且在容器回收时容易残留动画锁死属性值而放弃。

### 2. 进度平滑插值与活跃阶段流光反馈（不增加后台采样频率）
- **决策**：保持 `MainViewModel` 现有的 1 秒周期采样定时器不变，在视图层为 `ProgressBar` 引入轻量附加行为 `SmoothProgress`：
  - 当绑定目标进度单调递增时，以 `280ms QuadraticEaseOut` 平滑过渡视觉指示条宽度；当任务切换、重置或进度回退（差值 `< 0`）以及门控关闭动画时，立即同步至精确值，消除回退拖影。
  - 当任务处于 `Resolving`、`Verifying`、`Repairing` 状态，或视频缩略图处于 `PreviewBusy`、链接录入处于 `IsWorking` 状态时，在进度轨道或占位槽位叠加低对比度斜向高光平移层（`TranslateTransform` 循环动画，仅在元素 `IsVisible` 且 `ShouldAnimate` 为真时挂载，隐藏或卸载时立即停止时钟防止后台空转耗电）。
- **理由**：零核心调度改动即可彻底消除进度条“一秒一跳”的顿挫感，同时通过生命周期绑定杜绝隐藏视图的后台 GPU 空转。
- **备选方案**：将 `MainViewModel` 统计与 UI 刷新定时器提升至 30Hz（33ms）。会导致大量下载项每秒触发数十次 `PropertyChanged` 字符串格式化与绑定重算，徒增 CPU 开销。

### 3. 单调约束三次样条（Monotone Cubic Spline）升级 `SpeedSparkline`
- **决策**：重构 `Controls/SpeedSparkline.cs` 的 `OnRender` 几何生成算法：
  - 采用 Fritsch-Carlson 单调三次埃尔米特插值计算各采样点切线斜率并转换为三次贝塞尔段（`StreamGeometryContext.BezierTo`）。当相邻采样点相等或速率跌至 `0` 时强制切线水平，从数学上保证平滑曲线绝不越出 `[0, Peak]`（彻底杜绝普通 Catmull-Rom 样条在速率骤降时跌破底边基线的伪影）。
  - 在有效峰值 `> 0` 时绘制 50% 高度低对比虚线参考线、右上角等宽字体峰值标注（如 `峰值 22.4 MB/s`），以及最新采样点（右端）的双层发光圆点锚标。
- **理由**：纯 `StreamGeometry` 矢量绘制，单次渲染 <0.2ms，视觉质感直接看齐现代系统监控与旗舰下载工具。

### 4. 拖拽体验：全窗口防抖投放遮罩与队列精确插入装饰层
- **决策**：
  - **外部拖拽投放遮罩**：在 `MainWindow.xaml` 根层叠加 `IsHitTestVisible="False"` 的半透明卡片遮罩 `ExternalDropOverlay`。通过主窗口 `PreviewDragEnter` / `PreviewDragOver` / `PreviewDragLeave` / `PreviewDrop` 统一识别外部 `UnicodeText` 或 `.txt` `FileDrop`（显式忽略内部 `"MegaModern.TransferItem"` 拖拽），配合短防抖消除指针划过子控件触发的假性 `DragLeave` 闪烁。
  - **队列内部重排插入线与尾插支持**：在队列区域叠加轻量无命中测试的插入指示条（`2px` `Accent` 横线 + 首尾圆点），在 `TransferListDragOver` 中根据鼠标相对于目标 `ListBoxItem` 的纵向位置（上半区 `Before` / 下半区 `After`）实时定位指示线坐标，并在被拖拽源项上设置 `IsDragging` 视觉降噪态。扩展 `MainViewModel.MoveTransferAsync(source, target, insertAfter)`，解决此前无法将任务直接拖至列表最后一项下方的边界限制。
- **理由**：不侵入虚拟化 `ListBoxItem` 内部布局高度，拖拽期间列表零抖动且落点语义一目了然。

### 5. 语义化双层文件角标、状态胶囊、拨动开关与增强型 Toast
- **决策**：
  - **双层文件角标与状态胶囊**：在 `TransferItem` 与 `AddFileRow` 中新增只读投影属性 `CategoryGlyph`（映射 `Segoe Fluent Icons` 类别图形码点）以及状态柔和底色属性 `StatusSoftBrush`、`StatusIndicatorGlyph`。舒适卡片采用“上方类别图标 + 下方扩展名”双层语义色角标，紧凑单行采用紧凑图标角标；状态区渲染圆角语义胶囊。
  - **原生 `FluentToggleSwitch` 模板**：在 `App.xaml` 基于 `CheckBox` 定义 `x:Key="FluentToggleSwitch"` `ControlTemplate`（`40×20` 圆角轨道 + `14×14` 圆形滑块），选中时背景切为 `Accent` 并平滑平移滑块至右侧。不新增自定义控件类即可天然继承 `IsChecked` 双向绑定、键盘空格键触发与 `CheckBoxAutomationPeer` 无障碍支持。
  - **增强型 `ToastMessage` 生命周期**：为 `ToastMessage` 增加自动消失定时器（常规提示默认 4 秒，`Sticky` 错误不自动消失）、归一化剩余进度 `RemainingRatio`（驱动底部细进度条）、`SetHovered(bool)`（`MouseEnter` 暂停计时、`MouseLeave` 恢复）以及可选快捷动作 `(string? ActionText, Action? OnAction)`；关闭时触发退场动画后再移出集合。

### 6. 高频直达交互、队列全键盘流与布局对齐修复
- **决策**：
  - **工具栏左对齐与前缀图标文本框**：移除 `MainWindow.xaml` `SearchBox` 导致居中的 `Stretch + MaxWidth` 组合，改为 `HorizontalAlignment="Left"`（`Width="248"`），并在全局 `TextBox` 模板中支持通过 `AttachedProperty`（如 `TextBoxActions.LeadingGlyph`）渲染可选左侧图标（`\uE721` 搜索放大镜）。
  - **悬停快捷图标栏**：在任务卡片右侧操作区旁预留固定布局槽位（或叠层对齐）放置“打开所在文件夹”“置顶优先”“任务详情”三个紧凑 `QuietButton` 图标按钮，常态隐藏（`Opacity="0"`、`IsHitTestVisible="False"`），在行 `IsMouseOver` 或 `IsKeyboardFocusWithin` 时显露，保证鼠标划过时行高与文字截断宽度零跳变。
  - **双击与键盘路由**：在 `TransferList` 处理 `MouseDoubleClick`（排除发生在内部 `Button` 上的双击），已完成项调用 `OpenItemFolder`（`explorer.exe /select`），未完成项调用 `ItemAction`（暂停/继续）。在 `MainWindow.OnWindowPreviewKeyDown`（当焦点不在 `TextBox` 且灯箱未打开、处于队列工作区时）统一分发 `Space`、`Delete`、`Enter`、`Esc`（按 `Popup → 多选 → 检查器` 优先级逐层退出）与 `Ctrl+V`（提取剪贴板 MEGA 链接跳转导入）。
  - **上下文空状态与动态主按钮**：`MainViewModel` 暴露 `EmptyActionLabel` 与 `EmptyActionCommand`（有搜索词时为“清空搜索”，处于子分类筛选且总任务非空时为“查看全部任务”，真全空时为“新建下载”）；`ImportStudioViewModel` 暴露 `SubmitButtonText` 实时拼接已选数量、总体积与动作模式。

## Risks / Trade-offs

- **[Risk] 列表容器虚拟化回收（Recycling）导致上一个任务的进度插值或悬停动画残留到新滚入的任务行** → **Mitigation**：在 `SmoothProgress` 与行级附加行为监听 `DataContextChanged` / `Unloaded`，一旦绑定的数据项引用变化，立即清除动画时钟并瞬时同步新项属性值。
- **[Risk] 循环流光动画（校验中 / 抽帧中）在窗口最小化或切到托盘后台时持续消耗 GPU/CPU** → **Mitigation**：动效行为监听宿主窗口 `StateChanged`、`IsVisibleChanged` 与控件 `IsVisibleChanged`，窗口隐藏或最小化时挂起所有循环 `Storyboard`，恢复可见时按状态重连。
- **[Risk] 抽屉或 Toast 退场动画异步回调期间用户快速二次点击导致状态竞态** → **Mitigation**：引入递增操作版本号（Generation Token），新开启动作立即递增版本号并作废旧退场 `Completed` 回调，确保 UI `Visibility` 与 ViewModel 布尔状态严格一致。
- **[Risk] 键盘快捷键（`Space` / `Delete` / `Enter` / `Ctrl+V`）意外拦截搜索框或自定义限速输入框的正常打字** → **Mitigation**：快捷键路由统一前置检查 `Keyboard.FocusedElement is TextBoxBase` 以及弹出菜单/模态对话框焦点状态，输入框获焦时完全放行原生编辑按键。

## Migration Plan

1. **分模块渐进落地**：
   - 第一步：基础设施与设置模型（`AppSettings.EnableAnimations`、`FluentMotion`、`SmoothProgress`、`FluentToggleSwitch` 与前缀图标 `TextBox` 样式）。
   - 第二步：主壳体与队列工作台升级（修复搜索框对齐、平滑 `SpeedSparkline`、双层文件角标与状态胶囊、侧栏徽章与配额状态条、悬停快捷栏、双击/键盘流、拖拽遮罩与重排插入线、增强型 Toast）。
   - 第三步：导入选片台、灯箱与偏好设置页升级（一键粘贴与 `Ctrl+Enter`、解析进度条与抽帧流光、16:9 悬浮时间戳选片卡片、动态计数提交按钮、灯箱平滑切帧缩放、偏好页全面切换 `FluentToggleSwitch`）。
   - 第四步：自动化回归测试与预览截屏验证（扩展 `AppearanceVerification`、`WorkbenchVerification`、`InteractionVerification`，执行 `.\build.ps1 -Target Verify` 并更新或校验渲染预览图）。
2. **配置与数据回滚兼容性**：`AppSettings` 仅在末尾追加带默认值的 `bool EnableAnimations = true`，不涉及 `queue.dat` 二进制结构变更；新旧版本之间双向读取 `settings.json` 均安全无损。
