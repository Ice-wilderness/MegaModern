# Proposal

## Why

MegaModern（v1.0.0）已具备 Windows 11 Fluent / Mica 单窗口多工作区框架，但对标 Motrix、AB Download Manager 等现代化下载软件，当前界面仍存在明显的质感与体验断层：全局零过渡动画导致视图切换、抽屉收放、进度刷新与浮层弹出生硬跳变；队列工具栏存在搜索框居中漂移、文件图标仅显示纯字母文本、状态缺少语义胶囊、缺少双击与键盘快捷键（`Space` / `Delete` / `Enter` / `Ctrl+V`）等易用性短板；拖拽导入与排队重排缺乏视觉落点引导，解析与视频抽帧缺少动态加载反馈。通过构建轻量级原生 WPF Fluent 动效引擎并系统性打磨视觉层级、快捷操作逻辑与微交互反馈，可在保持零第三方 UI 依赖的前提下显著提升软件的精致度与日常顺手度。

## What Changes

- **构建统一 Fluent 2 原生动效与微交互系统**
  - 引入零外部依赖的硬件加速动效基础设施（基于 `Opacity`、`RenderTransform` 与数值插值），统一管理快响应微交互（120–160ms）与空间过渡曲线（180–240ms `CubicEaseOut`）。
  - 为三大工作区（下载队列 / 选片台 / 偏好设置）切换、右侧任务检查器抽屉滑入滑出、底部多选批量操作栏升降、顶栏感知胶囊、右下角悬浮 Toast 及页内 Lightbox 灯箱提供连贯的进退场过渡。
  - 为总进度条、活动任务进度条提供平滑插值过渡（消除 1 秒采样步进跳变），并在地址解析、完整性校验与坏块修复阶段提供柔和流光脉冲反馈；分组折叠箭头、侧栏选中指示条、按钮按压缩放均具备细腻微动效。
  - 自动遵循 Windows 系统无障碍动画设置（`SystemParameters.ClientAreaAnimation`）、用户界面动效开关以及进程内无头截屏预览模式（`PreviewRenderMode`），确保低配环境与自动化测试零抖动、零延迟。
- **视觉层级、信息图形化与现代控件精致度升级**
  - 修复主队列工具栏搜索框因 `MaxWidth` + `Stretch` 导致的水平居中偏移缺陷，改为严格左对齐并内置搜索图标前缀。
  - 将任务行与导入列表的纯文本扩展名方框升级为“Fluent 类别图形图标 + 紧凑扩展名徽标”双层文件角标，并将纯文字传输状态升级为带状态圆点/微图标的语义色彩胶囊（Status Pill）。
  - 升级顶部 60 秒 `SpeedSparkline`：采用平滑样条曲线替代折线尖角，增加实时末端发光锚点、虚线参考中线与峰值速率角标。
  - 升级侧栏导航计数为语义胶囊徽章（对“进行中”“需要处理”提供醒目语义底色，零值弱化），并为左下角 MEGA 传输配额卡片增加可视化健康状态条与恢复倒计时进度条。
  - 在偏好设置页以标准 Windows 11 拨动开关（`ToggleSwitch`）全面统一布尔开关项布局，在选片台将 6 帧截图网格升级为带半透明悬浮时间戳胶囊与悬停微缩放的 16:9 媒体画幅卡片。
- **高频操作逻辑与键盘/鼠标直达效率优化**
  - 为主下载队列补齐桌面下载软件核心直达手势：**双击**已完成任务直接打开资源管理器并高亮定位文件、双击未完成任务切换暂停/继续；任务行悬停（或键盘聚焦）时平顺浮现高频图标快捷栏（打开所在目录、置顶优先、展开详情检查器）。
  - 为主队列补齐完整键盘流：`Space` 暂停/继续选中项、`Delete` 移除选中项、`Enter` 定位已完成文件或展开详情、`Esc` 按层级依次关闭浮层/取消多选/收起检查器、`Ctrl+V` 在非输入框焦点下直接粘贴剪贴板 MEGA 链接跳转导入。
  - 完善队列工具栏“全部继续 / 全部暂停”按钮的 `CanExecute` 可用态联动，并为“搜索无匹配”与“分类筛选为空”提供针对性的“清空搜索”或“查看全部任务”一键恢复按钮。
  - 在导入工作区链接录入面板补充“粘贴剪贴板”内联按钮与 `Ctrl+Enter` 快捷解析，并将底部主提交按钮动态联动为“下载所选（X 项 · Y MB）”或“仅加入队列（X 项 · Y MB）”。
- **拖拽视觉引导与异步任务实时交互反馈强化**
  - 外部拖入链接文本或 `.txt` 文件时，主窗口呈现全幅半透明主题化投放引导遮罩（Dropzone Overlay）；队列内部拖拽调整任务优先级时，实时绘制高亮水平插入指示线并对被拖拽源卡片做半透明降噪。
  - 链接批量解析期间在录入面板展示实时进度条与计数反馈；视频后台提取 6 帧预览期间在缩略图槽位与选片台舞台展示流光骨架屏（Shimmer）/ 环形加载动效。
  - 升级右下角悬浮 Toast：增加语义色侧边强调条、自动消失倒计时细进度条、鼠标悬停暂停倒计时、可选快捷操作按钮（如导入后“查看队列”、完成后“打开位置”）；复制链接/路径等轻量操作同步提供按钮内联“✓ 已复制”瞬态确认反馈。

## Capabilities

### New Capabilities
- `fluent-motion-system`: 定义全应用统一的 Fluent 2 动效令牌、工作区与抽屉/浮层进退场过渡、进度条平滑插值与活跃流光、控件微动效，以及跟随系统无障碍设置、用户开关与无头测试模式的自动瞬时降级规范。

### Modified Capabilities
- `win11-fluent-shell`: 新增全窗口外部拖拽投放引导遮罩、侧栏语义胶囊计数徽章、MEGA 配额可视化状态条、双层图形化文件类型角标，以及支持倒计时进度条、悬停驻留与快捷动作的增强型悬浮 Toast 规范。
- `transfer-queue-workbench`: 修复搜索框左对齐与搜索图标前缀，升级平滑曲线与峰值标注的 `SpeedSparkline`、任务语义状态胶囊、悬停快捷图标操作栏、双击与队列键盘快捷键（`Space`/`Delete`/`Enter`/`Esc`/`Ctrl+V`）、工具栏精确可用态、筛选空状态上下文恢复按钮以及拖拽排序插入指示线规范。
- `media-import-studio`: 新增链接录入框一键粘贴与 `Ctrl+Enter` 快捷解析、解析进度条与视频抽帧流光加载态、16:9 悬浮时间戳媒体帧卡片、动态计数体积提交按钮，以及 Lightbox 灯箱平滑切帧与缓动滚轮缩放规范。
- `embedded-preferences`: 将布尔型偏好项规范化为右侧对齐的现代拨动开关（`ToggleSwitch`），并新增“启用界面过渡与微动效”偏好开关（兼容旧版 `settings.json` 默认开启）。

## Impact

- **受影响源码**：集中于 `src/MegaModern.App/`（`App.xaml`、`ThemeManager.cs`、`Models.cs`、`MainWindow.xaml/.cs`、`MainViewModel.cs`、`Views/ImportStudioView.xaml/.cs`、`ImportStudioViewModel.cs`、`Views/PreferencesView.xaml/.cs`、`PreferencesViewModel.cs`、`Views/LightboxOverlay.xaml/.cs`、`Controls/SpeedSparkline.cs`、`Controls/FilmstripPreviewControl.cs`，以及新增的 `FluentMotion` 动效辅助模块与拖拽插入装饰器/浮层）。
- **核心引擎与协议层**：`src/MegaModern.Core/` 完全不作协议、加密或传输逻辑改动，保持 100% 稳定。
- **依赖策略**：继续维持零第三方 NuGet UI 库依赖，所有自定义控件（`ToggleSwitch`、平滑 `SpeedSparkline`、流光加载态与 `FluentMotion`）均基于原生 WPF `ControlTemplate`、`DrawingContext` 与 `Media.Animation` 构建。
- **配置兼容性**：`AppSettings` 末尾新增可选属性 `bool EnableAnimations = true`，旧版 `settings.json` 无损加载并默认启用。
- **自动化验证与截屏**：`FluentMotion` 在 `WindowTheme.PreviewRenderMode == true` 时自动旁路异步动画直达终态，确保既有 `UiVerification` / `AppearanceVerification` / `WorkbenchVerification` / `InteractionVerification` 与 `--render-preview` 稳定无竞态，并补充新交互手势、控件与布局对齐断言。
