using System.Diagnostics;
using System.IO;
using System.Net.Http;
using MegaModern.Core;

namespace MegaModern.App;

public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Verifying, Applying, Failed }

public sealed class UpdateViewModel : Observable, IDisposable
{
    private readonly Func<IUpdateService> serviceFactory;
    private readonly string updatesRoot;
    private readonly string targetDirectory;
    private readonly Action<string, ToastSeverity, bool> notify;
    private readonly Func<bool> hasActiveTransfers;
    private readonly HttpClient? ownedHttp;
    private CancellationTokenSource? workCts;
    private UpdateState state = UpdateState.Idle;
    private ReleaseInfo? availableRelease;
    private string statusText = "点击“检查更新”获取最新版本。";
    private double downloadPercent;
    private bool bannerDismissed;
    private bool disposed;

    public UpdateViewModel(
        string dataDirectory,
        Action<string, ToastSeverity, bool> notify,
        Func<bool> hasActiveTransfers,
        Func<IUpdateService>? serviceFactory = null,
        SemanticVersion? currentVersion = null,
        string? targetDirectory = null)
    {
        CurrentVersion = currentVersion ?? SemanticVersion.FromAssembly(typeof(App).Assembly);
        updatesRoot = Path.Combine(dataDirectory, "updates");
        this.targetDirectory = targetDirectory ?? AppContext.BaseDirectory;
        this.notify = notify;
        this.hasActiveTransfers = hasActiveTransfers;
        if (serviceFactory is not null)
        {
            this.serviceFactory = serviceFactory;
        }
        else
        {
            ownedHttp = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            this.serviceFactory = () => new GitHubUpdateService(ownedHttp);
        }
    }

    public Func<UpdateLaunchPlan, Task>? ApplyHandler { get; set; }

    public SemanticVersion CurrentVersion { get; }
    public string CurrentVersionText => CurrentVersion.TagName;
    public UpdateState State { get => state; private set { if (Set(ref state, value)) NotifyDerived(); } }
    public ReleaseInfo? AvailableRelease { get => availableRelease; private set { if (Set(ref availableRelease, value)) NotifyDerived(); } }
    public string StatusText { get => statusText; private set => Set(ref statusText, value); }
    public double DownloadPercent { get => downloadPercent; private set { if (Set(ref downloadPercent, value)) Notify(nameof(IsIndeterminate)); } }
    public bool HasUpdateBanner => State == UpdateState.Available && AvailableRelease is not null && !bannerDismissed;
    public bool HasBadgeDot => State == UpdateState.Available && AvailableRelease is not null;
    public string BannerText => AvailableRelease is null ? "" : $"发现新版本 {AvailableRelease.TagName}";
    public string ReleaseNotes => AvailableRelease?.ReleaseNotes.Trim() ?? "";
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotes);
    public bool IsProgressVisible => State is UpdateState.Downloading or UpdateState.Verifying;
    public bool IsIndeterminate => State == UpdateState.Verifying || (State == UpdateState.Downloading && DownloadPercent <= 0);
    public bool CanCheck => State is not (UpdateState.Checking or UpdateState.Downloading or UpdateState.Verifying or UpdateState.Applying);
    public bool CanInstall => State == UpdateState.Available && AvailableRelease is not null;
    public bool CanCancel => State is UpdateState.Downloading or UpdateState.Verifying;

    public async Task CheckAsync(bool silent = false)
    {
        if (disposed || !CanCheck) return;
        CancelPendingWork();
        workCts = new CancellationTokenSource();
        var ct = workCts.Token;

        State = UpdateState.Checking;
        StatusText = "正在检查 GitHub 最新版本…";
        try
        {
            var service = serviceFactory();
            var result = await service.CheckForUpdateAsync(CurrentVersion, ct);
            if (result.HasUpdate && result.LatestRelease is { } latest)
            {
                AvailableRelease = latest;
                bannerDismissed = false;
                State = UpdateState.Available;
                var sizePart = latest.AssetSize > 0 ? $"（{Format.Bytes(latest.AssetSize)}）" : "";
                StatusText = $"发现新版本 {latest.TagName}{sizePart}，支持一键下载并自动替换更新。";
                if (!silent) notify($"发现新版本 {latest.TagName}，可在偏好设置中一键更新。", ToastSeverity.Info, false);
            }
            else
            {
                AvailableRelease = null;
                State = UpdateState.UpToDate;
                StatusText = $"当前已是最新版本（{CurrentVersionText}）。";
                if (!silent) notify($"当前已是最新版本（{CurrentVersionText}）。", ToastSeverity.Success, false);
            }
        }
        catch (OperationCanceledException)
        {
            if (State == UpdateState.Checking)
            {
                State = AvailableRelease is not null ? UpdateState.Available : UpdateState.Idle;
                StatusText = AvailableRelease is not null ? $"发现新版本 {AvailableRelease.TagName}。" : "已取消检查更新。";
            }
        }
        catch (Exception ex)
        {
            if (silent)
            {
                State = UpdateState.Idle;
                StatusText = "点击“检查更新”获取最新版本。";
            }
            else
            {
                State = UpdateState.Failed;
                StatusText = "检查更新失败：" + UserText.Compact(ex.Message);
                notify(StatusText, ToastSeverity.Warning, false);
            }
        }
    }

    public async Task DownloadAndApplyAsync()
    {
        if (disposed || AvailableRelease is not { } release || !CanInstall) return;
        if (!UpdateInstaller.CanWriteToDirectory(targetDirectory))
        {
            State = UpdateState.Failed;
            StatusText = "当前程序目录没有写入权限，无法自动覆盖更新。请将程序移至可写目录或以管理员身份运行。";
            notify(StatusText, ToastSeverity.Warning, true);
            return;
        }

        CancelPendingWork();
        workCts = new CancellationTokenSource();
        var ct = workCts.Token;
        DownloadPercent = 0;
        State = UpdateState.Downloading;
        StatusText = $"正在下载 {release.TagName}…";

        try
        {
            var service = serviceFactory();
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                if (disposed) return;
                if (p.Phase == "下载更新包")
                {
                    State = UpdateState.Downloading;
                    DownloadPercent = p.Percent;
                    StatusText = p.TotalBytes > 0
                        ? $"正在下载 {release.TagName}… {p.Percent:0}%（{Format.Bytes(p.ReceivedBytes)} / {Format.Bytes(p.TotalBytes)}）"
                        : $"正在下载 {release.TagName}… {Format.Bytes(p.ReceivedBytes)}";
                }
                else
                {
                    State = UpdateState.Verifying;
                    DownloadPercent = 100;
                    StatusText = p.Phase == "校验完整性" ? "正在校验更新包 SHA-256 完整性…" : "正在解压并验证文件清单…";
                }
            });

            var staged = await service.DownloadAndStageAsync(release, updatesRoot, progress, ct);
            State = UpdateState.Applying;
            StatusText = hasActiveTransfers()
                ? "校验通过，正在安全暂停活动下载、保存队列并重启安装更新…"
                : "校验通过，正在重启并自动应用更新…";

            var plan = service.PrepareInstall(staged, targetDirectory, CurrentVersion, Environment.ProcessId);
            if (ApplyHandler is not null)
                await ApplyHandler(plan);
        }
        catch (OperationCanceledException)
        {
            DownloadPercent = 0;
            State = AvailableRelease is not null ? UpdateState.Available : UpdateState.Idle;
            StatusText = AvailableRelease is not null ? $"已取消下载，新版本 {AvailableRelease.TagName} 仍可随时更新。" : "已取消更新。";
            notify("已取消下载更新。", ToastSeverity.Info, false);
        }
        catch (Exception ex)
        {
            DownloadPercent = 0;
            State = AvailableRelease is not null ? UpdateState.Available : UpdateState.Failed;
            StatusText = "更新失败：" + UserText.Compact(ex.Message);
            notify(StatusText, ToastSeverity.Error, true);
        }
    }

    public void CancelDownload()
    {
        if (!CanCancel) return;
        CancelPendingWork();
    }

    public void DismissBanner()
    {
        bannerDismissed = true;
        Notify(nameof(HasUpdateBanner));
    }

    public void OpenReleasesPage()
    {
        var url = (AvailableRelease?.HtmlUrl ?? GitHubUpdateService.DefaultReleasesPageUri).AbsoluteUri;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { notify("无法打开浏览器：" + ex.Message, ToastSeverity.Warning, false); }
    }

    public void Dispose()
    {
        disposed = true;
        CancelPendingWork();
        ownedHttp?.Dispose();
    }

    private void CancelPendingWork()
    {
        try { workCts?.Cancel(); } catch { }
        workCts?.Dispose();
        workCts = null;
    }

    private void NotifyDerived()
    {
        foreach (var name in new[]
        {
            nameof(HasUpdateBanner), nameof(HasBadgeDot), nameof(BannerText),
            nameof(ReleaseNotes), nameof(HasReleaseNotes),
            nameof(IsProgressVisible), nameof(IsIndeterminate),
            nameof(CanCheck), nameof(CanInstall), nameof(CanCancel)
        }) Notify(name);
    }
}
