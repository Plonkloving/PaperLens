using System.Net.Http;
using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;
using PaperLens.Core.Services;
using PaperLens.Core.Services.Netdisk;

namespace PaperLens.SmokeTest;

internal static partial class Program
{
    // ------------------------------------------------------------------ 13. 网盘授权 / 客户端 / 同步

    private static async Task TestNetdiskSyncAsync(Ctx c)
    {
        Console.WriteLine("\n[13] 百度网盘授权、网盘客户端与同步回环（本机回环模拟）");
        var baseNow = new DateTime(2026, 12, 17, 8, 0, 0, DateTimeKind.Utc);
        var now = baseNow;
        var root = Path.Combine(c.Root, "netdisk-tests");
        var paths = new AppPaths(root);
        var log = new FileLog(paths.LogsDir);
        var config = new ConfigService(paths, log);
        var store = new NoteStore(paths, log);
        var results = new ResultService(paths, log);
        var notes = new NoteService(paths, results, store, log);
        var authFile = Path.Combine(root, "secure", "auth.dat");

        using var fake = new FakeBaiduCloud();
        var auth = new BaiduAuthService(authFile, log, fake.NewAuthHttp(), () => now);

        // ============================================================ A. 授权
        BaiduAuthException? noKeyErr = null;
        try { BaiduAuthService.BuildAuthorizeUrl("   "); } catch (BaiduAuthException ex) { noKeyErr = ex; }
        Check("构造授权页 URL 缺少 AppKey 时报错", noKeyErr is not null && noKeyErr.Message.Contains("缺少百度网盘 AppKey"), noKeyErr?.Message);
        var authorizeUrl = BaiduAuthService.BuildAuthorizeUrl("ak-123", "oob", "st-1");
        Check("授权页 URL 指向百度 OAuth 并正确编码参数",
            authorizeUrl.StartsWith("https://openapi.baidu.com/oauth/2.0/authorize?", StringComparison.Ordinal) &&
            authorizeUrl.Contains("response_type=code") && authorizeUrl.Contains("client_id=ak-123") &&
            authorizeUrl.Contains("redirect_uri=oob") && authorizeUrl.Contains("scope=basic%2Cnetdisk") &&
            authorizeUrl.Contains("state=st-1") && authorizeUrl.Contains("display=popup"), authorizeUrl);

        Check("授权码解析支持纯文本、完整回调 URL、引号与空输入",
            BaiduAuthService.ParseAuthorizationCode("  abc123  ") == "abc123" &&
            BaiduAuthService.ParseAuthorizationCode("https://example.com/cb?code=xyz987&state=1") == "xyz987" &&
            BaiduAuthService.ParseAuthorizationCode("\"quoted-code\"") == "quoted-code" &&
            BaiduAuthService.ParseAuthorizationCode("code=rawcode&other=1") == "rawcode" &&
            BaiduAuthService.ParseAuthorizationCode("   ") == "");

        var st0 = auth.GetStatus();
        Check("未授权状态的摘要与标记", !st0.HasAuthorization && st0.IsExpired && st0.Summary == "未授权或授权已失效，需要完成百度网盘授权登录。", st0.Summary);
        var noAuthToken = await CaptureAsync(() => auth.GetValidTokenAsync("test-key", "test-secret"));
        Check("未授权时取令牌抛出需重新授权的 BaiduAuthException",
            noAuthToken is BaiduAuthException ba0 && ba0.NeedsReauthorize && ba0.Message.Contains("尚未完成百度网盘授权登录"), noAuthToken?.Message);

        var exNoKey = await CaptureAsync(() => auth.ExchangeCodeAsync("", "test-secret", "code-1"));
        var exNoSecret = await CaptureAsync(() => auth.ExchangeCodeAsync("test-key", "", "code-1"));
        var exNoCode = await CaptureAsync(() => auth.ExchangeCodeAsync("test-key", "test-secret", "   "));
        Check("授权码换令牌的前置校验（AppKey / AppSecretKey / 授权码）",
            exNoKey is BaiduAuthException e1 && e1.Message.Contains("缺少百度网盘 AppKey") &&
            exNoSecret is BaiduAuthException e2 && e2.Message.Contains("缺少百度网盘 AppSecretKey") &&
            exNoCode is BaiduAuthException e3 && e3.Message.Contains("授权码为空"),
            $"{exNoKey?.Message}|{exNoSecret?.Message}|{exNoCode?.Message}");

        var st1 = await auth.ExchangeCodeAsync("test-key", "test-secret", "https://example.com/cb?code=code-1&state=s");
        Check("授权码换令牌成功：状态摘要与 30 天有效期",
            st1.HasAuthorization && !st1.IsExpired && st1.Summary.StartsWith("已授权（权限：basic netdisk；") &&
            st1.ExpiresAtUtc.HasValue && Math.Abs((st1.ExpiresAtUtc.Value - baseNow.AddSeconds(2592000)).TotalSeconds) < 2,
            st1.Summary);
        var authText = File.ReadAllText(authFile, Encoding.UTF8);
        var loaded1 = auth.LoadState();
        Check("授权文件以 DPAPI 密文保存且不含令牌明文",
            authText.StartsWith("dpapi:", StringComparison.Ordinal) && !authText.Contains("tok-") && !authText.Contains("ref-") &&
            loaded1 is not null && loaded1.AccessToken == fake.LastIssuedToken && loaded1.RefreshToken == "ref-1" && loaded1.Scope == "basic netdisk",
            $"len={authText.Length}, token={loaded1?.AccessToken}");

        var token1 = loaded1!.AccessToken;
        var tokenCallsBefore = fake.TokenCalls;
        now = baseNow.AddSeconds(2592000 - 100);
        var stExpiring = auth.GetStatus();
        Check("临期状态提示即将过期并在下次同步自动刷新",
            stExpiring.HasAuthorization && !stExpiring.IsExpired && stExpiring.NeedsRefresh && stExpiring.Summary.Contains("即将过期"), stExpiring.Summary);
        var token2 = await auth.GetValidTokenAsync("test-key", "test-secret");
        Check("临期时自动用 refresh_token 刷新访问令牌",
            token2 != token1 && token2 == fake.LastIssuedToken && fake.TokenCalls == tokenCallsBefore + 1,
            $"old={token1}, new={token2}, calls={fake.TokenCalls - tokenCallsBefore}");

        now = baseNow.AddDays(60);
        var stExpired = auth.GetStatus();
        Check("已过期状态提示将在同步时尝试自动刷新", stExpired.HasAuthorization && stExpired.IsExpired && stExpired.Summary.Contains("访问令牌已过期"), stExpired.Summary);
        var token3 = await auth.GetValidTokenAsync("test-key", "test-secret");
        Check("已过期时自动刷新得到新令牌", token3 != token2 && token3 == fake.LastIssuedToken, token3);

        now = baseNow;
        var token4 = await auth.GetValidTokenAsync("test-key", "test-secret", forceRefresh: true);
        Check("forceRefresh 强制刷新访问令牌", token4 != token3 && token4 == fake.LastIssuedToken, token4);

        now = baseNow.AddSeconds(2592000 - 100);
        fake.TokenFault = grant => grant == "refresh_token"
            ? FakeBaiduCloud.RawJson(500, "{\"error\":\"server_error\",\"error_description\":\"temporary\"}")
            : null;
        var fallback = await auth.GetValidTokenAsync("test-key", "test-secret");
        fake.TokenFault = null;
        Check("刷新遇到临时服务错误时回退到尚未过期的旧令牌", fallback == token4 && File.Exists(authFile), fallback);

        fake.TokenFault = grant => grant == "refresh_token"
            ? FakeBaiduCloud.RawJson(400, "{\"error\":\"invalid_grant\",\"error_description\":\"refresh token expired\"}")
            : null;
        var revoked = await CaptureAsync(() => auth.GetValidTokenAsync("test-key", "test-secret", forceRefresh: true));
        fake.TokenFault = null;
        Check("刷新令牌失效时清除授权并要求重新授权",
            revoked is BaiduAuthException re0 && re0.NeedsReauthorize && re0.Message.Contains("授权已失效") &&
            !File.Exists(authFile) && !auth.GetStatus().HasAuthorization, revoked?.Message);

        var refreshNoAuth = await CaptureAsync(() => auth.RefreshAsync("test-key", "test-secret"));
        Check("无授权时刷新令牌提示重新授权", refreshNoAuth is BaiduAuthException rna && rna.NeedsReauthorize && rna.Message.Contains("没有可用的刷新令牌"), refreshNoAuth?.Message);

        now = baseNow;
        var stAgain0 = await auth.ExchangeCodeAsync("test-key", "test-secret", "code-2");
        Check("重新授权成功并恢复受保护授权文件", stAgain0.HasAuthorization && File.Exists(authFile) && Math.Abs((stAgain0.ExpiresAtUtc!.Value - baseNow.AddSeconds(2592000)).TotalSeconds) < 2);

        // ============================================================ B. 网盘客户端
        var client = new BaiduNetdiskClient(fake.NewApiHttp(), apiBase: fake.ApiBase);
        Check("非百度域名时上传地址复用 API 基础地址", client.ApiBase == fake.ApiBase && client.UploadBase == fake.ApiBase, $"{client.ApiBase}|{client.UploadBase}");
        var token = auth.LoadState()!.AccessToken;

        var cliNoToken = await CaptureAsync(() => client.ListAllAsync("", "/x"));
        Check("客户端缺少令牌时抛出 errno=-6", cliNoToken is BaiduApiException a0 && a0.Errno == -6 && a0.NeedsReauth, cliNoToken?.Message);
        var badPath = await CaptureAsync(() => client.EnsureDirectoryAsync(token, "relative/path"));
        Check("客户端要求远端路径以 / 开头", badPath is ArgumentException && badPath.Message.Contains("远端路径必须以 / 开头"), badPath?.Message);
        var badTokenList = await CaptureAsync(() => client.ListAllAsync("not-a-valid-token", "/x"));
        Check("无效访问令牌映射为 errno=-6 且标记需刷新/重新授权",
            badTokenList is BaiduApiException a1 && a1.Errno == -6 && a1.NeedsReauth && a1.Message.Contains("百度网盘鉴权失败"), badTokenList?.Message);

        var emptyList = await client.ListAllAsync(token, "/apps/PaperLens/paperlens/v1/notes");
        Check("listall 列出空目录返回空列表", emptyList.Count == 0);

        fake.CreateDirErrno = 31061;
        var dirExists = await CaptureAsync(() => client.EnsureDirectoryAsync(token, "/apps/demo/dir"));
        fake.CreateDirErrno = null;
        Check("创建目录返回“已存在”(31061)视为成功", dirExists is null, dirExists?.Message);
        fake.CreateDirErrno = 42213;
        var dirDenied = await CaptureAsync(() => client.EnsureDirectoryAsync(token, "/apps/demo/dir"));
        fake.CreateDirErrno = null;
        Check("创建目录权限不足映射为 42213", dirDenied is BaiduApiException a2 && a2.Errno == 42213 && a2.IsPermissionDenied, dirDenied?.Message);

        var payload = Encoding.UTF8.GetBytes("{\"note\":\"roundtrip\",\"n\":1,\"text\":\"你好 PaperLens\"}");
        var remotePath = "/apps/PaperLens/paperlens/v1/notes/0123456789abcdef0123456789abcdef/01abcdefghjkmnpqrstvwxyz0.json";
        await client.UploadFileAsync(token, remotePath, payload);
        var remoteBytes = fake.GetRemote(remotePath);
        Check("分片上传（precreate / superfile2 / create）后远端内容逐字节一致",
            remoteBytes is not null && remoteBytes.SequenceEqual(payload) && fake.HasRemote(remotePath) && fake.PartCalls >= 1 && fake.CreateCalls >= 1,
            $"parts={fake.PartCalls}, creates={fake.CreateCalls}");
        var dlink = await client.GetDlinkAsync(token, remotePath);
        Check("获取远端文件 dlink 成功", !string.IsNullOrWhiteSpace(dlink));
        Check("查询不存在的远端文件返回 null", await client.GetDlinkAsync(token, "/apps/demo/none.json") is null);
        var downloaded = await client.DownloadAsync(token, remotePath);
        Check("下载远端文件字节一致（带 User-Agent=pan.baidu.com 与 access_token）", downloaded.SequenceEqual(payload));
        var tooBig = await CaptureAsync(() => client.DownloadAsync(token, remotePath, maxBytes: 8));
        Check("超过大小上限的下载被拒绝（errno=-8）", tooBig is BaiduApiException a3 && a3.Errno == -8, tooBig?.Message);
        var notFoundDl = await CaptureAsync(() => client.DownloadAsync(token, "/apps/demo/none.json"));
        Check("下载不存在的文件抛出 errno=31066", notFoundDl is BaiduApiException a4 && a4.Errno == 31066 && a4.IsNotFound, notFoundDl?.Message);

        var emptyBlocks = BaiduNetdiskClient.BuildBlockList(Array.Empty<byte>());
        var oneBlock = BaiduNetdiskClient.BuildBlockList(new byte[1024]);
        var multiBlocks = BaiduNetdiskClient.BuildBlockList(new byte[BaiduNetdiskClient.BlockSize + 10]);
        Check("分块清单：空文件为 [\"0\"]，4MB 分片 MD5 为小写 32 位",
            emptyBlocks.Count == 1 && emptyBlocks[0] == "0" &&
            oneBlock.Count == 1 && oneBlock[0] == BaiduNetdiskClient.Md5Hex(new byte[1024]) && oneBlock[0].Length == 32 && oneBlock[0] == oneBlock[0].ToLowerInvariant() &&
            multiBlocks.Count == 2 && multiBlocks[1] == BaiduNetdiskClient.Md5Hex(new byte[10]) && multiBlocks[0] != multiBlocks[1],
            $"{oneBlock.Count}/{multiBlocks.Count}");

        var delOk = await client.DeleteAsync(token, remotePath);
        var delAgain = await client.DeleteAsync(token, remotePath);
        Check("删除远端文件：首次成功，再次返回 false（31066 不存在）", delOk && !delAgain && !fake.HasRemote(remotePath), $"{delOk}/{delAgain}");

        fake.ListFault = (_, _) => FakeBaiduCloud.RawJson(200, "{\"errno\":31034,\"errmsg\":\"rate limited\"}");
        var rateLimited = await CaptureAsync(() => client.ListAllAsync(token, "/x"));
        fake.ListFault = (_, _) => FakeBaiduCloud.RawJson(200, "{\"errno\":42213,\"errmsg\":\"permission denied\"}");
        var deniedList = await CaptureAsync(() => client.ListAllAsync(token, "/x"));
        fake.ListFault = (_, _) => FakeBaiduCloud.RawJson(500, "not-json");
        var serverBad = await CaptureAsync(() => client.ListAllAsync(token, "/x"));
        fake.ListFault = null;
        Check("错误翻译：31034 限流可重试、42213 权限不足、5xx 非 JSON 视为临时错误",
            rateLimited is BaiduApiException rl && rl.Errno == 31034 && rl.IsRateLimited && rl.IsTransient &&
            deniedList is BaiduApiException pd && pd.Errno == 42213 && pd.IsPermissionDenied && !pd.IsTransient &&
            serverBad is BaiduApiException se && se.Errno == -1 && se.HttpStatus == 500 && se.IsTransient,
            $"{rateLimited?.Message}|{deniedList?.Message}|{serverBad?.Message}");

        // ============================================================ C. 同步
        void SaveSync(Action<SyncConfig> mutate)
        {
            var cfg = config.Load();
            mutate(cfg.Sync);
            config.Save(cfg);
        }

        SaveSync(s =>
        {
            s.Enabled = false;
            s.AppKey = "test-key";
            s.AppSecretKey = "test-secret";
            s.AppName = "PaperLens";
            s.ConflictPolicy = SyncConflictPolicies.KeepBoth;
            s.AutoSync = true;
            s.SyncAfterAnalysis = false;
            s.MaxRetries = 2;
            s.RedirectUri = "oob";
        });
        var retryDelays = 0;
        var sync = new SyncService(paths, config, store, auth, client, log, _ => { Interlocked.Increment(ref retryDelays); return TimeSpan.Zero; });

        Check("远端路径布局：/apps/{AppName}/paperlens/v1/{notes|tombstones}/...",
            SyncService.BuildRemoteRoot("PaperLens") == "/apps/PaperLens/paperlens/v1" &&
            SyncService.BuildRemoteRoot("  ") == "/apps/PaperLens/paperlens/v1" &&
            SyncService.BuildRemotePath("/apps/PaperLens/paperlens/v1", "abc", "rev", false) == "/apps/PaperLens/paperlens/v1/notes/abc/rev.json" &&
            SyncService.BuildRemotePath("/apps/PaperLens/paperlens/v1", "abc", "rev", true) == "/apps/PaperLens/paperlens/v1/tombstones/abc/rev.json");
        Check("冲突副本标题追加后缀且幂等、超长截断",
            SyncService.ConflictCopyTitle("标题") == "标题（冲突副本：远端版本）" &&
            SyncService.ConflictCopyTitle("标题（冲突副本：远端版本）") == "标题（冲突副本：远端版本）" &&
            SyncService.ConflictCopyTitle(new string('长', 250)).Length <= 200 &&
            SyncService.ConflictCopyTitle("   ") == "未命名笔记（冲突副本：远端版本）",
            SyncService.ConflictCopyTitle(new string('长', 250)).Length.ToString());

        var syncErrs = new List<string>();
        ConfigService.ValidateSync(new SyncConfig { Enabled = true, ConflictPolicy = "bogus", AppName = "bad name", MaxRetries = 99, RedirectUri = "ftp://x" }, syncErrs);
        Check("同步配置校验覆盖冲突策略 / AppName / 重试次数 / 回调地址 / 启用必填密钥",
            syncErrs.Any(e => e.Contains("冲突策略")) && syncErrs.Any(e => e.Contains("AppName")) && syncErrs.Any(e => e.Contains("0–10")) &&
            syncErrs.Any(e => e.Contains("RedirectUri")) && syncErrs.Any(e => e.Contains("AppKey")) && syncErrs.Any(e => e.Contains("AppSecretKey")),
            string.Join("；", syncErrs));

        // ---- C0: 未启用
        var snapDisabled = sync.GetSnapshot();
        Check("同步未启用时状态摘要为“同步未启用”",
            !snapDisabled.Enabled && snapDisabled.Summary == "同步未启用" && !snapDisabled.IsSyncing &&
            snapDisabled.ConflictPolicy == SyncConflictPolicies.KeepBoth && snapDisabled.ConflictPolicyLabel.Contains("保留双方版本"),
            snapDisabled.Summary);
        var autoSkipped = await sync.TryAutoSyncAsync();
        var syncSkipped = await sync.SyncAsync(SyncMode.Auto);
        Check("未启用时自动同步跳过、手动同步返回 Skipped",
            autoSkipped is null && !syncSkipped.Succeeded && syncSkipped.Skipped && syncSkipped.Message.Contains("同步未启用"),
            syncSkipped.Message);

        // ---- C1: 已启用但未授权（新授权文件）
        SaveSync(s => s.Enabled = true);
        var snapNever = sync.GetSnapshot();
        Check("已启用且已授权但尚无同步记录时摘要为“尚未同步”且无待同步",
            snapNever.Enabled && snapNever.HasAuthorization && snapNever.PendingCount == 0 && snapNever.Summary == "尚未同步", snapNever.Summary);

        var authNoFile = Path.Combine(root, "secure", "no-auth.dat");
        var authNo = new BaiduAuthService(authNoFile, log, fake.NewAuthHttp(), () => now);
        var syncNo = new SyncService(paths, config, store, authNo, client, log, _ => TimeSpan.Zero);
        var snapNoAuth = syncNo.GetSnapshot();
        Check("已启用但未授权时摘要提示完成授权", snapNoAuth.Enabled && !snapNoAuth.HasAuthorization && snapNoAuth.Summary == "未授权：请完成百度网盘授权", snapNoAuth.Summary);
        var rNoAuth = await syncNo.SyncAsync(SyncMode.Auto);
        Check("未授权同步返回失败结果（需重新授权）且不抛出内部异常",
            !rNoAuth.Succeeded && rNoAuth.NeedsReauthorize && rNoAuth.Failed >= 1 && rNoAuth.Message.Contains("尚未完成百度网盘授权登录"),
            rNoAuth.Message);
        var snapNoAuth2 = syncNo.GetSnapshot();
        Check("未授权同步后快照标记 NeedsReauthorize 且仍未授权", snapNoAuth2.NeedsReauthorize && !snapNoAuth2.HasAuthorization && snapNoAuth2.Summary == "未授权：请完成百度网盘授权");

        // ---- C2: 首次全量同步
        var noteA = await notes.CreateAsync(NoteKinds.Note, "同步笔记 A", "## 同步正文 A\n\n第一版", new[] { c.TxtPaper.Id }, null, new[] { "同步" });
        var noteB = await notes.CreateAsync(NoteKinds.Note, "同步笔记 B", "## 同步正文 B\n\n待同步");
        var snapPending = sync.GetSnapshot();
        Check("有待同步修订时摘要显示待同步条数", snapPending.PendingCount == 2 && snapPending.Summary == "待同步 2 条", snapPending.Summary);

        var progressEvents = new List<SyncProgress>();
        var statusEvents = new List<SyncStatusSnapshot>();
        sync.ProgressChanged += p => { lock (progressEvents) progressEvents.Add(p); };
        sync.StatusChanged += s => { lock (statusEvents) statusEvents.Add(s); };
        var reporter = new InlineProgress<SyncProgress>(p => { lock (progressEvents) progressEvents.Add(p); });

        var rootPath = SyncService.BuildRemoteRoot("PaperLens");
        var r1 = await sync.SyncAsync(SyncMode.Auto, reporter);
        var state1 = store.LoadSyncState();
        Check("首次自动同步按全量执行并上传全部待同步修订",
            r1.Succeeded && r1.IsFullSync && r1.Pushed == 2 && r1.Pulled == 0 && r1.Conflicts == 0 && r1.Failed == 0 && !r1.Canceled &&
            r1.Message == "同步完成（全量）：上传 2，下载 0，冲突 0" &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteA.NoteId, noteA.Revision, false)) &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteB.NoteId, noteB.Revision, false)),
            r1.Message);
        Check("首次全量同步后保存状态、清空待同步队列",
            state1.LastFullSyncAt.HasValue && state1.LastIncrementalAt is null && state1.LastSyncAt.HasValue &&
            state1.LastPushed == 2 && state1.LastPulled == 0 && state1.LastConflicts == 0 &&
            state1.LastResult == r1.Message && state1.LastError is null && store.CountOutbox() == 0,
            $"outbox={store.CountOutbox()}, last={state1.LastResult}");
        Check("同步进度事件覆盖准备 / 列举 / 上传 / 完成并到达 100%，状态事件有触发",
            progressEvents.Any(p => p.Phase == SyncPhase.Preparing) && progressEvents.Any(p => p.Phase == SyncPhase.Listing) &&
            progressEvents.Any(p => p.Phase == SyncPhase.Uploading) && progressEvents.Any(p => p.Phase == SyncPhase.Indexing) &&
            progressEvents[^1].Phase == SyncPhase.Done && progressEvents[^1].Percent == 100 && statusEvents.Count >= 2,
            $"progress={progressEvents.Count}, status={statusEvents.Count}");
        Check("同步结束后 IsSyncing=false 且 LastResult 为本次结果", !sync.IsSyncing && ReferenceEquals(sync.LastResult, r1));
        var snapAfter1 = sync.GetSnapshot();
        Check("同步完成后摘要显示已同步时间与最近结果",
            snapAfter1.Summary.StartsWith("已同步 ", StringComparison.Ordinal) && snapAfter1.PendingCount == 0 &&
            snapAfter1.LastPushed == 2 && snapAfter1.LastFullSyncAt.HasValue && snapAfter1.DetailedSummary == r1.Message,
            snapAfter1.Summary);

        // ---- C3: 后续增量同步（下载远端新增修订）
        var remoteNote = new NoteDocument
        {
            SchemaVersion = 1,
            NoteId = AppPaths.NewId(),
            Revision = Ulid.New(),
            Kind = NoteKinds.Note,
            Title = "来自其他设备的笔记",
            ContentMarkdown = "## 远端笔记\n\n另一台设备创建的内容",
            PaperIds = new List<string>(),
            Annotations = new List<NoteAnnotation>(),
            Tags = new List<string> { "远端" },
            CreatedAt = DateTime.Now.AddMinutes(-5),
            UpdatedAt = DateTime.Now.AddMinutes(-5),
            UpdatedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            DeviceId = "remote-device"
        };
        remoteNote.RefreshHash();
        fake.PutRemote(SyncService.BuildRemotePath(rootPath, remoteNote.NoteId, remoteNote.Revision, false),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteNote, ConfigService.JsonOpts)));
        var r2 = await sync.SyncAsync(SyncMode.Auto);
        var state2 = store.LoadSyncState();
        var remoteFetched = await notes.GetAsync(remoteNote.NoteId);
        Check("后续自动同步按增量执行：下载缺失远端修订并写入缓存与索引",
            r2.Succeeded && !r2.IsFullSync && r2.Pushed == 0 && r2.Pulled == 1 && r2.Conflicts == 0 &&
            r2.Message == "同步完成（增量）：上传 0，下载 1，冲突 0" &&
            state2.LastIncrementalAt.HasValue && state2.LastFullSyncAt == state1.LastFullSyncAt && state2.LastPulled == 1 &&
            remoteFetched is not null && remoteFetched.Title == "来自其他设备的笔记" && remoteFetched.ContentMarkdown.Contains("另一台设备创建的内容"),
            r2.Message);

        // ---- C4: 强制全量同步补传本地缺失修订
        var noteC = await notes.CreateAsync(NoteKinds.Note, "同步笔记 C", "离线期间写好的修订");
        store.RemoveOutbox(noteC.Revision); // 模拟待同步队列丢失但本地缓存仍在
        var r3 = await sync.SyncAsync(SyncMode.Full);
        Check("全量同步会把本地已缓存但远端缺失、且不在待同步队列的修订补传",
            r3.Succeeded && r3.IsFullSync && r3.Pushed == 1 && r3.Pulled == 0 && r3.Conflicts == 0 &&
            r3.Message == "同步完成（全量）：上传 1，下载 0，冲突 0" &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteC.NoteId, noteC.Revision, false)) && store.CountOutbox() == 0,
            r3.Message);

        // ---- C5: 同步中令牌失效 → 自动刷新一次后继续
        var refreshCallsBefore = fake.TokenCalls;
        var tokenBeforeRefresh = auth.LoadState()!.AccessToken;
        fake.InvalidateToken(tokenBeforeRefresh);
        var noteD = await notes.CreateAsync(NoteKinds.Note, "同步笔记 D", "令牌失效期间创建");
        var r4 = await sync.SyncAsync(SyncMode.Incremental);
        var tokenAfterRefresh = auth.LoadState()!.AccessToken;
        Check("同步中遇到令牌失效（errno=-6）自动刷新令牌一次后继续并成功",
            r4.Succeeded && !r4.NeedsReauthorize && r4.Pushed == 1 && fake.TokenCalls == refreshCallsBefore + 1 &&
            tokenAfterRefresh != tokenBeforeRefresh &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteD.NoteId, noteD.Revision, false)),
            $"msg={r4.Message}, tokenCalls={fake.TokenCalls - refreshCallsBefore}");

        // ---- C6: 限流 31034 → 退避重试
        var listBase = fake.ListCalls;
        fake.ListFault = (_, call) => call == listBase ? FakeBaiduCloud.RawJson(200, "{\"errno\":31034,\"errmsg\":\"too many requests\"}") : null;
        var delaysBefore = retryDelays;
        var noteE = await notes.CreateAsync(NoteKinds.Note, "同步笔记 E", "限流重试");
        var r5 = await sync.SyncAsync(SyncMode.Incremental);
        fake.ListFault = null;
        Check("列举遇到限流 31034 时按退避重试一次后成功",
            r5.Succeeded && r5.Pushed == 1 && retryDelays == delaysBefore + 1 &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteE.NoteId, noteE.Revision, false)),
            $"msg={r5.Message}, delays={retryDelays - delaysBefore}");

        // ---- C7: 上传失败（容量不足）保留队列并返回失败明细
        var noteF = await notes.CreateAsync(NoteKinds.Note, "同步笔记 F", "容量不足一");
        var noteG = await notes.CreateAsync(NoteKinds.Note, "同步笔记 G", "容量不足二");
        fake.PrecreateFault = path => path.Contains(noteF.NoteId, StringComparison.OrdinalIgnoreCase)
            ? FakeBaiduCloud.RawJson(200, "{\"errno\":-10,\"errmsg\":\"no space\"}")
            : null;
        var rFail = await sync.SyncAsync(SyncMode.Incremental);
        fake.PrecreateFault = null;
        var stateFail = store.LoadSyncState();
        Check("上传失败（容量不足 errno=-10）时保留待同步队列并返回失败明细",
            !rFail.Succeeded && !rFail.NeedsReauthorize && !rFail.Canceled && rFail.Pushed == 0 && rFail.Failed == 2 &&
            rFail.Message.StartsWith("上传失败（", StringComparison.Ordinal) && rFail.Message.Contains("容量不足") &&
            store.HasOutbox(noteF.Revision) && store.HasOutbox(noteG.Revision) && store.CountOutbox() == 2 &&
            stateFail.LastError == rFail.Message &&
            !fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteF.NoteId, noteF.Revision, false)),
            $"{rFail.Message}｜outbox={store.CountOutbox()}｜failed={rFail.Failed}");
        var snapFailed = sync.GetSnapshot();
        Check("上传失败后快照显示待同步数量与最近错误",
            snapFailed.PendingCount == 2 && snapFailed.Summary == "待同步 2 条" && snapFailed.DetailedSummary == rFail.Message && snapFailed.LastError == rFail.Message,
            snapFailed.Summary);
        var rRecover = await sync.SyncAsync(SyncMode.Incremental);
        Check("故障恢复后再次同步上传剩余修订", rRecover.Succeeded && rRecover.Pushed == 2 && rRecover.Failed == 0 && store.CountOutbox() == 0, rRecover.Message);

        // ---- C8: keepBoth 冲突（本地与远端分叉）
        var editA = await notes.UpdateAsync(noteA.NoteId, contentMarkdown: "## 本地修改版本\n\n离线编辑 A（keepBoth）", baseRevision: noteA.Revision);
        var remoteA2 = new NoteDocument
        {
            SchemaVersion = 1,
            NoteId = noteA.NoteId,
            Revision = Ulid.New(),
            ParentRevision = noteA.Revision,
            BaseRevision = noteA.Revision,
            Kind = NoteKinds.Note,
            Title = "同步笔记 A",
            ContentMarkdown = "## 远端修改版本\n\n另一台设备的编辑（keepBoth）",
            PaperIds = new List<string>(),
            Annotations = new List<NoteAnnotation>(),
            Tags = new List<string> { "同步", "冲突副本" },
            CreatedAt = DateTime.Now.AddMinutes(-10),
            UpdatedAt = DateTime.Now,
            UpdatedAtUtc = DateTime.UtcNow,
            DeviceId = "remote-device"
        };
        remoteA2.RefreshHash();
        fake.PutRemote(SyncService.BuildRemotePath(rootPath, noteA.NoteId, remoteA2.Revision, false),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteA2, ConfigService.JsonOpts)));
        var r6 = await sync.SyncAsync(SyncMode.Incremental);
        var state6 = store.LoadSyncState();
        var mergedA = await notes.GetAsync(noteA.NoteId);
        var copySummary = (await notes.ListAsync()).FirstOrDefault(n => n.Title == "同步笔记 A（冲突副本：远端版本）");
        var copyDoc = copySummary is null ? null : await notes.GetAsync(copySummary.NoteId);
        Check("keepBoth：远端版本另存为冲突副本、本地内容基于远端合并生成新修订并全部上传",
            r6.Succeeded && r6.Conflicts == 1 && r6.Pushed == 2 && r6.Pulled == 1 &&
            r6.Message == "同步完成（增量）：上传 2，下载 1，冲突 1" && state6.LastConflicts == 1,
            $"{r6.Message}｜pushed={r6.Pushed}, pulled={r6.Pulled}, conflicts={r6.Conflicts}");
        Check("冲突副本是独立笔记：标题带后缀、含“冲突副本”标签、正文为远端版本且已上传",
            copyDoc is not null && copyDoc.NoteId != noteA.NoteId && copyDoc.Tags.Contains("冲突副本") &&
            copyDoc.Tags.Contains("同步") && copyDoc.ContentMarkdown.Contains("远端修改版本") &&
            copyDoc.Title == "同步笔记 A（冲突副本：远端版本）" &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, copyDoc.NoteId, copyDoc.Revision, false)),
            copyDoc?.Title);
        Check("合并修订以远端最新修订为父/基线、保留本地内容并已上传，旧本地修订出队",
            mergedA is not null && mergedA.Revision != editA.Revision && mergedA.Revision != remoteA2.Revision &&
            mergedA.ParentRevision == remoteA2.Revision && mergedA.BaseRevision == remoteA2.Revision &&
            mergedA.Title == "同步笔记 A" && mergedA.ContentMarkdown.Contains("本地修改版本") &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteA.NoteId, mergedA.Revision, false)) &&
            !store.HasOutbox(editA.Revision) && store.CountOutbox() == 0,
            mergedA?.Revision);

        // ---- C9: latestWins ----
        SaveSync(s => s.ConflictPolicy = SyncConflictPolicies.LatestWins);

        // C9a: 远端更新 → 丢弃本地未上传修订
        var currentB = (await notes.GetAsync(noteB.NoteId))!;
        var editB = await notes.UpdateAsync(noteB.NoteId, contentMarkdown: "本地修改（应被远端较新版本覆盖）", baseRevision: currentB.Revision);
        var remoteB2 = new NoteDocument
        {
            SchemaVersion = 1,
            NoteId = noteB.NoteId,
            Revision = Ulid.New(),
            ParentRevision = currentB.Revision,
            BaseRevision = currentB.Revision,
            Kind = NoteKinds.Note,
            Title = "同步笔记 B",
            ContentMarkdown = "## 远端较新版本\n\n另一台设备更晚修改",
            PaperIds = new List<string>(),
            Annotations = new List<NoteAnnotation>(),
            Tags = new List<string>(),
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now.AddMinutes(10),
            UpdatedAtUtc = DateTime.UtcNow.AddMinutes(10),
            DeviceId = "remote-device"
        };
        remoteB2.RefreshHash();
        fake.PutRemote(SyncService.BuildRemotePath(rootPath, noteB.NoteId, remoteB2.Revision, false),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteB2, ConfigService.JsonOpts)));
        var r7 = await sync.SyncAsync(SyncMode.Incremental);
        var latestB = await notes.GetAsync(noteB.NoteId);
        Check("latestWins：远端修订更新时间较新时采用远端并丢弃本地未上传修订",
            r7.Succeeded && r7.Conflicts == 1 && r7.Pushed == 0 && r7.Pulled == 1 && r7.Message == "同步完成（增量）：上传 0，下载 1，冲突 1" &&
            latestB is not null && latestB.Revision == remoteB2.Revision && latestB.ContentMarkdown.Contains("远端较新版本") &&
            !store.HasOutbox(editB.Revision) && store.CountOutbox() == 0,
            $"{r7.Message}｜latest={latestB?.Revision}");

        // C9b: 本地更新 → 基于远端生成合并修订并上传
        var currentC = (await notes.GetAsync(noteC.NoteId))!;
        var editC = await notes.UpdateAsync(noteC.NoteId, contentMarkdown: "## 本地较新版本\n\n本机更晚修改", baseRevision: currentC.Revision);
        var remoteC2 = new NoteDocument
        {
            SchemaVersion = 1,
            NoteId = noteC.NoteId,
            Revision = Ulid.New(),
            ParentRevision = currentC.Revision,
            BaseRevision = currentC.Revision,
            Kind = NoteKinds.Note,
            Title = "同步笔记 C",
            ContentMarkdown = "## 远端旧版本\n\n更早的修改",
            PaperIds = new List<string>(),
            Annotations = new List<NoteAnnotation>(),
            Tags = new List<string>(),
            CreatedAt = DateTime.Now.AddHours(-2),
            UpdatedAt = DateTime.Now.AddMinutes(-30),
            UpdatedAtUtc = DateTime.UtcNow.AddMinutes(-30),
            DeviceId = "remote-device"
        };
        remoteC2.RefreshHash();
        fake.PutRemote(SyncService.BuildRemotePath(rootPath, noteC.NoteId, remoteC2.Revision, false),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteC2, ConfigService.JsonOpts)));
        var r8 = await sync.SyncAsync(SyncMode.Incremental);
        var mergedC = await notes.GetAsync(noteC.NoteId);
        Check("latestWins：本地修订更新时间较新时基于远端生成合并修订并上传",
            r8.Succeeded && r8.Conflicts == 1 && r8.Pushed == 1 && r8.Pulled == 1 && r8.Message == "同步完成（增量）：上传 1，下载 1，冲突 1" &&
            mergedC is not null && mergedC.Revision != editC.Revision && mergedC.Revision != remoteC2.Revision &&
            mergedC.ParentRevision == remoteC2.Revision && mergedC.BaseRevision == remoteC2.Revision &&
            mergedC.Title == "同步笔记 C" && mergedC.ContentMarkdown.Contains("本地较新版本") &&
            fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteC.NoteId, mergedC.Revision, false)) && store.CountOutbox() == 0,
            $"{r8.Message}｜latest={mergedC?.Revision}");

        // C9c: 内容哈希一致 → 视为已收敛，不产生冲突副本或合并修订
        var currentE = (await notes.GetAsync(noteE.NoteId))!;
        var editE = await notes.UpdateAsync(noteE.NoteId, contentMarkdown: "## 相同内容\n\n两端各自修改却完全一致", baseRevision: currentE.Revision);
        var remoteE2 = new NoteDocument
        {
            SchemaVersion = 1,
            NoteId = noteE.NoteId,
            Revision = Ulid.New(),
            ParentRevision = currentE.Revision,
            BaseRevision = currentE.Revision,
            Kind = NoteKinds.Note,
            Title = "同步笔记 E",
            ContentMarkdown = "## 相同内容\n\n两端各自修改却完全一致",
            PaperIds = new List<string>(),
            Annotations = new List<NoteAnnotation>(),
            Tags = new List<string>(),
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now.AddMinutes(1),
            UpdatedAtUtc = DateTime.UtcNow.AddMinutes(1),
            DeviceId = "remote-device"
        };
        remoteE2.RefreshHash();
        fake.PutRemote(SyncService.BuildRemotePath(rootPath, noteE.NoteId, remoteE2.Revision, false),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteE2, ConfigService.JsonOpts)));
        var r9 = await sync.SyncAsync(SyncMode.Incremental);
        var totalNotesAfter9 = (await notes.ListAsync()).Count;
        Check("本地与远端分叉但内容哈希一致时视为收敛：不生成副本、不上传合并修订",
            r9.Succeeded && r9.Conflicts == 1 && r9.Pushed == 0 && r9.Pulled == 1 && r9.Message == "同步完成（增量）：上传 0，下载 1，冲突 1" &&
            !store.HasOutbox(editE.Revision) && store.CountOutbox() == 0 && totalNotesAfter9 == 9,
            $"{r9.Message}｜notes={totalNotesAfter9}");

        // ---- C10: 删除 → 墓碑上传到 /tombstones/
        var delD = await notes.DeleteAsync(noteD.NoteId);
        var r10 = await sync.SyncAsync(SyncMode.Incremental);
        var tombPath = SyncService.BuildRemotePath(rootPath, noteD.NoteId, delD.Revision, true);
        Check("删除笔记生成墓碑修订并上传到 /tombstones/",
            r10.Succeeded && r10.Pushed == 1 && r10.Conflicts == 0 && r10.Message == "同步完成（增量）：上传 1，下载 0，冲突 0" &&
            delD.Deleted && tombPath.Contains("/tombstones/", StringComparison.Ordinal) && fake.HasRemote(tombPath) &&
            !fake.HasRemote(SyncService.BuildRemotePath(rootPath, noteD.NoteId, delD.Revision, false)) && store.CountOutbox() == 0,
            r10.Message);

        // ---- C11: 取消同步
        var noteH = await notes.CreateAsync(NoteKinds.Note, "同步笔记 H", "取消同步测试");
        fake.ListFault = (_, _) => { Thread.Sleep(600); return null; };
        using (var cts = new CancellationTokenSource())
        {
            var syncTask = sync.SyncAsync(SyncMode.Incremental, null, cts.Token);
            await Task.Delay(150);
            cts.Cancel();
            var rCancel = await syncTask;
            var stateCancel = store.LoadSyncState();
            Check("同步中取消返回取消结果、保留待同步修订并记录状态",
                rCancel.Canceled && !rCancel.Succeeded && rCancel.Message == "同步已取消。" &&
                store.HasOutbox(noteH.Revision) && store.CountOutbox() == 1 &&
                stateCancel.LastError == "同步已取消。" && sync.CurrentProgress.Phase == SyncPhase.Canceled,
                $"{rCancel.Message}｜outbox={store.CountOutbox()}｜phase={sync.CurrentProgress.Phase}");
        }
        fake.ListFault = null;
        var snapCanceled = sync.GetSnapshot();
        Check("取消后快照显示待同步 1 条且不再标记同步中",
            !snapCanceled.IsSyncing && snapCanceled.PendingCount == 1 && snapCanceled.Summary == "待同步 1 条", snapCanceled.Summary);
        var rResume = await sync.SyncAsync(SyncMode.Incremental);
        Check("取消后再次同步可继续上传剩余修订", rResume.Succeeded && rResume.Pushed == 1 && store.CountOutbox() == 0, rResume.Message);

        // ---- C12: 令牌连续失效 → 自动刷新一次后标记需重新授权（授权仍存在）
        var listBase2 = fake.ListCalls;
        var tokenBeforeReauth = auth.LoadState()!.AccessToken;
        fake.ListFault = (_, call) => call >= listBase2 && call < listBase2 + 2
            ? FakeBaiduCloud.RawJson(200, "{\"errno\":-6,\"errmsg\":\"invalid token\"}")
            : null;
        var r11 = await sync.SyncAsync(SyncMode.Incremental);
        fake.ListFault = null;
        var snapReauth = sync.GetSnapshot();
        var tokenAfterReauth = auth.LoadState()!.AccessToken;
        Check("令牌连续失效时自动刷新一次仍失败 → 返回需重新授权并标记状态",
            !r11.Succeeded && r11.NeedsReauthorize && r11.Message.Contains("百度网盘鉴权失败") &&
            tokenAfterReauth != tokenBeforeReauth && snapReauth.NeedsReauthorize && snapReauth.HasAuthorization &&
            snapReauth.Summary == "同步授权已失效，请重新授权" && snapReauth.DetailedSummary == r11.Message,
            $"{r11.Message}｜{snapReauth.Summary}");

        // ---- C13: 刷新令牌失效（invalid_grant）→ 清除授权
        var noteJ = await notes.CreateAsync(NoteKinds.Note, "同步笔记 J", "授权失效期间创建");
        var tokenBeforeRevoke = auth.LoadState()!.AccessToken;
        fake.InvalidateToken(tokenBeforeRevoke);
        fake.TokenFault = grant => grant == "refresh_token"
            ? FakeBaiduCloud.RawJson(400, "{\"error\":\"invalid_grant\",\"error_description\":\"refresh token revoked\"}")
            : null;
        var r12 = await sync.SyncAsync(SyncMode.Incremental);
        fake.TokenFault = null;
        var snapCleared = sync.GetSnapshot();
        Check("刷新令牌失效（invalid_grant）时清除授权、保留待同步数据并返回需重新授权",
            !r12.Succeeded && r12.NeedsReauthorize && r12.Message.Contains("授权已失效") &&
            !File.Exists(authFile) && auth.LoadState() is null && store.HasOutbox(noteJ.Revision) && store.CountOutbox() == 1 &&
            !snapCleared.HasAuthorization && snapCleared.NeedsReauthorize && snapCleared.Summary == "未授权：请完成百度网盘授权",
            $"{r12.Message}｜{snapCleared.Summary}");

        var stAgain1 = await auth.ExchangeCodeAsync("test-key", "test-secret", "code-again");
        Check("重新授权后恢复同步能力", stAgain1.HasAuthorization && auth.LoadState()!.AccessToken == fake.LastIssuedToken);
        var r13 = await sync.SyncAsync(SyncMode.Incremental);
        var snapResumed = sync.GetSnapshot();
        Check("重新授权后同步剩余修订成功并清除需重新授权标记",
            r13.Succeeded && r13.Pushed == 1 && store.CountOutbox() == 0 && !snapResumed.NeedsReauthorize &&
            snapResumed.Summary.StartsWith("已同步 ", StringComparison.Ordinal),
            $"{r13.Message}｜{snapResumed.Summary}");

        // ---- C14: 离线（无法连接接口）→ 退避重试后标记离线，恢复后继续
        var offlineDelays = 0;
        var deadPort = GetFreePort();
        using var offlineHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var offlineClient = new BaiduNetdiskClient(offlineHttp, apiBase: $"http://127.0.0.1:{deadPort}");
        var offlineSync = new SyncService(paths, config, store, auth, offlineClient, log, _ => { Interlocked.Increment(ref offlineDelays); return TimeSpan.Zero; });
        var noteK = await notes.CreateAsync(NoteKinds.Note, "同步笔记 K", "离线期间创建");
        var snapBeforeOffline = offlineSync.GetSnapshot();
        Check("离线前快照显示待同步条数", snapBeforeOffline.PendingCount == 1 && snapBeforeOffline.Summary == "待同步 1 条" && !snapBeforeOffline.IsOffline, snapBeforeOffline.Summary);
        var r14 = await offlineSync.SyncAsync(SyncMode.Incremental);
        var snapOffline = offlineSync.GetSnapshot();
        Check("无法连接网盘接口时按最大重试次数重试后失败并标记离线",
            !r14.Succeeded && r14.IsOffline && !r14.NeedsReauthorize && r14.Failed >= 1 && offlineDelays == 2 &&
            r14.Message.Contains("无法连接百度网盘接口") && r14.Message.Contains("检查网络或代理") &&
            store.HasOutbox(noteK.Revision) && store.CountOutbox() == 1,
            $"{r14.Message}｜delays={offlineDelays}");
        Check("离线失败后快照摘要为“离线 · 待同步 N 条”",
            snapOffline.IsOffline && !snapOffline.NeedsReauthorize && snapOffline.HasAuthorization &&
            snapOffline.PendingCount == 1 && snapOffline.Summary == "离线 · 待同步 1 条",
            snapOffline.Summary);
        var r15 = await sync.SyncAsync(SyncMode.Incremental);
        Check("网络恢复后同步成功上传离线期间创建的修订", r15.Succeeded && r15.Pushed == 1 && store.CountOutbox() == 0, r15.Message);

        // ---- C15: 自动同步开关（AutoSync / SyncAfterAnalysis）
        SaveSync(s => { s.AutoSync = false; s.SyncAfterAnalysis = false; });
        var autoOff1 = await sync.TryAutoSyncAsync();
        var autoOff2 = await sync.TryAutoSyncAsync(afterAnalysis: true);
        Check("AutoSync=false 时自动同步入口直接跳过", autoOff1 is null && autoOff2 is null);

        SaveSync(s => { s.AutoSync = true; s.SyncAfterAnalysis = false; });
        var noteL = await notes.CreateAsync(NoteKinds.Note, "同步笔记 L", "自动同步测试");
        var afterSkipped = await sync.TryAutoSyncAsync(afterAnalysis: true);
        Check("SyncAfterAnalysis=false 时分析后自动同步跳过且不消费待同步队列",
            afterSkipped is null && store.HasOutbox(noteL.Revision) && store.CountOutbox() == 1);
        var autoRun = await sync.TryAutoSyncAsync();
        Check("开启自动同步后 TryAutoSyncAsync 上传待同步修订", autoRun is not null && autoRun.Succeeded && autoRun.Pushed == 1 && store.CountOutbox() == 0, autoRun?.Message);

        SaveSync(s => s.SyncAfterAnalysis = true);
        var noteM = await notes.CreateAsync(NoteKinds.Note, "同步笔记 M", "分析后自动同步");
        var afterRun = await sync.TryAutoSyncAsync(afterAnalysis: true);
        Check("SyncAfterAnalysis=true 时分析后自动同步按需执行", afterRun is not null && afterRun.Succeeded && afterRun.Pushed == 1 && store.CountOutbox() == 0, afterRun?.Message);

        var snapFinal = sync.GetSnapshot();
        Check("最终快照：已同步且无待同步、冲突策略标签正确",
            snapFinal.Summary.StartsWith("已同步 ", StringComparison.Ordinal) && snapFinal.PendingCount == 0 &&
            snapFinal.LastConflicts == 0 && snapFinal.LastPushed == 1 && snapFinal.ConflictPolicy == SyncConflictPolicies.LatestWins &&
            snapFinal.ConflictPolicyLabel.Contains("最新修改优先") && snapFinal.AuthSummary.Contains("已授权"),
            $"{snapFinal.Summary}｜{snapFinal.ConflictPolicyLabel}");
    }
}
