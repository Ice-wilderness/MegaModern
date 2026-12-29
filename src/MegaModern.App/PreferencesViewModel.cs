using System.IO;

namespace MegaModern.App;

public sealed class PreferencesViewModel : Observable
{
    private readonly MainViewModel main;
    private readonly Action resetWindowLayout;
    private string customSpeedText = "0";
    private string appKeyText = "";
    private string validationError = "";

    public PreferencesViewModel(MainViewModel main, Action resetWindowLayout)
    {
        this.main = main;
        this.resetWindowLayout = resetWindowLayout;
        SyncFromSettings();
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Settings)) SyncFromSettings();
        };
    }

    public AppSettings Settings => main.Settings;
    public string DataDirectory => main.DataDirectory;
    public UpdateViewModel Updater => main.Updater;

    public bool IsThemeSystem { get => Settings.Theme == ThemeMode.System; set { if (value) _ = SaveAsync(Settings with { Theme = ThemeMode.System }); } }
    public bool IsThemeLight { get => Settings.Theme == ThemeMode.Light; set { if (value) _ = SaveAsync(Settings with { Theme = ThemeMode.Light }); } }
    public bool IsThemeDark { get => Settings.Theme == ThemeMode.Dark; set { if (value) _ = SaveAsync(Settings with { Theme = ThemeMode.Dark }); } }

    public bool IsDensityComfortable { get => Settings.QueueDensity == QueueDensity.Comfortable; set { if (value) _ = main.SetQueueDensityAsync(QueueDensity.Comfortable); } }
    public bool IsDensityCompact { get => Settings.QueueDensity == QueueDensity.Compact; set { if (value) _ = main.SetQueueDensityAsync(QueueDensity.Compact); } }

    public bool GroupByBatch { get => Settings.GroupByBatch; set => _ = main.SetGroupByBatchAsync(value); }
    public bool EnableAnimations { get => Settings.EnableAnimations; set => _ = SetEnableAnimationsAsync(value); }
    public Task SetEnableAnimationsAsync(bool value) => SaveAsync(Settings with { EnableAnimations = value });
    public bool ClipboardWatchEnabled { get => Settings.ClipboardWatchEnabled; set => _ = SaveAsync(Settings with { ClipboardWatchEnabled = value }); }
    public bool AutoCheckUpdates { get => Settings.AutoCheckUpdates; set => _ = SaveAsync(Settings with { AutoCheckUpdates = value }); }
    public bool DeleteLocalFilesOnRemove { get => Settings.DeleteLocalFilesOnRemove; set => _ = SaveAsync(Settings with { DeleteLocalFilesOnRemove = value }); }

    public bool IsCloseHideToTray { get => Settings.CloseAction == WindowCloseAction.HideToTray; set { if (value) _ = SaveAsync(Settings with { CloseAction = WindowCloseAction.HideToTray }); } }
    public bool IsCloseExit { get => Settings.CloseAction == WindowCloseAction.Exit; set { if (value) _ = SaveAsync(Settings with { CloseAction = WindowCloseAction.Exit }); } }

    public string DownloadDirectory => Settings.DownloadDirectory;
    public int ParallelFiles => Settings.ParallelFiles;
    public int Connections => Settings.Connections;
    public int PreviewConcurrency => Settings.PreviewConcurrency;
    public int PreviewConnections => Settings.PreviewConnections;
    public int SpeedLimitKB => Settings.SpeedLimitKB;
    public string SpeedSummary => SpeedLimitKB == 0 ? "当前：不限速" : $"当前：{Format.Bytes(SpeedLimitKB * 1024L)}/s";

    public bool CanDecreaseParallel => ParallelFiles > 1;
    public bool CanIncreaseParallel => ParallelFiles < 5;
    public bool CanDecreaseConnections => Connections > 1;
    public bool CanIncreaseConnections => Connections < 8;
    public bool CanDecreasePreviewConcurrency => PreviewConcurrency > 1;
    public bool CanIncreasePreviewConcurrency => PreviewConcurrency < 8;
    public bool CanDecreasePreviewConnections => PreviewConnections > 1;
    public bool CanIncreasePreviewConnections => PreviewConnections < 8;

    public string CustomSpeedText { get => customSpeedText; set => Set(ref customSpeedText, value); }
    public string AppKeyText { get => appKeyText; set => Set(ref appKeyText, value); }
    public string ValidationError { get => validationError; private set { if (Set(ref validationError, value)) Notify(nameof(HasValidationError)); } }
    public bool HasValidationError => !string.IsNullOrEmpty(validationError);

    public Task SetParallelFilesAsync(int value)
    {
        if (value is < 1 or > 5) { ValidationError = "同时下载文件数必须在 1–5 之间。"; return Task.CompletedTask; }
        ValidationError = "";
        return SaveAsync(Settings with { ParallelFiles = value });
    }

    public Task SetConnectionsAsync(int value)
    {
        if (value is < 1 or > 8) { ValidationError = "每文件连接数必须在 1–8 之间。"; return Task.CompletedTask; }
        ValidationError = "";
        return SaveAsync(Settings with { Connections = value });
    }

    public Task SetPreviewConcurrencyAsync(int value)
    {
        if (value is < 1 or > 8) { ValidationError = "预览并发数必须在 1–8 之间。"; return Task.CompletedTask; }
        ValidationError = "";
        return SaveAsync(Settings with { PreviewConcurrency = value });
    }

    public Task SetPreviewConnectionsAsync(int value)
    {
        if (value is < 1 or > 8) { ValidationError = "单视频读取连接数必须在 1–8 之间。"; return Task.CompletedTask; }
        ValidationError = "";
        return SaveAsync(Settings with { PreviewConnections = value });
    }

    public Task ApplySpeedLimitTextAsync(string text)
    {
        if (!int.TryParse(text.Trim(), out var kb) || kb is < 0 or > 1_000_000)
        {
            ValidationError = "全局下载限速请输入 0–1,000,000 KB/s，0 表示不限速。";
            return Task.CompletedTask;
        }
        ValidationError = "";
        return SaveAsync(Settings with { SpeedLimitKB = kb });
    }

    public Task ApplyDownloadDirectoryAsync(string directory)
    {
        var trimmed = directory.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || !Path.IsPathFullyQualified(trimmed))
        {
            ValidationError = "请选择完整的本地保存路径。";
            return Task.CompletedTask;
        }
        ValidationError = "";
        return SaveAsync(Settings with { DownloadDirectory = Path.GetFullPath(trimmed) });
    }

    public Task ApplyApplicationKeyAsync()
    {
        ValidationError = "";
        return SaveAsync(Settings with { ApplicationKey = AppKeyText.Trim() });
    }

    public Task ResetWindowLayoutAsync()
    {
        ValidationError = "";
        resetWindowLayout();
        return SaveAsync(Settings with { WindowWidth = 1440, WindowHeight = 900, StartMaximized = false, WindowLeft = null, WindowTop = null });
    }

    public void OpenDownloadsDirectory() => main.OpenDirectory(DownloadDirectory);
    public void OpenDataDirectory() => main.OpenDirectory(DataDirectory);

    private async Task SaveAsync(AppSettings updated)
    {
        try
        {
            ValidationError = "";
            await main.ApplySettingsAsync(updated, notifyToast: false);
            SyncFromSettings();
            main.Inform("偏好设置已更新。", ToastSeverity.Success);
        }
        catch (Exception ex)
        {
            ValidationError = UserText.Compact(ex.Message);
        }
    }

    private void SyncFromSettings()
    {
        customSpeedText = Settings.SpeedLimitKB.ToString();
        appKeyText = Settings.ApplicationKey;
        foreach (var p in new[]
        {
            nameof(Settings), nameof(IsThemeSystem), nameof(IsThemeLight), nameof(IsThemeDark),
            nameof(IsDensityComfortable), nameof(IsDensityCompact), nameof(GroupByBatch), nameof(EnableAnimations),
            nameof(ClipboardWatchEnabled), nameof(AutoCheckUpdates), nameof(DeleteLocalFilesOnRemove),
            nameof(IsCloseHideToTray), nameof(IsCloseExit), nameof(DownloadDirectory),
            nameof(ParallelFiles), nameof(Connections), nameof(PreviewConcurrency), nameof(PreviewConnections),
            nameof(SpeedLimitKB), nameof(SpeedSummary),
            nameof(CanDecreaseParallel), nameof(CanIncreaseParallel),
            nameof(CanDecreaseConnections), nameof(CanIncreaseConnections),
            nameof(CanDecreasePreviewConcurrency), nameof(CanIncreasePreviewConcurrency),
            nameof(CanDecreasePreviewConnections), nameof(CanIncreasePreviewConnections),
            nameof(CustomSpeedText), nameof(AppKeyText)
        }) Notify(p);
    }
}
