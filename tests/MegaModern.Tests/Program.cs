using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MegaModern.Core;

var root = Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/tests");
Directory.CreateDirectory(root);
var oracle = JsonSerializer.Deserialize<Oracle>(await File.ReadAllTextAsync(Path.Combine(root, "vectors.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
var fixture = oracle.Vectors.Last();
var encrypted = await File.ReadAllBytesAsync(Path.Combine(root, "encrypted.bin"));
Assert(Convert.ToHexString(SHA256.HashData(encrypted)).Equals(fixture.EncryptedSha256, StringComparison.OrdinalIgnoreCase), "独立测试密文损坏");
var sandbox = Path.Combine(root, "run-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sandbox);
var tests = new List<(string Name, Func<Task> Run)>();
void Test(string name, Action action) => tests.Add((name, () => { action(); return Task.CompletedTask; }));
void AsyncTest(string name, Func<Task> action) => tests.Add((name, action));
string NewPath(string name) => Path.Combine(sandbox, Guid.NewGuid().ToString("N"), name);
var key = fixture.FullKey;

Test("新旧文件链接归一化、去重与文件夹选择器", () =>
{
    var modern = MegaLink.Parse($"https://mega.nz/file/AbCd1234#{key}");
    var old = MegaLink.Parse($"https://mega.co.nz/#!AbCd1234!{key}");
    Assert(modern == old, "新旧格式不一致");
    Assert(MegaLink.Extract(modern.Canonical + "\n" + old.Canonical).Count == 1, "没有去重");
    var folder = MegaLink.Parse($"https://mega.nz/folder/Fold1234#{oracle.Key}/folder/Subf1234");
    Assert(folder.IsFolder && folder.SelectedIsFolder && folder.SelectedNode == "Subf1234", "选择器丢失");
});
Test("拒绝伪造域名、缺失密钥与无效密钥长度", () =>
{
    Throws<FormatException>(() => MegaLink.Parse($"https://mega.nz.example.com/file/AbCd1234#{key}"));
    Throws<FormatException>(() => MegaLink.Parse("https://mega.nz/file/AbCd1234"));
    Throws<FormatException>(() => MegaLink.Parse("https://mega.nz/file/AbCd1234#AAAA"));
    Throws<FormatException>(() => MegaLink.Parse($"http://mega.nz/file/AbCd1234#{key}"));
});
Test("批量候选提取保留原位置和格式错误，严格提取仍校验密钥", () =>
{
    var valid = $"https://mega.nz/file/AbCd1234#{key}";
    var invalid = "https://mega.nz/file/Bad00000#AAAA";
    var candidates = MegaLink.ExtractCandidates(valid + "\n" + invalid + "\n" + valid);
    Assert(candidates.SequenceEqual(new[] { valid, invalid, valid }), "候选位置、重复项或格式错误被提前丢弃");
    Throws<FormatException>(() => MegaLink.Extract(valid + "\n" + invalid));
});
Test("Windows 文件名、路径穿越与同名保护", () =>
{
    Assert(SafePaths.FileName("CON.txt") == "_CON.txt", "设备名未处理");
    Assert(!SafePaths.FileName("a/b:c?.txt").Contains(':'), "非法字符未处理");
    var path = SafePaths.Under(sandbox, "../../子目录", "../文件.txt");
    Assert(path.StartsWith(sandbox + Path.DirectorySeparatorChar), "发生路径穿越");
    Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "keep");
    Assert(SafePaths.Unique(path) != path && File.ReadAllText(path) == "keep", "覆盖了已有文件");
});
Test("AES-CTR 零密钥已知答案与任意偏移", () =>
{
    var full = MegaCrypto.Encode(new byte[32]); var data = new byte[32];
    MegaCrypto.Transform(data, 0, full);
    Assert(Convert.ToHexString(data.AsSpan(0, 16)) == "66E94BD4EF8A2C3B884CFA59CA342B2E", "不符合 AES 已知答案");
    var tail = new byte[19]; MegaCrypto.Transform(tail, 13, full);
    Assert(data.AsSpan(13, 19).SequenceEqual(tail), "非对齐位置不一致");
});
foreach (var vector in oracle.Vectors)
{
    AsyncTest($"独立 Node/OpenSSL 向量：{vector.Length} 字节的 CTR 与 Meta-MAC", async () =>
    {
        var plain = Plain(vector.Length); var path = NewPath("vector.bin"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, plain);
        Assert(Hash(plain) == vector.Sha256, "测试明文生成错误");
        var meta = await MegaCrypto.ComputeMetaMacAsync(path, MegaCrypto.Decode(oracle.Key), MegaCrypto.Decode(oracle.Nonce));
        Assert(MegaCrypto.Encode(meta) == vector.MetaMac, "Meta-MAC 与独立向量不一致");
        MegaCrypto.Transform(plain, 0, vector.FullKey);
        Assert(Hash(plain) == vector.EncryptedSha256, "CTR 与 OpenSSL 不一致");
        var odd = Math.Min(37, plain.Length); var slice = plain.AsSpan(odd).ToArray(); MegaCrypto.Transform(slice, odd, vector.FullKey);
        Assert(slice.SequenceEqual(Plain(vector.Length).AsSpan(odd).ToArray()), "偏移解密错误");
    });
}
AsyncTest("MEGA API 请求参数、HTTPS 直链与属性解密", async () =>
{
    using var client = new HttpClient(new MockApi(async request =>
    {
        Assert(request.RequestUri!.Scheme == "https", "API 未使用 HTTPS");
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var command = body.RootElement[0];
        Assert(command.GetProperty("a").GetString() == "g" && command.GetProperty("ssl").GetInt32() == 2, "请求参数错误");
        Assert(command.GetProperty("p").GetString() == "AbCd1234", "句柄错误");
        return JsonResponse(new[] { new { s = fixture.Length, at = Attributes("中文 文件.bin", MegaCrypto.FileKey(key)), g = "https://cdn.example.test/blob" } });
    }));
    var files = await new MegaApi(client).ExpandAsync(MegaLink.Parse($"https://mega.nz/file/AbCd1234#{key}"), default);
    Assert(files.Single().Name == "中文 文件.bin" && files[0].Size == fixture.Length, "解析错误");
});
AsyncTest("文件夹展开、层级保留与选择性导入", async () =>
{
    var shared = MegaCrypto.Decode(oracle.Key);
    string Wrap(byte[] bytes) { using var aes = Aes.Create(); aes.Key = shared; return "Fold1234:" + MegaCrypto.Encode(aes.EncryptEcb(bytes, PaddingMode.None)); }
    var nodes = new object[]
    {
        new { h="Fold1234", p="outside", t=1, a=Attributes("资料",shared), k=Wrap(shared), s=0 },
        new { h="Subf1234", p="Fold1234", t=1, a=Attributes("子目录",shared), k=Wrap(shared), s=0 },
        new { h="File1234", p="Subf1234", t=0, a=Attributes("样本.bin",MegaCrypto.FileKey(key)), k=Wrap(MegaCrypto.Decode(key)), s=fixture.Length },
        new { h="File5678", p="Fold1234", t=0, a=Attributes("其他.bin",MegaCrypto.FileKey(key)), k=Wrap(MegaCrypto.Decode(key)), s=fixture.Length }
    };
    using var client = new HttpClient(new MockApi(request =>
    {
        Assert(request.RequestUri!.Query.Contains("n=Fold1234"), "缺少文件夹上下文");
        return Task.FromResult(JsonResponse(new[] { new { f = nodes } }));
    }));
    var api = new MegaApi(client);
    var all = await api.ExpandAsync(new("Fold1234", oracle.Key, true), default);
    Assert(all.Count == 2 && all.Single(n => n.Name == "样本.bin").RelativeDirectory == Path.Combine("资料", "子目录"), "目录层级错误");
    var selected = await api.ExpandAsync(new("Fold1234", oracle.Key, true, "Subf1234", true), default);
    Assert(selected.Count == 1 && selected[0].Handle == "File1234", "导入了选择范围之外的节点");
});
AsyncTest("配额错误正确分类，拒绝非 HTTPS 数据地址", async () =>
{
    using var quota = new HttpClient(new MockApi(_ => Task.FromResult(JsonResponse(new[] { -17 }))));
    var error = await ThrowsAsync<MegaException>(() => new MegaApi(quota).ResolveAsync(new("AbCd1234", key, "", fixture.Length), default));
    Assert(error.Quota, "配额错误未分类");
    using var insecure = new HttpClient(new MockApi(_ => Task.FromResult(JsonResponse(new[] { new { s = fixture.Length, at = Attributes("test", MegaCrypto.FileKey(key)), g = "http://cdn.example.test/blob" } }))));
    await ThrowsAsync<MegaException>(() => new MegaApi(insecure).ResolveAsync(new("AbCd1234", key, "", fixture.Length), default));
});
AsyncTest("真实本地 HTTP：并发分块、解密、校验与落盘", async () =>
{
    await using var server = new FixtureServer(encrypted) { DelayMilliseconds = 3 };
    using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    var path = NewPath("中文 完整文件.bin"); var id = Guid.NewGuid();
    var file = new RemoteFile("AbCd1234", key, "中文 完整文件.bin", fixture.Length);
    await new DownloadEngine(http, new()).DownloadAsync(new(file, server.Uri), path, id, 3, null, default);
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "最终文件与独立原文不一致");
    Assert(server.MaxConcurrency is >= 2 and <= 3, "未正确并发下载");
    Assert(!Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part*").Any(), "完成后未清理临时文件");
});
AsyncTest("暂停后新实例续传，不重复请求已提交分块", async () =>
{
    await using var server = new FixtureServer(encrypted);
    using var http = new HttpClient(); using var cts = new CancellationTokenSource();
    var path = NewPath("resume.bin"); var id = Guid.NewGuid(); var file = new RemoteFile("AbCd1234", key, "resume.bin", fixture.Length);
    var progress = new InlineProgress<DownloadProgress>(p => { if (p.DurableBytes >= DownloadEngine.BlockSize && p.Phase == "下载中") cts.Cancel(); });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(file, server.Uri), path, id, 1, progress, cts.Token));
    Assert(!File.Exists(path), "暂停任务错误地生成最终文件");
    server.Requests.Clear();
    await new DownloadEngine(http, new()).DownloadAsync(new(file, server.Uri), path, id, 3, null, default);
    Assert(!server.Requests.Contains(0), "重复下载了已提交分块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "续传文件不正确");
});
AsyncTest("续传时发现本地损坏分块并重新下载", async () =>
{
    await using var server = new FixtureServer(encrypted);
    using var http = new HttpClient(); using var cts = new CancellationTokenSource();
    var path = NewPath("repair.bin"); var id = Guid.NewGuid(); var file = new RemoteFile("AbCd1234", key, "repair.bin", fixture.Length);
    var progress = new InlineProgress<DownloadProgress>(p => { if (p.DurableBytes >= DownloadEngine.BlockSize) cts.Cancel(); });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(file, server.Uri), path, id, 1, progress, cts.Token));
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    using (var stream = new FileStream(part, FileMode.Open, FileAccess.Write)) stream.WriteByte(99);
    server.Requests.Clear();
    await new DownloadEngine(http, new()).DownloadAsync(new(file, server.Uri), path, id, 2, null, default);
    Assert(server.Requests.Contains(0), "损坏分块未重新下载");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "修复失败");
});
AsyncTest("网络截断重试与字节范围正确性", async () =>
{
    await using var server = new FixtureServer(encrypted) { TruncateOnce = true };
    using var http = new HttpClient(); var path = NewPath("retry.bin");
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "retry.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 1, null, default);
    Assert(server.Requests.Count(n => n == 0) == 2, "截断分块未重试");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "重试文件不正确");
});
AsyncTest("错误密文不能通过完整性校验或生成最终文件", async () =>
{
    var bad = encrypted.ToArray(); bad[77] ^= 128;
    await using var server = new FixtureServer(bad); using var http = new HttpClient(); var path = NewPath("bad.bin");
    await ThrowsAsync<CryptographicException>(() => new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "bad.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 3, null, default));
    Assert(!File.Exists(path), "错误密文生成了最终文件");
});
Test("原版续传公式的非 AES 块对齐风险：条件验证", () =>
{
    // Static arithmetic check, not execution/reproduction of the original application.
    const int offset = 100003;
    var correct = encrypted.AsSpan(offset, 64).ToArray();
    MegaCrypto.Transform(correct, offset, key);
    Assert(correct.SequenceEqual(Plain(offset + 64).AsSpan(offset, 64).ToArray()), "新版任意偏移解密不正确");
    var oldPosition = ((offset + 15L) / 16) * 16; // old code: IncrementCounter(Ceiling(offset / 16)).
    var misaligned = encrypted.AsSpan(offset, 64).ToArray();
    MegaCrypto.Transform(misaligned, oldPosition, key);
    Assert(!misaligned.SequenceEqual(correct), "未暴露向上取整且不跳过块内字节的错位风险");
});
AsyncTest("非 16 字节边界断流：完整分块重试且最终文件正确", async () =>
{
    await using var server = new FixtureServer(encrypted) { TruncateOnce = true, TruncatedBytes = DownloadEngine.BlockSize / 2 + 3 };
    using var http = new HttpClient(); var path = NewPath("odd-cut.bin");
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "odd-cut.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 1, null, default);
    Assert(server.Requests.Count(n => n == 0) == 2, "非对齐截断后没有重试完整分块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "非对齐断流造成最终文件损坏");
});
AsyncTest("更换下载端点并创建新连接后续传：跳过已完成块且校验通过", async () =>
{
    await using var before = new FixtureServer(encrypted);
    await using var after = new FixtureServer(encrypted);
    using var originalHttp = new HttpClient(); using var newHttp = new HttpClient(); using var pause = new CancellationTokenSource();
    var path = NewPath("endpoint-change.bin"); var id = Guid.NewGuid();
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    var file = new RemoteFile("AbCd1234", key, "endpoint-change.bin", fixture.Length);
    var progress = new InlineProgress<DownloadProgress>(p =>
    {
        if (p.Phase == "下载中" && p.DurableBytes >= DownloadEngine.BlockSize && File.Exists(part + ".json")) pause.Cancel();
    });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(originalHttp, new()).DownloadAsync(new(file, before.Uri), path, id, 1, progress, pause.Token));
    Assert(!File.Exists(path), "暂停后错误生成最终文件");
    Assert(before.Uri != after.Uri, "测试没有切换端点");
    await new DownloadEngine(newHttp, new()).DownloadAsync(new(file, after.Uri), path, id, 3, null, default);
    Assert(!after.Requests.Contains(0), "切换端点后重复请求了已完成块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "切换端点续传后文件损坏");
});
AsyncTest("HTTP 509 停止传输并保留配额错误类型", async () =>
{
    await using var server = new FixtureServer(encrypted) { Status = 509 }; using var http = new HttpClient(); var path = NewPath("quota.bin");
    var error = await ThrowsAsync<MegaException>(() => new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "quota.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 3, null, default));
    Assert(error.Quota && !File.Exists(path), "配额处理错误");
});
AsyncTest("已有文件不覆盖；空文件也完成 MAC 校验", async () =>
{
    await using var server = new FixtureServer([]); using var http = new HttpClient(); var path = NewPath("empty.bin");
    var empty = oracle.Vectors[0];
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", empty.FullKey, "empty.bin", 0), server.Uri), path, Guid.NewGuid(), 3, null, default);
    Assert(new FileInfo(path).Length == 0 && server.Requests.IsEmpty, "空文件处理错误");
    await File.WriteAllTextAsync(path, "keep");
    await ThrowsAsync<IOException>(() => new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "empty.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 3, null, default));
    Assert(await File.ReadAllTextAsync(path) == "keep", "覆盖了已有文件");
});
AsyncTest("全局限速预算可取消且对多调用生效", async () =>
{
    var gate = new BandwidthGate { BytesPerSecond = 1024 };
    var watch = System.Diagnostics.Stopwatch.StartNew();
    await Task.WhenAll(gate.WaitAsync(128, default), gate.WaitAsync(128, default));
    Assert(watch.Elapsed.TotalMilliseconds >= 210, "限速预算未按全局累加");
    using var cts = new CancellationTokenSource(30);
    await ThrowsAsync<OperationCanceledException>(() => gate.WaitAsync(1024 * 1024, cts.Token));
    using var resumed = new CancellationTokenSource(1200);
    await gate.WaitAsync(128, resumed.Token);
    gate.BytesPerSecond = 0; await gate.WaitAsync(1024 * 1024, default);
});

AsyncTest("自动修复首次接收时的单块错误：只额外获取一个块", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start == 0 && n == 1) bytes[77] ^= 128; return bytes; } };
    using var http = new HttpClient(); var path = NewPath("repair-one.bin");
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "repair-one.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 3, null, default);
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "单块自动修复失败");
    Assert(server.Requests.Count(x => x == 0) == 2 && server.Requests.Count(x => x == DownloadEngine.BlockSize) == 1 && server.Requests.Count(x => x == 2L * DownloadEngine.BlockSize) == 1, "无损分块被重复下载");
    Assert(!Directory.GetFiles(Path.GetDirectoryName(path)!, ".megamodern-*").Any(), "完成后修复日志未清理");
});
AsyncTest("多个首次错误块累计替换后通过总校验，健康尾块不重下", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start < 2L * DownloadEngine.BlockSize && n == 1) bytes[17] ^= 64; return bytes; } };
    using var http = new HttpClient(); var path = NewPath("repair-many.bin");
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "repair-many.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 3, null, default);
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "多块修复失败");
    Assert(server.Requests.Count(x => x == 0) == 2 && server.Requests.Count(x => x == DownloadEngine.BlockSize) == 2 && server.Requests.Count(x => x == 2L * DownloadEngine.BlockSize) == 1, "未在总校验成功时停止复核");
});
AsyncTest("只有尾块首次损坏时有界复核全文件，不虚构瞬时定位", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start == 2L * DownloadEngine.BlockSize && n == 1) bytes[0] ^= 1; return bytes; } };
    using var http = new HttpClient(); var path = NewPath("repair-last.bin");
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "repair-last.bin", fixture.Length), server.Uri), path, Guid.NewGuid(), 3, null, default);
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256 && server.Requests.Count == 6, "尾块复核范围或结果不正确");
});
AsyncTest("本地变化可定位：MAC 失败后只补下载哈希不一致块", async () =>
{
    await using var server = new FixtureServer(encrypted); using var http = new HttpClient();
    var original = Plain(fixture.Length); var damaged = original.ToArray(); damaged[DownloadEngine.BlockSize + 19] ^= 8;
    var path = NewPath("local-damage.part"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, damaged);
    var receipts = Receipts(original);
    await using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.Asynchronous);
    async Task<byte[]> Fetch(int index, Action<long> report, CancellationToken ct)
    {
        var start = (long)index * DownloadEngine.BlockSize; var end = Math.Min(start + DownloadEngine.BlockSize, fixture.Length) - 1;
        var bytes = await http.GetByteArrayAsync(new Uri(server.Uri.AbsoluteUri + $"/{start}-{end}"), ct);
        MegaCrypto.Transform(bytes, start, key); report(bytes.Length); return bytes;
    }
    await IntegrityRepair.VerifyAsync(file, path, new("AbCd1234", key, "local-damage.part", fixture.Length), receipts, null, Fetch, _ => Task.CompletedTask, null, default);
    await file.DisposeAsync();
    Assert(server.Requests.Count == 1 && server.Requests.Contains(DownloadEngine.BlockSize), "没有精准补下本地损坏块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "本地损坏修复失败");
    IntegrityRepair.CleanupBackups(path);
});
AsyncTest("协议 MAC 缓存正确更新跨 4 MiB 边界的协议分块", async () =>
{
    var original = Plain(fixture.Length); var damaged = original.ToArray();
    damaged[DownloadEngine.BlockSize - 1] ^= 16; damaged[DownloadEngine.BlockSize + 9] ^= 32;
    var path = NewPath("mac-boundary.part"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, damaged);
    await using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.Asynchronous);
    var snapshot = await FileMacSnapshot.CreateAsync(file.SafeFileHandle, fixture.Length, MegaCrypto.FileKey(key), MegaCrypto.Decode(key).AsSpan(16, 8).ToArray(), null, default);
    Assert(!snapshot.Matches(key), "错误样本意外通过校验");
    await RandomAccess.WriteAsync(file.SafeFileHandle, original.AsMemory(0, DownloadEngine.BlockSize), 0);
    await snapshot.RecheckRangeAsync(file.SafeFileHandle, 0, DownloadEngine.BlockSize, default);
    Assert(!snapshot.Matches(key), "遗漏了跨传输块的协议 MAC");
    await RandomAccess.WriteAsync(file.SafeFileHandle, original.AsMemory(DownloadEngine.BlockSize, DownloadEngine.BlockSize), DownloadEngine.BlockSize);
    await snapshot.RecheckRangeAsync(file.SafeFileHandle, DownloadEngine.BlockSize, DownloadEngine.BlockSize, default);
    Assert(snapshot.Matches(key), "增量 MAC 与独立已知答案不一致");
});
AsyncTest("修复过程可暂停并由新实例继续，不重复复核已提交块", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start < 2L * DownloadEngine.BlockSize && n == 1) bytes[13] ^= 1; return bytes; } };
    using var http = new HttpClient(); using var pause = new CancellationTokenSource();
    var path = NewPath("repair-resume.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "repair-resume.bin", fixture.Length);
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    var progress = new InlineProgress<DownloadProgress>(p =>
    {
        if (p.Phase != "修复中" || !File.Exists(part + ".json")) return;
        var state = JsonSerializer.Deserialize<ResumeState>(File.ReadAllText(part + ".json"));
        if (state?.Repair is { RepairedBlocks: >= 1 } saved && saved.CheckedBlocks?.Contains(0) == true) pause.Cancel();
    });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, progress, pause.Token));
    Assert(!File.Exists(path) && Directory.GetFiles(Path.GetDirectoryName(path)!, "*.bak").Length == 1, "暂停修复时未保留原始块备份");
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default);
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256 && server.Requests.Count(x => x == 0) == 2, "新实例没有继续修复进度");
});
AsyncTest("持续相同错误数据只复核一轮，保留全部分块凭据", async () =>
{
    var bad = encrypted.ToArray(); bad[19] ^= 8;
    await using var server = new FixtureServer(bad); using var http = new HttpClient();
    var path = NewPath("repair-bounded.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "repair-bounded.bin", fixture.Length);
    await ThrowsAsync<CryptographicException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default));
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    var state = JsonSerializer.Deserialize<ResumeState>(await File.ReadAllTextAsync(part + ".json"));
    Assert(!File.Exists(path) && server.Requests.Count == 6 && state?.Blocks.Count == 3 && state.Repair?.Exhausted == true, "失败后清空了进度或无限循环");
});
AsyncTest("错误修复候选回滚原始数据，健康块不会被错误源永久替换", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) =>
    {
        if (start == 0) bytes[19] ^= (byte)(n == 1 ? 1 : 2);
        if (start == DownloadEngine.BlockSize && n > 1) bytes[21] ^= 4;
        return bytes;
    } };
    using var http = new HttpClient(); var path = NewPath("repair-rollback.bin"); var id = Guid.NewGuid();
    await ThrowsAsync<CryptographicException>(() => new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "repair-rollback.bin", fixture.Length), server.Uri), path, id, 3, null, default));
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    var expected = Plain(fixture.Length); expected[19] ^= 1;
    Assert(Hash(await File.ReadAllBytesAsync(part)) == Hash(expected), "回滚没有恢复修复前的数据");
    Assert(!File.Exists(path) && !Directory.GetFiles(Path.GetDirectoryName(path)!, "*.bak").Any(), "错误修复被当成成功或未结束回滚");
});
AsyncTest("自动修复会刷新地址，遇到过期地址再刷新一次", async () =>
{
    await using var initial = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start == 0 && n == 1) bytes[25] ^= 4; return bytes; } };
    await using var expired = new FixtureServer(encrypted) { Status = 403 };
    await using var fresh = new FixtureServer(encrypted);
    using var http = new HttpClient(); var path = NewPath("repair-url.bin"); var remote = new RemoteFile("AbCd1234", key, "repair-url.bin", fixture.Length); var refreshes = 0;
    Task<ResolvedFile> Refresh(CancellationToken _) => Task.FromResult(new ResolvedFile(remote, ++refreshes == 1 ? expired.Uri : fresh.Uri));
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, initial.Uri), path, Guid.NewGuid(), 3, null, default, Refresh);
    Assert(refreshes == 2 && fresh.Requests.Count == 1 && Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "修复地址刷新处理失败");
});
AsyncTest("修复时配额耗尽保留进度，之后刷新地址可继续修复", async () =>
{
    await using var initial = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start == 0 && n == 1) bytes[29] ^= 16; return bytes; } };
    await using var quota = new FixtureServer(encrypted) { Status = 509 };
    await using var fresh = new FixtureServer(encrypted);
    using var http = new HttpClient(); var path = NewPath("repair-quota.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "repair-quota.bin", fixture.Length);
    var error = await ThrowsAsync<MegaException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, initial.Uri), path, id, 3, null, default,
        _ => Task.FromResult(new ResolvedFile(remote, quota.Uri))));
    Assert(error.Quota && !File.Exists(path), "修复配额错误未保留");
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, fresh.Uri), path, id, 3, null, default);
    Assert(fresh.Requests.Count == 1 && Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "配额后续修复错误地重下整个文件");
});
AsyncTest("修复刷新时文件身份变化，停止且保留原数据", async () =>
{
    await using var initial = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start == 0 && n == 1) bytes[9] ^= 1; return bytes; } };
    using var http = new HttpClient(); var path = NewPath("repair-identity.bin"); var remote = new RemoteFile("AbCd1234", key, "repair-identity.bin", fixture.Length);
    await ThrowsAsync<IOException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, initial.Uri), path, Guid.NewGuid(), 3, null, default,
        _ => Task.FromResult(new ResolvedFile(remote with { Handle = "Changed1" }, initial.Uri))));
    Assert(initial.Requests.Count == 3 && !File.Exists(path), "身份变化后仍请求了修复数据");
});
AsyncTest("修复回滚可中断，重启完成回滚而不再下载", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) =>
    {
        if (start == 0) bytes[19] ^= (byte)(n == 1 ? 1 : 2);
        if (start == DownloadEngine.BlockSize && n > 1) bytes[21] ^= 4;
        return bytes;
    } };
    using var http = new HttpClient(); using var pause = new CancellationTokenSource();
    var path = NewPath("rollback-resume.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "rollback-resume.bin", fixture.Length);
    var progress = new InlineProgress<DownloadProgress>(p => { if (p.Detail?.Contains("正在保留修复前") == true) pause.Cancel(); });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, progress, pause.Token));
    var previousRequests = server.Requests.Count;
    await ThrowsAsync<CryptographicException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default));
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    var expected = Plain(fixture.Length); expected[19] ^= 1;
    Assert(server.Requests.Count == previousRequests && Hash(await File.ReadAllBytesAsync(part)) == Hash(expected), "中断回滚后未恢复原始状态");
});
AsyncTest("本地坏块修复失败回滚后，仍保留最初的预期哈希", async () =>
{
    var bad = encrypted.ToArray(); bad[19] ^= 16;
    await using var server = new FixtureServer(bad); using var http = new HttpClient();
    var original = Plain(fixture.Length); var damaged = original.ToArray(); damaged[1] ^= 8;
    var path = NewPath("receipt-rollback.bin"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var id = Guid.NewGuid(); var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    await File.WriteAllBytesAsync(part, damaged); var receipts = Receipts(original);
    var remote = new RemoteFile("AbCd1234", key, "receipt-rollback.bin", fixture.Length);
    await using var file = new FileStream(part, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.Asynchronous);
    async Task<byte[]> Fetch(int index, Action<long> report, CancellationToken ct)
    {
        var start = (long)index * DownloadEngine.BlockSize; var end = Math.Min(start + DownloadEngine.BlockSize, fixture.Length) - 1;
        var bytes = await http.GetByteArrayAsync(new Uri(server.Uri.AbsoluteUri + $"/{start}-{end}"), ct); MegaCrypto.Transform(bytes, start, key); report(bytes.Length); return bytes;
    }
    Task Save(RepairCheckpoint? checkpoint) => AtomicFile.WriteJsonAsync(part + ".json", new ResumeState(1, remote.Identity, remote.Size,
        DownloadEngine.BlockSize, receipts.Select(p => new BlockReceipt(p.Key, p.Value)).ToList(), checkpoint));
    await ThrowsAsync<CryptographicException>(() => IntegrityRepair.VerifyAsync(file, part, remote, receipts, null, Fetch, Save, null, default));
    await file.DisposeAsync();
    Assert(receipts[0] == Receipts(original)[0] && Hash(await File.ReadAllBytesAsync(part)) == Hash(damaged), "回滚后丢失了原有的哈希基线");
    await using var fresh = new FixtureServer(encrypted);
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, fresh.Uri), path, id, 3, null, default);
    Assert(fresh.Requests.Count == 1 && Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "下次恢复未按原哈希定位本地坏块");
});
Test("事件优先级：异常响应、网络失败、暂停续传依次优先", () =>
{
    var journal = new BlockEventJournal(fixture.Length);
    journal.Record(0, BlockEventKind.Interrupted, 77);
    journal.Record(1, BlockEventKind.NetworkFailure, 123);
    journal.Record(2, BlockEventKind.InvalidResponse, 19);
    Assert(journal.RepairOrder().SequenceEqual(new[] { 2, 1, 0 }), "事件层级排序不正确");
    var saved = journal.Snapshot(); var restored = new BlockEventJournal(fixture.Length, saved);
    Assert(restored.RepairOrder().SequenceEqual(journal.RepairOrder()), "事件摘要恢复后排序丢失");
    Assert(saved.Single(h => h.Index == 1).LastByteOffset == DownloadEngine.BlockSize + 123L, "日志未绑定绝对字节位置");
    journal.Record(-1, BlockEventKind.InvalidResponse); journal.Record(999, BlockEventKind.InvalidResponse);
    Assert(journal.Snapshot().Count == 3, "越界事件影响了日志");
});
Test("同级事件按次数和最近顺序排序，并限制计数膨胀", () =>
{
    var journal = new BlockEventJournal(fixture.Length);
    journal.Record(0, BlockEventKind.Timeout); journal.Record(0, BlockEventKind.Timeout);
    journal.Record(1, BlockEventKind.Timeout);
    Assert(journal.RepairOrder().First() == 0, "未优先处理频繁异常块");
    journal.Record(1, BlockEventKind.Timeout);
    Assert(journal.RepairOrder().First() == 1, "同次数未优先处理最近异常块");
    var restored = new BlockEventJournal(fixture.Length, [new BlockHistory(2, Timeouts: int.MaxValue)]);
    restored.Record(2, BlockEventKind.Timeout);
    Assert(restored.Snapshot().Single().Timeouts == 1_000_000, "事件计数溢出");
});
AsyncTest("尾块断流重试后首次内容错误：优先修复尾块，健康前块不复核", async () =>
{
    await using var server = new FixtureServer(encrypted)
    {
        TruncateOnce = true, TruncateStart = 2L * DownloadEngine.BlockSize, TruncatedBytes = 19,
        ResponseBytes = (start, n, bytes) => { if (start == 2L * DownloadEngine.BlockSize && n == 2) bytes[0] ^= 1; return bytes; }
    };
    using var http = new HttpClient(); var path = NewPath("priority-tail.bin"); var id = Guid.NewGuid();
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    BlockHistory? logged = null;
    var progress = new InlineProgress<DownloadProgress>(p =>
    {
        if (p.Phase == "修复中" && File.Exists(part + ".json")) logged ??= JsonSerializer.Deserialize<ResumeState>(File.ReadAllText(part + ".json"))?.History?.SingleOrDefault(h => h.Index == 2);
    });
    await new DownloadEngine(http, new()).DownloadAsync(new(new("AbCd1234", key, "priority-tail.bin", fixture.Length), server.Uri), path, id, 3, progress, default);
    Assert(logged is { Truncations: >= 1, Retries: >= 1 }, "实际断流与重试没有进入结构化日志");
    Assert(server.Requests.Count(n => n == 0) == 1 && server.Requests.Count(n => n == DownloadEngine.BlockSize) == 1 && server.Requests.Count(n => n == 2L * DownloadEngine.BlockSize) == 3, "没有优先复核异常尾块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "优先修复后最终文件错误");
});
AsyncTest("优先修复高编号块后暂停恢复，不误把队列游标当文件位置", async () =>
{
    await using var server = new FixtureServer(encrypted); using var http = new HttpClient(); using var pause = new CancellationTokenSource();
    var path = NewPath("priority-resume.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "priority-resume.bin", fixture.Length);
    var damaged = Plain(fixture.Length); damaged[0] ^= 1; damaged[2 * DownloadEngine.BlockSize] ^= 1;
    var part = await PreparePartialAsync(path, id, remote, damaged, [new BlockHistory(2, Timeouts: 1, LastSequence: 1)]);
    var progress = new InlineProgress<DownloadProgress>(p =>
    {
        if (p.Phase != "修复中") return;
        var saved = JsonSerializer.Deserialize<ResumeState>(File.ReadAllText(part + ".json"));
        if (saved?.Repair?.CheckedBlocks?.Contains(2) == true && saved.Repair.RepairedBlocks > 0) pause.Cancel();
    });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, progress, pause.Token));
    var checkpoint = JsonSerializer.Deserialize<ResumeState>(await File.ReadAllTextAsync(part + ".json"))!.Repair!;
    Assert(checkpoint.PriorityPlanVersion == 1 && checkpoint.CheckedBlocks!.Contains(2) && !checkpoint.CheckedBlocks.Contains(0), "没有持久化明确的已复核块号");
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default);
    Assert(server.Requests.Count(n => n == 2L * DownloadEngine.BlockSize) == 1 && server.Requests.Count(n => n == 0) == 1 && !server.Requests.Contains(DownloadEngine.BlockSize), "恢复优先队列重复或漏检分块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "优先队列恢复后结果错误");
});
AsyncTest("异常日志可能误报：检查高风险健康块后仍回退检查真实坏块", async () =>
{
    await using var server = new FixtureServer(encrypted); using var http = new HttpClient();
    var path = NewPath("priority-fallback.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "priority-fallback.bin", fixture.Length);
    var damaged = Plain(fixture.Length); damaged[7] ^= 1;
    await PreparePartialAsync(path, id, remote, damaged, [new BlockHistory(2, ResponseAnomalies: 1, LastSequence: 1)]);
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default);
    Assert(server.Requests.Count == 2 && server.Requests.Contains(2L * DownloadEngine.BlockSize) && server.Requests.Contains(0), "异常记录被误当成完整的坏块名单");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "日志误报导致错误通过");
});
AsyncTest("兼容 v0.2 顺序检查游标：升级后跳过旧的已复核前缀", async () =>
{
    await using var server = new FixtureServer(encrypted); using var http = new HttpClient();
    var path = NewPath("priority-legacy.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "priority-legacy.bin", fixture.Length);
    var damaged = Plain(fixture.Length); damaged[DownloadEngine.BlockSize + 7] ^= 1;
    await PreparePartialAsync(path, id, remote, damaged, null, new RepairCheckpoint(NextBlock: 1));
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default);
    Assert(server.Requests.Count == 1 && server.Requests.Contains(DownloadEngine.BlockSize), "旧顺序游标迁移错误");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "旧任务升级后修复失败");
});
AsyncTest("有本地哈希差异时优先修复确定位置，不被其他异常日志抢先", async () =>
{
    await using var server = new FixtureServer(encrypted); using var http = new HttpClient();
    var original = Plain(fixture.Length); var damaged = original.ToArray(); damaged[7] ^= 1;
    var path = NewPath("priority-local.part"); Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path, damaged);
    await using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.Asynchronous);
    var journal = new BlockEventJournal(fixture.Length); journal.Record(2, BlockEventKind.Truncated);
    async Task<byte[]> Fetch(int index, Action<long> report, CancellationToken ct)
    {
        var start = (long)index * DownloadEngine.BlockSize; var end = Math.Min(start + DownloadEngine.BlockSize, fixture.Length) - 1;
        var bytes = await http.GetByteArrayAsync(new Uri(server.Uri.AbsoluteUri + $"/{start}-{end}"), ct); MegaCrypto.Transform(bytes, start, key); return bytes;
    }
    await IntegrityRepair.VerifyAsync(file, path, new("AbCd1234", key, "priority-local.part", fixture.Length), Receipts(original), null, Fetch, _ => Task.CompletedTask, null, default, journal);
    Assert(server.Requests.Count == 1 && server.Requests.Contains(0), "日志覆盖了本地哈希差异的直接证据");
});
AsyncTest("暂停与恢复事件及偏移可以持久化，不记录链接密钥", async () =>
{
    await using var server = new FixtureServer(encrypted) { DelayMilliseconds = 3 }; using var http = new HttpClient(); using var pause = new CancellationTokenSource();
    var path = NewPath("priority-pause.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "priority-pause.bin", fixture.Length);
    var part = Path.Combine(Path.GetDirectoryName(path)!, $".megamodern-{id:N}.part");
    var stop = new InlineProgress<DownloadProgress>(p => { if (p.Phase == "下载中" && p.Completed >= 65536 && p.DurableBytes == 0) pause.Cancel(); });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 1, stop, pause.Token));
    var raw = await File.ReadAllTextAsync(part + ".json"); var saved = JsonSerializer.Deserialize<ResumeState>(raw)!;
    Assert(saved.History?.Single(h => h.Index == 0) is { Interruptions: >= 1, LastByteOffset: > 0 } && !raw.Contains(key), "暂停日志、偏移或隐私边界不正确");
    BlockHistory? resumed = null;
    var record = new InlineProgress<DownloadProgress>(p => { if (p.Phase == "下载中") resumed = JsonSerializer.Deserialize<ResumeState>(File.ReadAllText(part + ".json"))?.History?.SingleOrDefault(h => h.Index == 0); });
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 1, record, default);
    Assert(resumed is { Interruptions: >= 1, Resumes: >= 1 } && Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "恢复时未沿用中断记录");
});
AsyncTest("异常退出保存的活动块恢复后作为中断与续传候选", async () =>
{
    await using var server = new FixtureServer(encrypted); using var http = new HttpClient(); using var pause = new CancellationTokenSource();
    var path = NewPath("priority-crash.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "priority-crash.bin", fixture.Length);
    var part = await PreparePartialAsync(path, id, remote, Plain(fixture.Length), null);
    await AtomicFile.WriteJsonAsync(part + ".json", new ResumeState(1, remote.Identity, remote.Size, DownloadEngine.BlockSize,
        [new(0, Receipts(Plain(fixture.Length))[0])], ActiveBlocks: [1]));
    var stop = new InlineProgress<DownloadProgress>(p => { if (p.Phase == "下载中" && p.DurableBytes >= 2L * DownloadEngine.BlockSize) pause.Cancel(); });
    await ThrowsAsync<OperationCanceledException>(() => new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 1, stop, pause.Token));
    var saved = JsonSerializer.Deserialize<ResumeState>(await File.ReadAllTextAsync(part + ".json"))!;
    Assert(saved.History!.Single(h => h.Index == 1) is { Interruptions: >= 1, Resumes: >= 1 }, "没有恢复异常退出的活动块记录");
    Assert(saved.History!.Single(h => h.Index == 0).ResumeBoundaries >= 1, "续传边界没有记录");
});
AsyncTest("已复核块重新下载后作废旧结论，仍能按日志优先复核", async () =>
{
    await using var server = new FixtureServer(encrypted) { ResponseBytes = (start, n, bytes) => { if (start == 2L * DownloadEngine.BlockSize && n == 1) bytes[0] ^= 2; return bytes; } };
    using var http = new HttpClient(); var path = NewPath("priority-invalidated.bin"); var id = Guid.NewGuid(); var remote = new RemoteFile("AbCd1234", key, "priority-invalidated.bin", fixture.Length);
    var original = Plain(fixture.Length); var damaged = original.ToArray(); damaged[2 * DownloadEngine.BlockSize] ^= 1;
    var part = await PreparePartialAsync(path, id, remote, damaged, null);
    await AtomicFile.WriteJsonAsync(part + ".json", new ResumeState(1, remote.Identity, remote.Size, DownloadEngine.BlockSize,
        Receipts(original).Select(p => new BlockReceipt(p.Key, p.Value)).ToList(),
        new RepairCheckpoint(CheckedBlocks: [2], PriorityPlanVersion: 1), [new BlockHistory(2, Truncations: 1)]));
    await new DownloadEngine(http, new()).DownloadAsync(new(remote, server.Uri), path, id, 3, null, default);
    Assert(server.Requests.Count == 2 && server.Requests.All(n => n == 2L * DownloadEngine.BlockSize), "旧的复核结论导致漏检或复核健康块");
    Assert(Hash(await File.ReadAllBytesAsync(path)) == fixture.Sha256, "重新下载后的优先复核失败");
});

QuotaPreviewTests.Register(AsyncTest, sandbox, Path.Combine(root, "..", "media-runtime", "ffmpeg.exe"), encrypted, key);
Mp4PreviewTests.Register(AsyncTest, sandbox, Path.Combine(root, "..", "media-runtime", "ffmpeg.exe"), encrypted, key);
UpdaterTests.Register(AsyncTest, sandbox);
var failures = 0; var results = new List<object>();
foreach (var test in tests)
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    try { await test.Run(); Console.WriteLine("PASS " + test.Name); results.Add(new { name = test.Name, passed = true, milliseconds = watch.ElapsedMilliseconds }); }
    catch (Exception e) { failures++; Console.WriteLine("FAIL " + test.Name + "\n" + e); results.Add(new { name = test.Name, passed = false, error = e.ToString() }); }
}
await File.WriteAllTextAsync(Path.Combine(root, "results.json"), JsonSerializer.Serialize(new { passed = tests.Count - failures, failed = failures, tests = results }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed; network scope: loopback fixtures only.");
return failures == 0 ? 0 : 1;

static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T e) { return e; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
static byte[] Plain(int length) { var bytes = new byte[length]; for (var i = 0; i < length; i++) bytes[i] = (byte)((i * 31 + (i >> 8) * 7) & 255); return bytes; }
static ConcurrentDictionary<int, string> Receipts(byte[] bytes)
{
    var result = new ConcurrentDictionary<int, string>();
    for (var offset = 0; offset < bytes.Length; offset += DownloadEngine.BlockSize)
        result[offset / DownloadEngine.BlockSize] = Convert.ToHexString(SHA256.HashData(bytes.AsSpan(offset, Math.Min(DownloadEngine.BlockSize, bytes.Length - offset))));
    return result;
}
static async Task<string> PreparePartialAsync(string destination, Guid id, RemoteFile remote, byte[] bytes,
    List<BlockHistory>? history, RepairCheckpoint? repair = null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    var part = Path.Combine(Path.GetDirectoryName(destination)!, $".megamodern-{id:N}.part");
    await File.WriteAllBytesAsync(part, bytes);
    await AtomicFile.WriteJsonAsync(part + ".json", new ResumeState(1, remote.Identity, remote.Size, DownloadEngine.BlockSize,
        Receipts(bytes).Select(p => new BlockReceipt(p.Key, p.Value)).ToList(), repair, history));
    return part;
}
static HttpResponseMessage JsonResponse(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
static string Attributes(string name, byte[] key)
{
    var bytes = Encoding.UTF8.GetBytes("MEGA" + JsonSerializer.Serialize(new { n = name }));
    Array.Resize(ref bytes, (bytes.Length + 15) / 16 * 16);
    using var aes = Aes.Create(); aes.Key = key;
    return MegaCrypto.Encode(aes.EncryptCbc(bytes, new byte[16], PaddingMode.None));
}
sealed record Oracle(string Key, string Nonce, Vector[] Vectors);
sealed record Vector(int Length, string FullKey, string MetaMac, string Sha256, string EncryptedSha256);
sealed class MockApi(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
}

sealed class FixtureServer : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly byte[] data;
    private readonly Task accept;
    private readonly ConcurrentBag<Task> connections = [];
    private int active, max, truncated;
    private readonly ConcurrentDictionary<long, int> occurrences = new();
    public int MaxConcurrency => max;
    public ConcurrentBag<long> Requests { get; } = [];
    public int DelayMilliseconds { get; init; }
    public bool TruncateOnce { get; init; }
    public int? TruncatedBytes { get; init; }
    public long TruncateStart { get; init; }
    public int Status { get; init; } = 200;
    public int? TimeLeft { get; init; }
    public Func<long, int, byte[], byte[]>? ResponseBytes { get; init; }
    public Uri Uri { get; }
    public FixtureServer(byte[] data)
    {
        this.data = data; listener.Start(); Uri = new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/blob");
        accept = AcceptAsync();
    }
    private async Task AcceptAsync()
    {
        try { while (!stop.IsCancellationRequested) { var client = await listener.AcceptTcpClientAsync(stop.Token); connections.Add(ServeAsync(client)); } }
        catch (Exception e) when (e is OperationCanceledException or SocketException) { }
    }
    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var stream = client.GetStream(); using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var first = await reader.ReadLineAsync(stop.Token); if (first is null) return;
                while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
                var range = first.Split(' ')[1].Split('/').Last().Split('-');
                var start = long.Parse(range[0]); var end = long.Parse(range[1]); Requests.Add(start);
                var occurrence = occurrences.AddOrUpdate(start, 1, (_, n) => n + 1);
                var count = (int)(end - start + 1);
                if (Status != 200) { await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {Status} Fixture\r\nContent-Length: 0\r\n" + (TimeLeft is int seconds ? $"X-MEGA-Time-Left: {seconds}\r\n" : "") + "Connection: close\r\n\r\n"), stop.Token); return; }
                var now = Interlocked.Increment(ref active);
                int observed; do { observed = max; } while (now > observed && Interlocked.CompareExchange(ref max, now, observed) != observed);
                try
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {count}\r\nConnection: close\r\n\r\n"), stop.Token);
                    var actual = TruncateOnce && start == TruncateStart && Interlocked.Exchange(ref truncated, 1) == 0 ? Math.Min(count, TruncatedBytes ?? count / 2) : count;
                    var content = ResponseBytes?.Invoke(start, occurrence, data.AsSpan((int)start, count).ToArray());
                    for (var pos = 0; pos < actual;)
                    {
                        var size = Math.Min(65536, actual - pos);
                        await stream.WriteAsync(content is null ? data.AsMemory((int)start + pos, size) : content.AsMemory(pos, size), stop.Token); pos += size;
                        if (DelayMilliseconds > 0 && pos < actual) await Task.Delay(DelayMilliseconds, stop.Token);
                    }
                }
                finally { Interlocked.Decrement(ref active); }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
        }
    }
    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync(); listener.Stop(); await accept;
        await Task.WhenAll(connections); stop.Dispose();
    }
}
