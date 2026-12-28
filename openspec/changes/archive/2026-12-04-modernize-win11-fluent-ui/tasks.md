# Tasks

## 1. 阶段一：Win11 Fluent / Mica 窗口壳体与视觉基础

- [x] 1.1 扩展 `src/MegaModern.App/App.xaml.cs` 中的 `WindowTheme`，通过 `dwmapi.dll` 接入 Windows 11 原生圆角（`DWMWA_WINDOW_CORNER_PREFERENCE`）与 Mica 背景材质（`DWMWA_SYSTEMBACKDROP_TYPE`），并在低版本系统、关闭透明或 `--render-preview` 模式下自动降级为纯色表面；在 `AppearanceVerification` 新增 DWM 调用容错与降级渲染检查，运行 `.\build.ps1 -Target Verify` 通过。
- [x] 1.2 重构 `src/MegaModern.App/ThemeManager.cs` 与 `src/MegaModern.App/App.xaml` 设计系统：建立三层背景表面色板、柔和细描边、文件类型语义色与 `TabularNumberText` 等宽数字样式，替换全部基于 `Opacity` 的按钮悬停模板；运行 `--render-preview` 核对深浅主题截屏无绑定错误且按钮悬停文字清晰。
- [x] 1.3 规范化 `MainWindow.xaml` 与 `DialogWindow` 标题栏与侧栏：关闭键使用标准红底悬停、最大化/还原图标与外框边距随 `WindowState` 实时同步、去除侧栏重复品牌大标题、修复侧栏 5 个导航项图标选中着色同步；补充 `AppearanceVerification` 断言并运行 `.\build.ps1 -Target Verify` 验证。
- [x] 1.4 接入 Windows 任务栏进度（`TaskbarItemInfo`）与右下角非阻塞悬浮 `ToastHost`（常规提示自动淡出，阻塞错误保留手动关闭），取代挤压主布局的中间 `Notice` 横幅；在 `UiVerification` 验证正常/暂停/配额/失败四态任务栏映射及 Toast 不改变列表坐标。
- [x] 1.5 扩展 `AppSettings`（新增可选窗口位置 `WindowLeft`/`WindowTop` 等字段并向后兼容旧版 JSON）与 `WindowSizing`，在 `MainWindow` 中自动防抖记忆位置、尺寸与最大化状态并在多屏断开时约束至主屏可用工作区；在 `AppearanceVerification` 添加旧版 JSON 读取与越界屏幕坐标约束测试并通过。

## 2. 阶段二：下载队列工作台与右侧任务检查器

- [x] 2.1 在 `MainViewModel` 中新增 60 秒总下载速度环形采样缓冲与纯 WPF `SpeedSparkline` 绘制控件，并将主界面顶部统计卡片重构为紧凑状态带；通过 `--render-preview` 验证正常窗口与 `940×650` 最小窗口下折线图与总进度无裁切、无绑定错误。
- [x] 2.2 将顶部限速摘要与底栏并行/连接摘要升级为可点击快捷控制胶囊，弹出原地 `Popup` 支持预设限速档位（不限速 / 2 / 5 / 10 MB/s）、自定义限速与并行数（1–5）/连接数（1–8）即时调整；在 `UiVerification` 验证修改后立即作用于调度器并持久化。
- [x] 2.3 为队列 `ListBox` 实现“舒适卡片 / 紧凑单行”双密度切换（持久化 `QueueDensity`）、`SelectionMode="Extended"` 多选支持以及选中 ≥2 项时底部浮出的上下文批量操作栏（批量继续、暂停、置顶优先、移除与汇总确认）；在 `InteractionVerification` 与 `RemovalAndTrayVerification` 增加双密度与多选批量回归并通过。
- [x] 2.4 扩展 `TransferItem` 与 `SavedTransfer` 增加可选 `BatchId`、`BatchTitle`、`SortOrder` 字段（兼容旧版 `queue.dat`），实现“按分享批次/文件夹折叠分组”开关、整组暂停/继续/移除，以及队列拖拽与右键“置顶优先”排序；在 `UiVerification` 验证分组过滤、拖拽排序持久化及调度器按新序启动。
- [x] 2.5 新增主窗口右侧可展开/收起的「任务检查器抽屉」（宽屏分栏、窄屏覆盖），展示选中任务的元信息、保存路径一键打开/复制、单任务速率、校验进度、事件驱动自动坏块修复依据及历史错误，取代右键 `MessageWindow` 详情弹窗；新增检查器联动与自动修复展示验证用例并生成对应预览截屏。

## 3. 阶段三：内嵌式链接导入与视频选片台

- [x] 3.1 将主窗口右侧重构为 `WorkspaceMode` 多视图宿主（`Queue` / `Import` / `Preferences`），抽取常驻 `ImportStudioViewModel` 与 `ImportStudioView`，实现内嵌式链接输入/解析/导入（保留 4 并发解析、去重、失败查看/重试、拖入 `.txt`/文本与 `Ctrl+N`），切回队列再返回时完整保留待选列表与后台预览；迁移 `BatchParseVerification` 与 `UiVerification` 对应断言并验证通过。
- [x] 3.2 在主窗口获焦时实现非侵入式剪贴板 MEGA 链接感知胶囊（受异常保护且按内容哈希去重，点击“粘贴并解析”才切入导入并请求网络，点击“忽略”后同内容不再提示）；在 `InteractionVerification` 覆盖检测、忽略与不自动发请求的测试断言。
- [x] 3.3 在 `ImportStudioView` 中实现“文件类型 / 原始目录树（三态级联勾选）”双视角切换、文件名搜索、体积筛选与排序，以及底部已选总大小与当前配额状态的实时预警联动；补充目录树三态勾选与筛选范围勾选自动化回归并验证通过。
- [x] 3.4 在 `AddFileRow` 中实现与 128 MiB 字节 LRU 联动的冻结态 `PreviewTile` 缓存与 `FilmstripPreviewControl`，使已预览视频行直接内嵌缩略图/胶片条并支持鼠标横向悬停扫帧（Hover Scrubbing，零额外网络请求）；验证 LRU 淘汰同步释放缓存且不超 48 MiB 单视频预算。
- [x] 3.5 实现导入工作区“列表 / 左右分屏选片台”切换与纯键盘极速流（`↑/↓` 切项、`Space` 切换勾选、`Delete` 移除并顺畅衔接焦点、`Enter` 打开大图），以及主窗口顶层半透明黑底 `LightboxOverlay`（支持 6 帧左右切换、滚轮缩放、`Esc` 仅关灯箱）；迁移 `PreviewBrowserVerification` 至新选片台与灯箱并移除旧 `AddWindow`、`VideoPreviewWindow`。

## 4. 阶段四：内嵌式卡片化偏好设置页与旧窗退场

- [x] 4.1 创建 `PreferencesView` 与 `PreferencesViewModel` 内嵌于侧栏底部入口，采用 Windows 11 分组卡片（外观与体验、下载与传输、视频预览、行为与高级）组织所有偏好项；验证窄窗口（`940×650`）下无水平滚动、无控件重叠。
- [x] 4.2 实现主题三段式分段开关、带边界约束的数值步进器（并行数/连接数/预览并发/单视频连接数）、限速快捷预设胶囊、剪贴板链接感知开关、默认下载目录选择、“打开数据目录”入口以及“重置窗口布局”按钮，变更即时校验、生效并持久化；在 `AppearanceVerification` 覆盖即时生效与越界防护测试。
- [x] 4.3 核实 v0.8.1 旧版 `settings.json`（含旧窗口尺寸字段、缺失新增字段）无损加载，迁移原 `SettingsWindow` 测试用例后下线旧 `SettingsWindow`，并同步更新 `README.md` 与 `使用说明.md` 中的界面交互说明；运行 `.\build.ps1 -Target Verify` 全量通过。

## 5. 全链路集成验收与发布前审查

- [x] 5.1 运行完整 `.\build.ps1 -Target Verify`，确认 `MegaModern.Core` 全部内核回归、更新后的全套 UI/队列/选片台/设置回归以及 WPF 零数据绑定错误检查全部通过。
- [x] 5.2 运行 `--render-preview` 生成并逐一人工复核新版截屏矩阵（主队列深/浅色、紧凑/分组/多选批量栏、右侧任务检查器、最小窗口 `940×650`、内嵌导入列表/目录树/分屏选片台/页内 Lightbox、内嵌偏好设置深/浅色），确认视觉对齐、对比度与层次达标。
- [x] 5.3 执行 `.\build.ps1 -Target Publish` 生成便携自包含目录并核查发布包内无多余第三方 UI 依赖、无遗留废弃窗口资源。

## Workflow follow-up

- 待四阶段全部实现并评审通过后，运行 `/openspec-archive-change` 将 `modernize-win11-fluent-ui` 的 4 份增量规格归档至 `openspec/specs/`。
