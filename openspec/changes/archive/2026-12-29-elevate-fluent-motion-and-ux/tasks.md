# Tasks

## 1. 阶段一：Fluent 动效基础设施、现代控件模板与偏好开关

- [x] 1.1 扩展 `src/MegaModern.App/Models.cs` 中的 `AppSettings`（末尾新增 `bool EnableAnimations = true` 并兼容旧版 `settings.json`），新建 `src/MegaModern.App/Controls/FluentMotion.cs` 实现三级门控（用户开关、`!WindowTheme.PreviewRenderMode`、`SystemParameters.ClientAreaAnimation`）、合成层进退场过渡（滑入淡入、微缩放、递增版本号防竞态）及分组箭头旋转与主按钮按压微动效；在 `AppearanceVerification` 补充动效门控旁路与旧版配置兼容断言，运行 `.\build.ps1 -Target Verify` 通过。
- [x] 1.2 实现 `ProgressBar` 平滑插值与活跃阶段（准备/校验/修复）流光附加行为（支持容器虚拟化回收清理与窗口最小化/隐藏自动挂起），在 `App.xaml` 与 `TextBoxActions.cs` 新增 `FluentToggleSwitch` 现代拨动开关模板与 `TextBox` 前缀图标支持；更新 `PreferencesView` 与 `PreferencesViewModel` 将全部独立布尔项切换为右侧对齐的 `FluentToggleSwitch` 并新增“界面过渡与微动效”开关，在 `AppearanceVerification` 验证开关即时生效与落盘并通过 `.\build.ps1 -Target Verify`。

## 2. 阶段二：主窗口壳体视觉升级、拖拽遮罩与增强型悬浮 Toast

- [x] 2.1 为 `MainWindow` 三大内嵌工作区切换、顶栏剪贴板/更新感知胶囊接入 `FluentMotion` 过渡，并在主窗口根层新增防抖全窗口外部拖拽投放引导遮罩（识别外部文本与 `.txt` 文件，排除队列内部任务重排拖拽）；在 `InteractionVerification` 新增外部拖拽遮罩显隐测试并通过 `.\build.ps1 -Target Verify`。
- [x] 2.2 升级侧栏导航计数为语义胶囊徽章（对非零“进行中”“需要处理”赋予语义底色高亮，零值低对比弱化），为侧栏底部 MEGA 传输配额卡片增加可视化健康色条与恢复倒计时进度条，并在 `TransferItem` 与 `AddFileRow` 中实现“Fluent 类别图形图标 + 扩展名”双层语义色文件角标；在 `AppearanceVerification` 验证深浅双主题渲染与零数据绑定错误并通过 `.\build.ps1 -Target Verify`。
- [x] 2.3 升级 `ToastMessage` 与 `MainWindow.xaml` 中的 `ToastHost`：加入语义色侧边强调条、自动消失倒计时细进度条、鼠标悬停暂停倒计时、可选上下文快捷动作按钮（如“查看队列”“打开位置”）及退场淡出动画；在 `AppearanceVerification` 验证悬停驻留、快捷动作触发及不挤压队列坐标并通过 `.\build.ps1 -Target Verify`。

## 3. 阶段三：下载队列工作台美学与高频直达操作升级

- [x] 3.1 修复 `MainWindow.xaml` 队列工具栏 `SearchBox` 为严格左对齐并配置搜索放大镜前缀图标，为“全部继续 / 全部暂停”补齐精确 `CanExecute` 可用态联动，并为搜索无命中及子分类为空场景提供“清空搜索 / 查看全部任务”上下文空状态恢复动作；将 `Controls/SpeedSparkline.cs` 升级为 Fritsch-Carlson 单调三次样条平滑曲线并增加末端发光锚点、虚线参考中线与窗口峰值速率标注；在 `WorkbenchVerification` 补充搜索框左对齐、样条无越界、按钮可用态与空状态恢复断言并通过 `.\build.ps1 -Target Verify`。
- [x] 3.2 升级下载队列舒适卡片与紧凑单行模板：渲染带状态标识的语义状态胶囊、常态隐藏而悬停或键盘聚焦时平滑显露的快捷图标操作栏（打开所在文件夹、置顶优先、任务详情检查器）以及复制来源的内联“✓ 已复制”瞬态确认，同时为右侧检查器抽屉与底部多选批量操作栏接入滑入滑出动效；在 `WorkbenchVerification` 验证双密度模板、抽屉与批量栏交互并通过 `.\build.ps1 -Target Verify`。
- [x] 3.3 为下载队列补齐双击手势（已完成任务打开资源管理器 `/select` 定位文件，未完成任务切换暂停/继续）、全键盘快捷流（焦点不在输入框时支持 `Space` 暂停/继续、`Delete` 移除、`Enter` 定位或展开详情、`Esc` 分级关闭浮层/多选/检查器、`Ctrl+V` 提取剪贴板 MEGA 链接跳转导入）以及拖拽排序的水平插入指示线与末尾后插（`InsertAfter`）支持；同步更新 `使用说明.md` 队列快捷键与手势章节，并在 `WorkbenchVerification` / `InteractionVerification` 覆盖双击、输入框按键不误拦及首尾拖拽重排测试并通过 `.\build.ps1 -Target Verify`。

## 4. 阶段四：内嵌导入选片台与页内灯箱交互打磨

- [x] 4.1 在 `ImportStudioView` 链接录入面板补充“粘贴剪贴板”内联按钮、`LinksBox` `Ctrl+Enter` 快捷触发解析、批量解析期间的内联进度条与实时已解析/总数反馈，并将底部主提交按钮动态绑定为包含已选项数、总大小与立即下载/仅入队语义的文案；在 `BatchParseVerification` 与 `InteractionVerification` 验证快捷解析、进度状态与动态主按钮文案并通过 `.\build.ps1 -Target Verify`。
- [x] 4.2 为正在后台提取预览的视频行缩略图槽位与选片台占位舞台添加动态流光加载反馈，将分屏选片台 6 帧网格升级为带右下角半透明悬浮时间戳胶囊与悬停微缩放高亮的 16:9 媒体卡片，并为 `LightboxOverlay` 实现遮罩舞台平滑启闭、左右切帧柔和过渡与滚轮缓动插值缩放；同步更新 `使用说明.md` 导入与选片交互说明，在 `PreviewBrowserVerification` 验证选片台与灯箱回归并通过 `.\build.ps1 -Target Verify`。

## 5. 阶段五：全链路集成验证与视觉截屏基线复核

- [x] 5.1 运行完整 `.\build.ps1 -Target Verify` 与 `--render-preview` 生成全套深浅主题、双密度、分组、右侧检查器、`940×650` 最小窗口、导入选片台及页内灯箱截屏（同步刷新 `docs/screenshots/` 示例截图），核验零 WPF 数据绑定错误、排版严格对齐且无头截屏无半透明动画中间帧。
- [x] 5.2 运行 `.\build.ps1 -Target Publish` 构建 Windows x64 便携自包含发布包，验证零新增第三方 NuGet UI 依赖且产物校验完整。

## Workflow follow-up

- 在上述全部任务实现并完成视觉验收后，执行 `/openspec-archive-change` 将 `elevate-fluent-motion-and-ux` 归档并合并至 `openspec/specs/`。
