using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

internal static class WorkbenchVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "workbench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new AppStore(Path.Combine(root, "state"));
        var vm = new MainViewModel(store, () => new NoNetworkStubApi());
        await vm.InitializeAsync();
        var window = new MainWindow(preview: true, viewModel: vm);
        try
        {
            ThemeManager.Apply(ThemeMode.Dark);
            window.Show();
            await IdleAsync(window);

            // 2.1 Speed sparkline 60-sample ring buffer & Fritsch-Carlson monotone cubic spline bounds
            vm.RecordSpeedSample(1_000_000);
            vm.RecordSpeedSample(4_500_000);
            vm.RecordSpeedSample(9_200_000);
            check(vm.SpeedHistory.Count == 60 && vm.SpeedHistory[^1] == 9_200_000 && vm.SpeedHistory[^2] == 4_500_000, "速度折线图维护 60 秒实时采样序列");
            var (splineLine, _, lastPt, maxRate) = SpeedSparkline.BuildMonotoneSpline([0, 0, 24_000_000, 0, 0, 12_000_000, 12_000_000, 0], 300, 6, 46);
            check(maxRate == 24_000_000 && splineLine.Bounds.Top >= 6 - 0.05 && splineLine.Bounds.Bottom <= 46 + 0.05 && Math.Abs(lastPt.Y - 46) < 0.05,
                "单调三次样条平滑曲线在速率骤降归零时严格约束于包络内，无负向越界下冲");

            // 2.2 Inline speed limit & concurrency quick controls
            await vm.ApplySpeedLimitAsync(5120);
            check(vm.Settings.SpeedLimitKB == 5120 && vm.LimitSummary.Contains("5 MB/s") && (await store.LoadSettingsAsync()).SpeedLimitKB == 5120, "顶栏快捷限速立即生效并持久化");
            await vm.ApplyQuickConcurrencyAsync(4, 6);
            check(vm.Settings.ParallelFiles == 4 && vm.Settings.Connections == 6 && vm.ConnectionSummary.Contains("4 个并行") && vm.ConnectionSummary.Contains("6 条连接"), "底栏快捷并发控制立即生效并更新摘要");

            // 2.3 & 2.4 Add batch folder items + single item -> grouped view, collapse/expand, density toggle, drag/prioritize, multi-select
            var key = MegaCrypto.Encode(new byte[32]);
            var folderFiles = new[]
            {
                new RemoteFile("GRP00001", key, "第01集.mp4", 500_000_000, "FOLD999", "旅行纪录片"),
                new RemoteFile("GRP00002", key, "第02集.mp4", 600_000_000, "FOLD999", "旅行纪录片"),
                new RemoteFile("GRP00003", key, "第03集.mp4", 700_000_000, "FOLD999", "旅行纪录片")
            };
            await vm.AddAsync(folderFiles, root, false);
            await vm.AddAsync([new RemoteFile("SINGLE01", key, "独立说明.pdf", 12_000_000)], root, false);
            check(vm.QueueEntries.OfType<TransferGroupHeader>().Count() == 1 && vm.QueueEntries.Count == 5, "多文件公开文件夹自动聚合为分组并展示组头与子项，单文件直接展示");

            var groupHeader = vm.QueueEntries.OfType<TransferGroupHeader>().Single();
            check(groupHeader.Title == "旅行纪录片" && groupHeader.TotalCount == 3, "分组标题取自顶层目录并准确统计文件数量");
            vm.ToggleGroupExpand.Execute(groupHeader);
            check(!groupHeader.IsExpanded && vm.QueueEntries.Count == 2, "点击分组标题可折叠组内子项");
            vm.ToggleGroupExpand.Execute(groupHeader);
            check(groupHeader.IsExpanded && vm.QueueEntries.Count == 5, "再次点击可重新展开分组");

            // Verify strict left alignment across group header, grouped child, and standalone task card
            await IdleAsync(window);
            var headerContainer = (ListBoxItem)window.TransferList.ItemContainerGenerator.ContainerFromItem(vm.QueueEntries[0]);
            var childContainer = (ListBoxItem)window.TransferList.ItemContainerGenerator.ContainerFromItem(vm.QueueEntries[1]);
            var singleContainer = (ListBoxItem)window.TransferList.ItemContainerGenerator.ContainerFromItem(vm.QueueEntries[^1]);
            var headerX = headerContainer.TranslatePoint(new Point(0, 0), window.TransferList).X;
            var childX = childContainer.TranslatePoint(new Point(0, 0), window.TransferList).X;
            var singleX = singleContainer.TranslatePoint(new Point(0, 0), window.TransferList).X;
            check(Math.Abs(headerX - childX) < 1 && Math.Abs(childX - singleX) < 1, "分组标题、组内子项与独立任务卡片左边缘严格对齐");
            var ribbonLeftX = window.StatusRibbonBorder.TranslatePoint(new Point(0, 0), window).X;
            var searchLeftX = window.SearchFieldBorder.TranslatePoint(new Point(0, 0), window).X;
            check(Math.Abs(ribbonLeftX - searchLeftX) < 1.0, "宽窗口下队列工具栏搜索框与顶部状态带及任务卡片左边缘严格对齐");
            check(vm.CanResumeAll && !vm.CanPauseAll && vm.ResumeAll.CanExecute(null) && !vm.PauseAll.CanExecute(null),
                "队列全部处于暂停状态时“全部继续”启用而“全部暂停”自动置灰禁用");
            vm.Search = "不存在的关键词_XYZ"; await IdleAsync(window);
            check(vm.IsSearchEmpty && vm.EmptyActionLabel == "清空搜索", "搜索无命中时展示“清空搜索”上下文恢复操作");
            vm.EmptyActionCommand.Execute(null); await IdleAsync(window);
            check(string.IsNullOrEmpty(vm.Search) && !vm.IsEmpty, "执行清空搜索动作后立即恢复展示原队列任务");
            vm.Filter = "已完成"; await IdleAsync(window);
            check(vm.IsFilteredCategoryEmpty && vm.EmptyActionLabel == "查看全部任务", "空状态子分类展示“查看全部任务”上下文恢复操作");
            vm.EmptyActionCommand.Execute(null); await IdleAsync(window);
            check(vm.Filter == "全部任务" && window.NavAll.IsChecked == true && !vm.IsEmpty, "执行查看全部任务动作后切回全部任务并同步侧栏导航选中态");

            // Toggle group off -> flat list
            await vm.SetGroupByBatchAsync(false);
            check(!vm.GroupByBatch && vm.QueueEntries.OfType<TransferGroupHeader>().Count() == 0 && vm.QueueEntries.Count == 4, "关闭分组后切换为平铺列表");
            await vm.SetGroupByBatchAsync(true);

            // Toggle density to compact & verify persistence
            await vm.SetQueueDensityAsync(QueueDensity.Compact);
            await IdleAsync(window);
            check(vm.IsCompactView && (await store.LoadSettingsAsync()).QueueDensity == QueueDensity.Compact, "紧凑单行视图可切换并持久化");

            // Drag / prioritize reordering & InsertAfter tail placement + insertion indicator
            var lastItem = vm.Items[^1];
            await vm.MoveTransferAsync(lastItem, vm.Items[0]);
            check(ReferenceEquals(vm.Items[0], lastItem) && vm.Items[0].SortOrder == 0, "拖拽重排立即更新队列顺序与 SortOrder");
            await IdleAsync(window);
            check(window.UpdateDragInsertIndicator(vm.Items[^1], insertAfter: true) && window.DragInsertIndicator.Visibility == Visibility.Visible,
                "队列内部拖拽移动期间实时定位并显示水平插入指示线");
            window.ClearDragInsertIndicator();
            check(window.DragInsertIndicator.Visibility == Visibility.Collapsed, "拖拽结束或移出后隐藏水平插入指示线");
            await vm.MoveTransferAsync(vm.Items[0], vm.Items[^1], insertAfter: true);
            check(ReferenceEquals(vm.Items[^1], lastItem) && vm.Items[^1].SortOrder == vm.Items.Count - 1,
                "拖拽至最后一项下半区支持末尾后插（InsertAfter）并更新顺序");
            var thirdItem = vm.Items[2];
            await vm.PrioritizeAsync([thirdItem]);
            check(ReferenceEquals(vm.Items[0], thirdItem), "置顶优先将目标任务移至队首");
            var persistedQueue = await store.LoadQueueAsync();
            check(persistedQueue[0].Id == thirdItem.Id, "队列排序结果随持久化落盘保存");

            // Task 3.3: Double-click gesture & full queue keyboard shortcuts (Space / Enter / Esc / Ctrl+V / TextBox focus guard)
            TransferItem? locatedByGesture = null;
            vm.LocateFileHandler = t => locatedByGesture = t;
            var gestureTarget = vm.Items[0];
            gestureTarget.State = TransferState.Paused;
            vm.ExecuteDoubleClick(gestureTarget);
            check(gestureTarget.State is TransferState.Queued or TransferState.Resolving && locatedByGesture is null, "双击未完成任务即时切换其继续/暂停状态");
            vm.ExecuteDoubleClick(gestureTarget);
            await IdleAsync(window);
            check(gestureTarget.State == TransferState.Paused, "再次双击排队/下载中任务即时切换为暂停状态");
            gestureTarget.State = TransferState.Completed;
            vm.ExecuteDoubleClick(gestureTarget);
            check(ReferenceEquals(locatedByGesture, gestureTarget) && gestureTarget.State == TransferState.Completed,
                "双击已完成任务直接调用文件资源管理器高亮定位而不直接运行未知程序");
            gestureTarget.State = TransferState.Paused;

            // TextBox focus guard: Space inside SearchBox must NOT trigger queue pause/resume
            vm.UpdateSelection([gestureTarget]);
            window.Activate(); window.SearchBox.Focus(); await IdleAsync(window);
            check(!window.HandleQueueKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None) && gestureTarget.State == TransferState.Paused,
                "搜索框获焦打字时队列快捷键自动避让，不拦截正常输入按键");
            System.Windows.Input.Keyboard.ClearFocus(); window.TransferList.Focus(); await IdleAsync(window);
            check(window.HandleQueueKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None) && gestureTarget.State is TransferState.Queued or TransferState.Resolving,
                "队列获焦时按 Space 键切换选中任务继续下载");
            check(window.HandleQueueKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None),
                "再次按 Space 键发出暂停指令");
            await IdleAsync(window);
            check(gestureTarget.State == TransferState.Paused, "按 Space 暂停后任务平稳回到已暂停状态");
            check(window.HandleQueueKey(System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None) && vm.InspectorOpen && ReferenceEquals(vm.SelectedTransfer, gestureTarget),
                "对未完成任务按 Enter 键展开右侧任务详情检查器");
            check(window.HandleQueueKey(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None) && !vm.InspectorOpen,
                "按 Esc 键按优先级收起右侧任务检查器");
            check(window.HandleQueueKey(System.Windows.Input.Key.V, System.Windows.Input.ModifierKeys.Control, () => $"https://mega.nz/file/PASTE001#{key}") && vm.IsImportWorkspace && vm.ImportStudio.LinksText.Contains("PASTE001"),
                "队列工作区按 Ctrl+V 读取剪贴板合法 MEGA 链接直接跳转至导入工作区");
            vm.ImportStudio.LinksText = "";
            vm.ActiveWorkspace = WorkspaceMode.Queue; await IdleAsync(window);

            // Multi-selection & floating batch bar + batch removal dialog
            vm.UpdateSelection([vm.Items[0], vm.Items[1]]);
            await IdleAsync(window);
            check(vm.HasMultiSelection && vm.SelectedCount == 2 && window.BatchActionBar.Visibility == Visibility.Visible, "多选 2 个及以上任务时底部浮出上下文批量操作栏");
            var batchDialog = new RemoveTaskWindow([vm.Items[0], vm.Items[1]], false) { Owner = window };
            batchDialog.Show(); batchDialog.UpdateLayout();
            check(batchDialog.Title.Contains("2 个") && batchDialog.FileNameText.Text.Contains("2 个"), "批量移除确认窗口汇总展示涉及任务数与文件删除选项");
            batchDialog.Close();

            // 2.5 Right-side task inspector drawer with repair details
            var repairTarget = vm.Items[0];
            repairTarget.State = TransferState.Repairing;
            repairTarget.Verification = 48;
            repairTarget.ActivityDetail = "优先复核分块 5/6（曾发生断流），已替换 1 个差异块";
            repairTarget.Error = "连接曾短暂中断，已自动切入复核";
            check(repairTarget.StatusGlyph == "\uE895" && repairTarget.CopySourceLabel == "复制来源", "任务语义状态胶囊按阶段映射状态图标与底色");
            repairTarget.MarkCopiedTransient(0);
            check(repairTarget.IsSourceCopied && repairTarget.CopySourceLabel == "✓ 已复制", "复制来源触发即时的内联“✓ 已复制”视觉确认");
            repairTarget.ClearCopiedState();
            check(!repairTarget.IsSourceCopied && repairTarget.CopySourceLabel == "复制来源", "瞬态确认结束后恢复“复制来源”原始文案");
            vm.ShowDetails.Execute(repairTarget);
            await IdleAsync(window);
            check(vm.InspectorOpen && ReferenceEquals(vm.SelectedTransfer, repairTarget) && window.InspectorDrawer.Visibility == Visibility.Visible && repairTarget.RepairSummaryText.Contains("曾发生断流") && repairTarget.Events.Count >= 1,
                "任务详情在右侧检查器抽屉展示自动修复依据与事件时间轴");

            // Capture compact + grouped + batch bar + inspector screenshot
            vm.DismissNotice.Execute(null);
            vm.SeedPreviewSpeedHistory([1_200_000, 3_400_000, 6_800_000, 12_500_000, 18_200_000, 16_000_000, 21_400_000, 19_800_000, 24_100_000, 22_600_000]);
            await IdleAsync(window);
            Preview.Capture(window, Path.Combine(output, "31-workbench-compact-inspector.png"));

            // Narrow window switches inspector to overlay mode without squeezing list
            window.Width = 960; window.Height = 680; await IdleAsync(window);
            check(Grid.GetColumn(window.InspectorDrawer) == 0 && window.InspectorColumn.Width.Value == 0, "窄窗口下右侧任务检查器自动转为覆盖式抽屉，不挤压主队列宽度");
            vm.CloseInspector.Execute(null);
            await IdleAsync(window);
            check(!vm.InspectorOpen && window.InspectorDrawer.Visibility == Visibility.Collapsed, "可一键收起右侧任务检查器恢复全宽列表");

            // Batch removal execution respects cancellation and confirmation
            var confirmedCount = 0;
            vm.ConfirmBatchRemoval = (items, _) => { confirmedCount = items.Count; return null; };
            await vm.RemoveBatchAsync([vm.Items[0], vm.Items[1]]);
            check(confirmedCount == 2 && vm.Items.Count == 4, "取消批量移除不修改队列");
            vm.ConfirmBatchRemoval = (_, _) => false;
            await vm.RemoveBatchAsync([vm.Items[0], vm.Items[1]]);
            check(vm.Items.Count == 2, "确认批量移除仅保留未选任务");

            await vm.ShutdownAsync();
        }
        finally { window.Close(); }
    }

    private static Task IdleAsync(Window window) => window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle).Task;
    private sealed class NoNetworkStubApi : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => throw new NotSupportedException();
        public async Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new OperationCanceledException(ct);
        }
    }
}
