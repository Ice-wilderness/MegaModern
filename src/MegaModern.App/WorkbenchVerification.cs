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
        var vm = new MainViewModel(store);
        await vm.InitializeAsync();
        var window = new MainWindow(preview: true, viewModel: vm);
        try
        {
            ThemeManager.Apply(ThemeMode.Dark);
            window.Show();
            await IdleAsync(window);

            // 2.1 Speed sparkline 60-sample ring buffer
            vm.RecordSpeedSample(1_000_000);
            vm.RecordSpeedSample(4_500_000);
            vm.RecordSpeedSample(9_200_000);
            check(vm.SpeedHistory.Count == 60 && vm.SpeedHistory[^1] == 9_200_000 && vm.SpeedHistory[^2] == 4_500_000, "速度折线图维护 60 秒实时采样序列");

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

            // Toggle group off -> flat list
            await vm.SetGroupByBatchAsync(false);
            check(!vm.GroupByBatch && vm.QueueEntries.OfType<TransferGroupHeader>().Count() == 0 && vm.QueueEntries.Count == 4, "关闭分组后切换为平铺列表");
            await vm.SetGroupByBatchAsync(true);

            // Toggle density to compact & verify persistence
            await vm.SetQueueDensityAsync(QueueDensity.Compact);
            await IdleAsync(window);
            check(vm.IsCompactView && (await store.LoadSettingsAsync()).QueueDensity == QueueDensity.Compact, "紧凑单行视图可切换并持久化");

            // Drag / prioritize reordering & persistence
            var lastItem = vm.Items[^1];
            await vm.MoveTransferAsync(lastItem, vm.Items[0]);
            check(ReferenceEquals(vm.Items[0], lastItem) && vm.Items[0].SortOrder == 0, "拖拽重排立即更新队列顺序与 SortOrder");
            var thirdItem = vm.Items[2];
            await vm.PrioritizeAsync([thirdItem]);
            check(ReferenceEquals(vm.Items[0], thirdItem), "置顶优先将目标任务移至队首");
            var persistedQueue = await store.LoadQueueAsync();
            check(persistedQueue[0].Id == thirdItem.Id, "队列排序结果随持久化落盘保存");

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
            vm.ShowDetails.Execute(repairTarget);
            await IdleAsync(window);
            check(vm.InspectorOpen && ReferenceEquals(vm.SelectedTransfer, repairTarget) && window.InspectorDrawer.Visibility == Visibility.Visible && repairTarget.RepairSummaryText.Contains("曾发生断流") && repairTarget.Events.Count >= 1,
                "任务详情在右侧检查器抽屉展示自动修复依据与事件时间轴");

            // Capture compact + grouped + batch bar + inspector screenshot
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
}
