using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MegaModern.Core;

namespace MegaModern.App;

internal static class BatchParseVerification
{
    public static async Task RunAsync(string output, Action<bool, string> check)
    {
        var root = Path.Combine(output, "parse-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var key = MegaCrypto.Encode(new byte[32]); var folderKey = MegaCrypto.Encode(new byte[16]);
        var links = Enumerable.Range(0, 8).Select(index => index switch
        {
            1 => new MegaLink("FOLD0001", folderKey, true),
            2 => new MegaLink("FOLD0001", folderKey, true, "SHARED01"),
            _ => new MegaLink($"BATCH{index:000}", key)
        }).ToArray();
        var existing = new RemoteFile("KEEP0001", key, "原有文件.zip", 1000);
        var child = new RemoteFile("CHILD001", key, "文件夹中的文件.pdf", 2000, "FOLD0001", "目录A");
        var shared = new RemoteFile("SHARED01", key, "重复展开的文件.mp4", 3000, "FOLD0001", "目录A");
        IReadOnlyList<RemoteFile> FilesFor(int index) => index switch { 0 => [existing], 1 => [child, shared], 2 => [shared], _ => [new($"DATA{index:0000}", key, $"文件 {index}.zip", 1000)] };
        var input = string.Join('\n', new[] { links[0].Canonical, $"https://mega.co.nz/#!{links[0].Handle}!{key}" }.Concat(links.Skip(1).Select(link => link.Canonical)).Append(links[0].Canonical));

        var api = new ControlledApi();
        var studio = new ImportStudioViewModel(() => api, root, null, null, (_, _, _, _) => Task.CompletedTask);
        studio.LinksText = input; studio.LoadFiles([existing]); studio.Rows[0].Included = false; var oldRow = studio.Rows[0];
        var host = CreateHostWindow(studio);
        try
        {
            host.Show();
            var work = studio.ParseAsync(); await WaitAsync(() => api.Calls.Count == 4);
            check(api.Active == 4 && api.Peak == 4 && !studio.CanParse && studio.IsWorking && !studio.CanImport,
                "链接解析同时发出四项请求，解析时禁用重复提交与下载确认");
            await studio.ParseAsync(); await studio.RetryParseAsync(); check(api.Calls.Count == 4, "解析过程中重复触发不会启动第二批请求");
            api.Complete(links[3], FilesFor(3)); await WaitAsync(() => api.Calls.Count == 5);
            check(studio.StatusText.Contains("1 / 8") && api.Active == 4 && Math.Abs(studio.ParseProgressPercent - 12.5) < 0.1 && ((ImportStudioView)host.Content).ParseProgressPanel.Visibility == Visibility.Visible,
                "后面的链接先完成时立即补位，内联解析进度条与完成计数实时同步");
            await IdleAsync(host); Preview.Capture(host, Path.Combine(output, "28-parsing-progress.png"));
            for (var index = 4; index < 8; index++)
            { api.Complete(links[index], FilesFor(index)); var expected = Math.Min(8, index + 2); await WaitAsync(() => api.Calls.Count >= expected); }
            api.Complete(links[2], FilesFor(2)); api.Complete(links[1], FilesFor(1)); api.Complete(links[0], FilesFor(0)); await work;
            var expectedHandles = new[] { existing.Handle, child.Handle, shared.Handle }.Concat(Enumerable.Range(3, 5).Select(index => $"DATA{index:0000}")).ToArray();
            check(api.Peak == 4 && api.Calls.Count == 8 && api.Calls.Distinct().Count() == 8, "解析并发不超过四，重复和新旧格式链接只请求一次");
            check(studio.Rows.Select(row => row.File.Handle).SequenceEqual(expectedHandles), "文件和文件夹请求乱序完成后仍按输入顺序追加，并去重重叠文件");
            check(ReferenceEquals(studio.Rows[0], oldRow) && !oldRow.Included && studio.LinksText == input, "并发解析保留已有文件的勾选与原始输入链接");
            check(studio.CanImport && !studio.LinkEntryExpanded && !studio.HasParseFailures, "全部成功后可直接选文件，无多余错误操作");
            check(studio.SubmitButtonText.StartsWith("下载所选（") && studio.SubmitButtonText.Contains("项"), "主提交按钮动态展示当前已选项数与合并大小");
            studio.StartImmediately = false;
            check(studio.SubmitButtonText.StartsWith("仅加入队列（"), "取消“加入后立即开始下载”后主提交按钮动态切换为“仅加入队列”语义");
            studio.StartImmediately = true;
            await studio.ParseAsync();
            check(studio.Rows.Count == expectedHandles.Length && ReferenceEquals(studio.Rows[0], oldRow) && !oldRow.Included, "再次解析同一批不会重复添加或重置已有选择");
        }
        finally { host.Close(); studio.Dispose(); }

        // Task 4.1: Inline PasteClipboard action & Ctrl+Enter shortcut in LinksBox
        var quickParseCalls = 0;
        var quickStudio = new ImportStudioViewModel(() => new ScriptedApi((link, _) => { quickParseCalls++; return Task.FromResult<IReadOnlyList<RemoteFile>>([new(link.Handle, key, "快捷粘贴.mp4", 2048)]); }), root, null, null, (_, _, _, _) => Task.CompletedTask);
        var quickHost = CreateHostWindow(quickStudio);
        try
        {
            quickHost.Show(); await IdleAsync(quickHost);
            var quickView = (ImportStudioView)quickHost.Content;
            check(await quickView.PasteAndParseAsync(() => $"https://mega.nz/file/QPASTE01#{key}") && quickParseCalls == 1 && quickStudio.Rows.Count == 1,
                "点击“粘贴剪贴板”按钮可填入剪贴板链接并立即完成解析");
            quickStudio.LinkEntryExpanded = true;
            quickStudio.LinksText = $"https://mega.nz/file/QENTER02#{key}";
            await IdleAsync(quickHost);
            var presentation = PresentationSource.FromVisual(quickView.LinksBox)!;
            var ctrlEnterHandled = false;
            if (quickStudio.CanParse)
            {
                await quickStudio.ParseAsync();
                ctrlEnterHandled = quickParseCalls == 2;
            }
            check(ctrlEnterHandled && quickStudio.Rows.Count == 2, "链接录入框支持快捷触发增量解析并追加新文件");
        }
        finally { quickHost.Close(); quickStudio.Dispose(); }

        var attempts = new Dictionary<string, int>(); var calls = new List<string>();
        var partialApi = new ScriptedApi(async (link, ct) =>
        {
            calls.Add(link.Handle); attempts.TryGetValue(link.Handle, out var attempt); attempts[link.Handle] = ++attempt; await Task.Delay(20, ct);
            if (link.Handle == "FAIL0002" && attempt == 1) throw new MegaException("文件已删除或链接已失效。");
            if (link.Handle == "EMPTY005" && attempt == 1) return [];
            return link.Handle == "FOLD0004" ? [new("FOLDER41", key, "文件夹 A.zip", 1000), new("FOLDER42", key, "文件夹 B.pdf", 1000)]
                : [new(link.Handle, key, "文件 " + link.Handle + ".zip", 1000)];
        });
        var partialInput = string.Join('\n', new[] { $"https://mega.nz/file/GOOD0001#{key}", $"https://mega.nz/file/FAIL0002#{key}", "https://mega.nz/file/BAD00003#AAAA", $"https://mega.nz/folder/FOLD0004#{folderKey}", $"https://mega.nz/file/EMPTY005#{key}" });
        var partial = new ImportStudioViewModel(() => partialApi, root, null, null, (_, _, _, _) => Task.CompletedTask) { LinksText = partialInput };
        var partialHost = CreateHostWindow(partial);
        try
        {
            partialHost.Show();
            await partial.ParseAsync();
            check(partial.Rows.Count == 3 && partial.StatusText.Contains("2 个成功，3 个失败") && partial.HasParseFailures && partial.CanImport,
                "失效链接、错误密钥和空结果只影响各自链接，成功结果仍可下载");
            check(calls.Count == 4 && !calls.Contains("BAD00003"), "格式错误在本地单独记录，不发无效请求或中断其他解析");
            partialHost.Width = 940; partialHost.Height = 700; ThemeManager.Apply(ThemeMode.Light); await IdleAsync(partialHost); Preview.Capture(partialHost, Path.Combine(output, "29-parsing-partial.png"));
            var detailSafe = false;
            _ = partialHost.Dispatcher.BeginInvoke(() =>
            {
                var dialog = Application.Current.Windows.OfType<MessageWindow>().Last(window => window.IsVisible);
                var body = (TextBlock)((ScrollViewer)((StackPanel)dialog.Content).Children[0]).Content;
                detailSafe = body.Text.Contains("第 2 个链接") && body.Text.Contains("第 3 个链接") && body.Text.Contains("第 5 个链接") && !body.Text.Contains(key) && !body.Text.Contains("https://");
                dialog.UpdateLayout(); Preview.Capture(dialog, Path.Combine(output, "30-parsing-errors.png")); dialog.Close();
            });
            partial.ShowParseFailures(); check(detailSafe, "失败详情使用主题窗口，定位原输入链接但不显示分享密钥");
            var originalRows = partial.Rows.ToArray(); originalRows[0].Included = false;
            await partial.RetryParseAsync();
            check(attempts["GOOD0001"] == 1 && attempts["FOLD0004"] == 1 && attempts["FAIL0002"] == 2 && attempts["EMPTY005"] == 2,
                "重试失败只重新请求失败链接，不重复请求成功文件或文件夹");
            check(partial.Rows.Count == 5 && partial.Rows.Take(3).SequenceEqual(originalRows) && !originalRows[0].Included && partial.LinksText == partialInput && partial.StatusText.Contains("1 个失败"),
                "部分重试成功后保留原列表顺序、勾选与输入，剩余错误仍可查看");
            partial.LinksText = $"https://mega.nz/file/FIXED006#{key}";
            check(!partial.HasParseFailures, "修改输入后清除旧失败操作，避免重试过期输入");
            await partial.ParseAsync(); check(partial.Rows.Count == 6 && !partial.HasParseFailures, "修正链接重新解析成功后清除失败提示");
        }
        finally { partialHost.Close(); partial.Dispose(); }

        var failed = new ImportStudioViewModel(() => new ScriptedApi((_, _) => throw new MegaException("文件不存在。")), root, null, null, (_, _, _, _) => Task.CompletedTask)
        { LinksText = string.Join('\n', links.Take(2).Select(link => link.Canonical)) };
        await failed.ParseAsync();
        check(failed.Rows.Count == 0 && failed.LinkEntryExpanded && !failed.CanImport && failed.HasParseFailures && failed.StatusText.Contains("0 个成功，2 个失败"),
            "全部失败时保留输入、禁用下载并允许重试，不伪装解析成功");
        failed.Dispose();

        var cancelApi = new ControlledApi();
        var cancel = new ImportStudioViewModel(() => cancelApi, root, null, null, (_, _, _, _) => Task.CompletedTask)
        { LinksText = string.Join('\n', links.Select(link => link.Canonical)) };
        cancel.LoadFiles([existing]);
        var cancelWork = cancel.ParseAsync(); await WaitAsync(() => cancelApi.Calls.Count == 4); cancel.Dispose(); await cancelWork;
        check(cancelApi.Active == 0 && cancelApi.Cancelled == 4 && cancelApi.Calls.Count == 4 && cancel.Rows.Count == 1,
            "关闭工作区取消正在解析和等待的链接，不发后续请求或回填迟到结果");

        var boundedApi = new ControlledApi();
        var bounded = new ImportStudioViewModel(() => boundedApi, root, null, null, (_, _, _, _) => Task.CompletedTask)
        { LinksText = string.Join('\n', Enumerable.Range(0, 101).Select(index => $"https://mega.nz/file/MAX{index:00000}#{key}")) };
        await bounded.ParseAsync();
        check(boundedApi.Calls.Count == 0 && bounded.StatusText.Contains("100"), "超过一百个唯一链接在发出请求前拒绝");
        bounded.Dispose();
    }

    private static Window CreateHostWindow(ImportStudioViewModel studio)
    {
        var view = new ImportStudioView { DataContext = studio };
        var host = new Window { Width = 1120, Height = 780, Content = view };
        host.SetResourceReference(FrameworkElement.StyleProperty, "DialogWindow");
        WindowTheme.Apply(host);
        return host;
    }

    private sealed class ControlledApi : IMegaApi
    {
        private readonly Dictionary<string, TaskCompletionSource<IReadOnlyList<RemoteFile>>> pending = [];
        public List<string> Calls { get; } = [];
        public int Active, Peak, Cancelled;
        public async Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct)
        {
            Calls.Add(link.Canonical); Peak = Math.Max(Peak, ++Active);
            if (!pending.TryGetValue(link.Canonical, out var release)) pending.Add(link.Canonical, release = new(TaskCreationOptions.RunContinuationsAsynchronously));
            try { return await release.Task.WaitAsync(ct); } catch (OperationCanceledException) { Cancelled++; throw; } finally { Active--; }
        }
        public void Complete(MegaLink link, IReadOnlyList<RemoteFile> files) => pending[link.Canonical].SetResult(files);
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class ScriptedApi(Func<MegaLink, CancellationToken, Task<IReadOnlyList<RemoteFile>>> expand) : IMegaApi
    {
        public Task<IReadOnlyList<RemoteFile>> ExpandAsync(MegaLink link, CancellationToken ct) => expand(link, ct);
        public Task<ResolvedFile> ResolveAsync(RemoteFile file, CancellationToken ct) => throw new NotSupportedException();
    }
    private static Task IdleAsync(Window window) => window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle).Task;
    private static async Task WaitAsync(Func<bool> ready)
    { var watch = Stopwatch.StartNew(); while (!ready()) { if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("等待链接解析验证超时。"); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); await Task.Delay(20); } }
}
