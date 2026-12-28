using System.IO;
using MegaModern.Core;

namespace MegaModern.App;

internal static class UpdateVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "update-ui-" + Guid.NewGuid().ToString("N"));
        var targetDir = Path.Combine(root, "app");
        Directory.CreateDirectory(targetDir);

        var store = new AppStore(Path.Combine(root, "data"));
        var fakeService = new FakeUpdateService();
        var vm = new MainViewModel(store, updateServiceFactory: () => fakeService);
        await vm.InitializeAsync();

        check(vm.AppVersionText == SemanticVersion.FromAssembly(typeof(App).Assembly).TagName, "主窗口标题栏版本号动态绑定程序集版本");
        check(vm.Settings.AutoCheckUpdates, "默认开启启动时自动检查更新");

        var prefs = new PreferencesViewModel(vm, () => { });
        prefs.AutoCheckUpdates = false;
        await Task.Delay(60);
        check(!(await store.LoadSettingsAsync()).AutoCheckUpdates, "关闭自动检查更新可立即持久化");

        // 1. Silent error is suppressed cleanly
        fakeService.CheckError = new IOException("模拟离线网络");
        await vm.Updater.CheckAsync(silent: true);
        check(vm.Updater.State == UpdateState.Idle && !vm.Updater.HasUpdateBanner, "静默启动检查遇到网络异常时不打扰用户");

        // 2. Manual error surfaces Failed state
        await vm.Updater.CheckAsync(silent: false);
        check(vm.Updater.State == UpdateState.Failed && vm.Updater.StatusText.Contains("模拟离线网络"), "手动检查更新失败时明确显示错误原因");
        fakeService.CheckError = null;

        // 3. Up-to-date release shows no banner
        fakeService.LatestRelease = MakeRelease(vm.Updater.CurrentVersion);
        await vm.Updater.CheckAsync(silent: false);
        check(vm.Updater.State == UpdateState.UpToDate && !vm.Updater.HasUpdateBanner && !vm.Updater.HasBadgeDot, "已是最新版本时不展示更新横幅与提示点");

        // 4. Newer release shows banner, badge dot, and release notes
        var newer = new SemanticVersion(vm.Updater.CurrentVersion.Major + 1, 0, 0);
        fakeService.LatestRelease = MakeRelease(newer, "新增在线自动更新与性能优化");
        await vm.Updater.CheckAsync(silent: true);
        check(vm.Updater.State == UpdateState.Available && vm.Updater.HasUpdateBanner && vm.Updater.HasBadgeDot && vm.ShowUpdateBanner && vm.Updater.HasReleaseNotes,
            "发现新版本时展示非侵入式顶栏提示、侧栏提示点与更新日志");

        // 5. Clipboard banner temporarily takes slot priority over update banner
        var key = MegaCrypto.Encode(new byte[32]);
        vm.CheckClipboardText($"https://mega.nz/file/UPD12345#{key}");
        check(vm.HasClipboardBanner && !vm.ShowUpdateBanner, "剪贴板链接胶囊出现时暂不与更新胶囊重叠");
        vm.DismissClipboardBanner.Execute(null);
        check(!vm.HasClipboardBanner && vm.ShowUpdateBanner, "收起剪贴板胶囊后恢复展示更新提示胶囊");

        // 6. Dismissing update banner hides top pill while preserving Preferences install button
        vm.DismissUpdateBanner.Execute(null);
        check(!vm.Updater.HasUpdateBanner && !vm.ShowUpdateBanner && vm.Updater.CanInstall && vm.Updater.HasBadgeDot,
            "忽略顶栏更新提示后仍可在偏好设置中一键安装更新");

        // 7. Download & cancel restores Available state cleanly
        var isolatedUpdater = new UpdateViewModel(store.Root, (_, _, _) => { }, () => false, () => fakeService, new SemanticVersion(1, 0, 0), targetDir);
        await isolatedUpdater.CheckAsync(silent: true);
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fakeService.BlockDownload = downloadStarted;
        var cancelledTask = isolatedUpdater.DownloadAndApplyAsync();
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        isolatedUpdater.CancelDownload();
        await cancelledTask;
        check(isolatedUpdater.State == UpdateState.Available && isolatedUpdater.CanInstall, "取消下载更新后恢复为可更新状态");

        // 8. Full download + stage + handoff invokes ApplyHandler with valid launch plan
        fakeService.BlockDownload = null;
        UpdateLaunchPlan? receivedPlan = null;
        isolatedUpdater.ApplyHandler = plan => { receivedPlan = plan; return Task.CompletedTask; };
        await isolatedUpdater.DownloadAndApplyAsync();
        check(receivedPlan is not null && receivedPlan.ScriptPath.EndsWith("apply-update.ps1", StringComparison.OrdinalIgnoreCase),
            "更新包下载校验完成后生成替换脚本并移交退出安装流程");

        isolatedUpdater.Dispose();
        await vm.ShutdownAsync();
    }

    private static ReleaseInfo MakeRelease(SemanticVersion version, string notes = "") => new(
        version, version.TagName, $"MegaModern {version.TagName}", notes,
        new Uri($"https://github.com/Ice-wilderness/MegaModern/releases/tag/{version.TagName}"),
        new Uri($"https://downloads.invalid/MegaModern-{version}-win-x64.zip"),
        new Uri($"https://downloads.invalid/MegaModern-{version}-win-x64.zip.sha256"),
        150_000_000, DateTimeOffset.UtcNow);

    private sealed class FakeUpdateService : IUpdateService
    {
        public ReleaseInfo? LatestRelease { get; set; }
        public Exception? CheckError { get; set; }
        public TaskCompletionSource? BlockDownload { get; set; }

        public Task<UpdateCheckResult> CheckForUpdateAsync(SemanticVersion currentVersion, CancellationToken ct = default)
        {
            if (CheckError is not null) throw CheckError;
            return Task.FromResult(new UpdateCheckResult(currentVersion, LatestRelease));
        }

        public async Task<StagedUpdate> DownloadAndStageAsync(ReleaseInfo release, string updatesRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken ct = default)
        {
            progress?.Report(new UpdateDownloadProgress("下载更新包", 50, 100));
            if (BlockDownload is not null)
            {
                BlockDownload.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            var staging = Path.Combine(updatesRoot, "fake-stage-" + Guid.NewGuid().ToString("N"));
            var extracted = Path.Combine(staging, "extracted");
            Directory.CreateDirectory(extracted);
            await File.WriteAllTextAsync(Path.Combine(extracted, "MegaModern.exe"), "FAKE-EXE", ct);
            progress?.Report(new UpdateDownloadProgress("校验完整性", 100, 100));
            return new StagedUpdate(release, staging, extracted, Path.Combine(staging, "package.zip"), new string('F', 64));
        }

        public UpdateLaunchPlan PrepareInstall(StagedUpdate staged, string targetDirectory, SemanticVersion currentVersion, int currentProcessId, string exeName = "MegaModern.exe", bool noRelaunch = false)
            => UpdateInstaller.PrepareInstall(staged, targetDirectory, currentVersion, currentProcessId, exeName, noRelaunch: true);
    }
}
