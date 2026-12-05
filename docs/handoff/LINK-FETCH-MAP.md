# 取链收敛：方法级映射、行为差异与分步方案（只读分析）

- 仓库：`C:\Users\dove\Desktop\测试\review\repo`
- 提交：`79175467e33dff74c4168323a3d426450ce1a41c`（2026-12-05T13:28:15+08:00），`git status --porcelain` 0 行，工作树干净
- 性质：只读。未改仓库文件、未 build、未做任何 git 写操作
- 行号均按上述提交核对；标「未核实」的是静态读码无法确认、需要真机/运行时的结论

**读前校正（与任务描述里的近似行号不一致的三处）**

- `SaveAndGetItemsAsync` / `NoSaveGetItemsAsync` 的**定义**在 `MainWindow.Settings.cs:199` / `:151`；`MainWindow.Download.cs:1977-2043` 只是 `GetDownloadItemsAsync` 的分派调用点。
- `Download.cs:2597` 是 `OwnLinksForKindAsync` 的文档注释，`:2618` 是它内部的 `client.GetDownloadAsync`；`RefreshLinkAsyncForPending` 实际在 `MainWindow.Pending.cs:2240`。
- `QuarkProviderAdapter` 的取链在 `QuarkProviderAdapter.cs:150-195`；`:262-301` 是 `ProbeShareAsync`（探测），不是取链。

---

## 0. 先说结论

1. 台账写「四份」，按方法核对实际是**五段取链编排**：`OwnLinksAsync`、`FetchUrlsWithRetryAsync(+FetchBatchAsync)`、`NoSaveGetItemsAsync/SaveAndGetItemsAsync`、`RefreshLinkAsync(+OwnLinksForKindAsync)`、`RefreshLinkAsyncForPending`。`docs/handoff/PLAN-DETAIL.md:328` 已把口径改成「五段」。另有 `QuarkProviderAdapter` 一条**平行**路径，不在生产主链上。
2. 真正因协议不同**不能合并**的只有三件事：请求体形态（分享要 `fids_token/pwd_id/stoken`）、分享凭证过期后的重解析（换 stoken + 新 token）、换链必须使用任务自己的上下文（PanKind/PwdId/Stoken），不能用界面全局值。
3. 重试、缓存、失败归因、客户端查找是被复制了 3~5 份的**机制**，可以合并；但合并时必须保留各调用方不同的缓存开关、客户端租约与超时语义。
4. Adapter 不承担生产取链：构造点只有 `MainWindow.History.cs:450/455` 和 `PanProviderRegistry.cs:140`，主链走 `ShareClient/_client`（`PLAN-DETAIL.md:378`）。方向是**向下**：Quark 专有编排下沉 `QuarkClient`，跨四家的通用机制下沉 `Providers.Shared`，UI 只装配上下文。
5. 风险最高的不是「合并」本身，而是**顺手统一**：缓存作用域、TransitClient、45 秒 ct、借来的客户端 Dispose —— 这四条各自对应过一次真事故（见 §4）。

---

## 1. 方法级对照表

### 1.1 五段编排 + Adapter

| 实现（文件:行 + 方法） | 输入 | 输出 | 调用方 | 重试策略 | 取消令牌是否贯通 | LinkCache 参与方式 | 兜底（免转存 / 转存后再取） | 失败如何记日志 | 是否按账号作用域 |
|---|---|---|---|---|---|---|---|---|---|
| `src/GeZi/MainWindow.Download.cs:67` `OwnLinksAsync` | `IList<PanFileEntry>`（Fid/Token/Name） | `IReadOnlyList<DownloadLink>` | `FetchBatchAsync` 默认分支 `:2258`；`RefreshLinkAsyncForPending` 末级兜底 `MainWindow.Pending.cs:2371` | 本层无。夸克分支靠 `QuarkClient.GetDownloadAsync` 的 3 入口择优；provider 分支靠各 provider 内部重试 | ✗ 方法无 ct 形参，`:77`/`:82` 均不传 | 不参与。读写在调用方 `FetchUrlsWithRetryAsync` | 无。`_ownProvider == null` 时直接抛 `InvalidOperationException` `:81` | 方法内 0 行；异常上抛，由 `:2132` 记成 `"接口报错: "` 并在 `:2194-2202` 汇总 | 当前账号：全局 `_client` / `_ownProvider`。无缓存键、无 AccountTag 校验 |
| `src/GeZi/MainWindow.Download.cs:2057` `FetchUrlsWithRetryAsync`（+ `:2213 FetchBatchAsync`） | `List<LinkTarget>`、`fromShare`、`ct`、`transit` | `Dictionary<string, DownloadLink>`（fid → 链+哈希） | `MainWindow.Browse.cs:1484`（我的网盘）；`MainWindow.Settings.cs:162`（免转存）、`:283`、`:304`（转存后） | 5 轮 `[0,800,1600,3000,5000]` `:2067`；20 个/批 `:2100`；4 批并发 `:2098`、`:2104`；剩余 ≤30 逐个单请求、间隔 150ms `:2161-2168` | 部分。轮次/延迟响应 ct（`:2061/:2085/:2089/:2167`），但 `FetchBatchAsync` **无 ct 形参** `:2213`，在飞请求不可取消，`Task.WhenAll` 要等全部批次 `:2155` | 唯一完整参与点：读 `:2073-2081`，写 `:2205-2207`，经 `LinkCacheForAccount`（`MainWindow.xaml.cs:645-652`，Scope=`DirCacheAccountTag`） | 单请求兜底只针对「批量接口失败且剩余 ≤30」；不做 NoSave/转存决策 | 缓存命中数 `:2080`；重试轮 `:2088`；单请求 `:2163`；逐条原因 `:2194-2202`；批次异常写成 reason `:2129-2132` | 缓存按**当前账号指纹**；取链按路由：transit=分享那一家账号，其余按 `LinkRoutePolicy.Decide` |
| `src/GeZi/MainWindow.Settings.cs:151` `NoSaveGetItemsAsync` | `List<ShareFileItem>`、`ct` | `List<DownloadItem>` | `MainWindow.Download.cs:1999`（阿里/迅雷分享）、`:2008`（强制免转存）、`:2036`（容量降级）、`:2040`（未登录）；`Settings.cs:347`（转存失败批兜底） | 委托给 `:162` → `FetchUrlsWithRetryAsync` | 传到管线 `:162`；管线内再传不下去（同上） | 仅经 `:162` | 它本身就是免转存路径，无再兜底 | 逐文件 `"跳过（无直链）"` `:193`；整体原因由管线打 | 分享所属网盘 `_panKind`：`StoredKind=_panKind :181`，`PwdId/_stoken/_panKind/AccountKey` 写进任务 `:183-185` |
| `src/GeZi/MainWindow.Settings.cs:199` `SaveAndGetItemsAsync` | 同上 | 同上 | `MainWindow.Download.cs:2023`（已登录且非阿里/迅雷） | 转存 50 个/批 `:224`；取链委托 `:283`、`:304` | ct 到转存 `:233`（`SaveShareAsync` 自身无 ct，仅轮询 `QuarkClient.cs:901` 有）与取链 `:283` | 经 `:283`/`:304`，缓存的是**转存后的新 fid** | ① `TransitClient==null` → NoSave `:210-211`；② 容量不足抛 `CapacityDowngradeException` `:239-244`，调用方转 NoSave `Download.cs:2029-2037`；③ 其它失败批收集后逐批 NoSave `:332-365`；④ 取链 0 结果 → `ListDir` 校验后重取 `:285-305` | `"转存失败: "` `:250`；逐条 `"无直链"` `:325`；`"转存失败，已改走免转存"` `:363`；兜底再失败 `:360` | 分享账号：`TransitClient`（`MainWindow.xaml.cs:226-242`）；任务记 `_panKind :321`、`AccountKey :322` |
| `src/GeZi/MainWindow.Download.cs:2415` `RefreshLinkAsync`（+ `:2601 OwnLinksForKindAsync`） | `DownloadItem`、`ct` | `string`（单条 URL） | `LinkRefresher`：`:1150`、`:1878`；多直链 `ResolveAlternateUrlsAsync :2345` | 本层无。夸克分享经 `GetShareLinkWithReResolveAsync` 做一次「重解析后再取」`:3003-3026` | 部分。provider 分享 `:2466`、重解析 `:2512` 有 ct；自有分支 `:2525` → `OwnLinksForKindAsync :2618` **不传 ct** | 先 `Invalidate(item.Fid)` `:2441`（绕过命中，避免回喂坏链）；成功后 `Put :2475` / `Put :2514` / `PutLink :2546` | provider 分享由 provider 自行转存，`StoredId` 登记 `:2474`；自有按任务 kind 走 client/provider `:2517-2526`；无 NoSave 回退 | 账号不一致提示 `:2435`；失败 `:2481`（**用的是 `_panKind`，不是 `item.PanKind`**）、`:2498-2500`、`:2611`、`:2624` | 按 `item.PanKind` 选客户端（`ClientForKind`）；缓存写入按**当前**账号作用域（`LinkCacheForAccount`），不是任务账号 |
| `src/GeZi/MainWindow.Pending.cs:2240` `RefreshLinkAsyncForPending` | `DownloadJob`（`job.Pending`）、`ct` | `string` | `job.LinkRefresher = ct => RefreshLinkAsyncForPending(captured, ct)` `:1983` | **无**。一次失败即 `null`，不重试 | 部分。`EnsureLiveQuarkClientAsync` `:2350` 与重解析 `:2293` 有 ct；`GetDownloadAsync` `:2328`、`:2356` **不传** | **完全不参与**：全方法无 Get/Put/Invalidate | 三级：全局活客户端（Kind 匹配）`:2322-2338` → `EnsureLiveQuarkClientAsync` `:2350-2368` → `OwnLinksAsync` `:2371`；分享走重解析 | `:2336`、`:2486`、`:2643`、`:2674`；**外层 `catch { return null; }` `:2374` 连 `OperationCanceledException` 一起吞掉** | 任务 kind；QuarkOwn 只校验 `live.Kind == kind2 :2324`，**不校验 `p.AccountTag`**（续传入队那条路是校验的，`:1826`） |
| `src/GeZi.Providers/Quark/QuarkProviderAdapter.cs:150-195`（平行路径，不计入五段） | `PanShareRef` + `IList<PanFileEntry>` / `IList<PanFileEntry>` | `IReadOnlyList<DownloadLink>` | `History.cs:450/455`（失效探测）；`PanProviderRegistry.cs:140`（`Create(Quark)`）。生产取链主链不经过 | 仅 client 内部：3 入口择优 + 传输层 3 次 | ✗ 有 `cancel` 形参但**从不传**：`:171`（`GetShareDownloadAsync` 本身也无 ct）、`:190` | 无 | 无 | 不记日志；以 `QuarkApiException` 上抛，文案在 `:126`、`:161` | 单客户端 Cookie（`_client.CookieStr`）；无缓存、无账号切换 |

### 1.2 被上面调用到的原子方法

| 方法 | 输入 | 输出 | 重试语义 | 取消令牌 | 登录要求 / 备注 |
|---|---|---|---|---|---|
| `QuarkClient.GetStokenAsync` `QuarkClient.cs:678` | `pwdId`, `passcode` | `string stoken` | 走 `RequestAsync`：传输层最多 3 次（408/429/5xx），401/412 再鉴权重试 1 次 | **无 ct 形参** | 无 `RequireLogin`，匿名可调（游客分享探测依赖这一点） |
| `QuarkClient.ShareDetailAsync` `:687` | `pwdId`, `stoken`, `pdirFid` | `List<QuarkFileEntry>` | 同上；1..200 页、每页 50 | **无 ct** | 无 `RequireLogin` |
| `QuarkClient.ShareDetailPageAsync` `:738` | 同上 + `page` | `DirPage` | 同上 | **无 ct** | 无 `RequireLogin`；`FindShareEntryAsync` 用它逐页找 |
| `QuarkClient.GetDownloadAsync` `:1010` | `fids`, `collectAll`, `ct` | `List<DownloadLink>` | 3 个入口（PC/网页/移动）`：1018-1026`；入口 1 质量达标且 `FreshEnough` 才提前收工 `:1055`；每入口内部再 3 次传输重试 → 常规最坏 9 次请求（不含 401/412 鉴权重试） | ct 贯通到 `RequestAsync` `:1039` | `RequireLogin("获取自有文件直链")` `:1015` |
| `QuarkClient.GetDownloadCollectAllAsync` `:1076` | 同上 | 合并多 host 的 `List<DownloadLink>` | 3 入口全跑，不提前收工 | ct 贯通 `:1095` | 生产 UI 未调用；`H2Bench.cs:185` 用 `collectAll:true`（未核实其他入口） |
| `QuarkClient.GetShareDownloadAsync` `:1116` | `fids`, `tokens`, `pwdId`, `stoken` | `List<DownloadLink>` | 3 入口 `:1119-1124`，同样的打分/FreshEnough `:1148` | **无 ct**（`RequestAsync` 用默认 None `:1135-1137`） | **无 `RequireLogin`**，游客可用；请求体带 `fids_token/pwd_id/stoken` `:1137` |
| `QuarkSession.SendWithRetryAsync` `QuarkSession.cs:502` | 请求工厂、`maxAttempts=3`、ct、`onRetry` | `HttpResponseMessage` | 每次尝试前节流 `:510`；408/429/5xx 退避重试 `:520`；退避 `600ms * 2.2^attempt` ±40%，封顶 15s `:624-630` | 贯通：`:509`、`:527`、`:545` | 会话 `HttpClient.Timeout = InfiniteTimeSpan` `:133`，所以调用方 ct 是唯一的总预算 |
| `QuarkSession.SendWithRetryAsync<T>` `:565` | 发送委托、`statusOf`、ct | `T` | 语义同上；状态码 ≤0（桥接超时/握手失败）也算可重试 `:579` | 贯通 `:572`、`:584`、`:598` | UC 的 OpenSSL 桥走这条（`QuarkClient.cs:263-267`） |
| `QuarkClient.RequestAsync` `:188` | method/url/query/body/timeout/ct | `object` | 在传输重试之上再加 401/412 一次：等 2-4 秒、`RefreshPuusAsync`、`QuickValidateAsync`，仍无效才抛 `:200-224` | 有 ct 形参并传给 `RequestCoreAsync` `:198` | 这是「登录态失效」判定的唯一入口 |

### 1.3 调用链（现状）

```
[分享入队] OnParse/下载按钮
  └─ GetDownloadItemsAsync (Download.cs:1977)
       ├─ 阿里/迅雷 或 forceNoSave 或 未登录
       │    └─ NoSaveGetItemsAsync (Settings.cs:151)
       │         └─ FetchUrlsWithRetryAsync(..., fromShare:true) (Download.cs:2057)
       │              └─ FetchBatchAsync (Download.cs:2213)
       │                   ├─ Transit   → TransitClient.GetDownloadAsync        (:2231)
       │                   ├─ Provider  → FetchOtherPanLinksAsync → IPanProvider (:2236)
       │                   ├─ QuarkShare→ ShareClient.GetShareDownloadAsync     (:2239)
       │                   └─ default   → OwnLinksAsync                        (:2258)
       └─ 已登录
            └─ SaveAndGetItemsAsync (Settings.cs:199)
                 ├─ TransitClient.SaveShareAndGetFidsAsync (:233)
                 ├─ FetchUrlsWithRetryAsync(transit:true)  (:283/:304)
                 └─ 失败批 → NoSaveGetItemsAsync (:347)

[我的网盘入队]
  └─ DriveGetItemsAsync (Browse.cs:1473) → FetchUrlsWithRetryAsync(fromShare:false) (:1484)

[下载中换链]
  └─ FusionDownloader → job.LinkRefresher
       ├─ 手动任务: RefreshLinkAsync (Download.cs:2415)
       │    ├─ item.FromShare && 阿里/迅雷 → ProviderForKind → GetShareDownloadLinksAsync (:2466)
       │    ├─ item.FromShare            → GetShareLinkWithReResolveAsync (:2503)
       │    │     └─ TryShareDownloadAsync → GetShareDownloadAsync (Download.cs:3036)
       │    │     └─ TryReResolveShareTokenAsync (Misc.cs:413)
       │    │           └─ GetStokenAsync + FindShareEntryAsync (Browse.cs:2066)
       │    │                 └─ ShareDetailPageAsync
       │    └─ 自有 → OwnLinksForKindAsync (:2601) → client/provider
       └─ 续传任务: RefreshLinkAsyncForPending (Pending.cs:2240)
            ├─ live _client (Kind 匹配) → GetDownloadAsync (:2328)
            ├─ EnsureLiveQuarkClientAsync → GetDownloadAsync (:2356)
            ├─ 分享 → GetShareLinkWithReResolveAsync (:2286, 用的是全局 ShareClient)
            └─ 兜底 → OwnLinksAsync (:2371)

[重启后续传]
  └─ ResumePendingBatchAsync (Pending.cs:1551)
       └─ ResumeRoutePolicy.Decide (:1663)
            ├─ ProviderShare → FetchShareLinkForPendingAsync (:1722)
            ├─ ProviderOwn   → FetchOwnLinkForPendingAsync (:1756)
            ├─ QuarkShare    → GetShareLinkWithReResolveAsync (:1796)
            └─ QuarkOwn      → client.GetDownloadAsync(..., linkCts.Token) (:1860)
```

---

## 2. 行为差异清单

### 2.1 必须保留（合并时逐条对照）

| 编号 | 差异 | 证据 | 合并掉会怎样 |
|---|---|---|---|
| M1 | 分享取链的请求体带 `fids_token/pwd_id/stoken`，自有取链只带 `fids` | `QuarkClient.cs:1137` vs `:1039` | 把两者合成一个「只收 fids」的方法 → 夸克分享返回参数错误/分享文件不存在；与「阿里分享报分享 ID 为空」同属「少传分享维度参数」的事故 |
| M2 | 分享入口**不能**加 `RequireLogin` | `GetDownloadAsync` 有 `RequireLogin` `:1015`；`GetStokenAsync`/`ShareDetailAsync`/`GetShareDownloadAsync` 都没有（`:678`、`:687`、`:1116`） | 合并成一个统一入口时顺手加登录门 → 未登录用户下公开分享全失败（游客免转存是产品能力） |
| M3 | 分享凭证过期要「重解析 stoken + 新 token 再取」，自有取链没有这一步 | `Download.cs:2994-3027`；`Pending.cs:2286-2293`、`:1796-1806` | 合并成「一次取链」→ 分享任务几小时后必然失败，用户只能手动重新解析（这正是 `GetShareLinkWithReResolveAsync` 注释 `:2978-2981` 记载的老问题） |
| M4 | 自有取链的缓存必须按**当前账号指纹**作用域 | `LinkCache.Scope` `LinkCache.cs:79-90`；命中校验 `:115-120`；`LinkCacheForAccount` `MainWindow.xaml.cs:645-652`；自检 `linkcache.miss_other_scope` `Program.cs:5844-5856` | 缓存 key 只有 fid，去掉作用域后换号/删号会命中旧账号签的链 → CDN 401/403，极端情况取到别人名下同名文件 |
| M5 | 路由是五态，不是布尔 | `LinkRoutePolicy.Decide` `LinkRoutePolicy.cs:126-139`；`transit` 优先 `:131`；`ShareMode` 与 `fromShare` 是两条轴 `:117-125`；自检 `route.*` `Program.cs:5617-5640` | 压成「分享/自有」两态 → 解析完分享再切回「我的网盘」时仍走分享路由，拿旧 `_pwdId/_stoken` 取链（自检 `route.share_mode_off_is_quark_share` 就是钉这个） |
| M6 | 转存后的 fid 属于**分享那一家**账号，必须用 `TransitClient` | `Settings.cs:280-283`；`TransitClient` 判据 `MainWindow.xaml.cs:226-242`；自检 `route.transit_wins` `Program.cs:5617-5620` | 用 `_client` → 「登录迅雷、下 UC 分享」时拿错 Cookie，401/403（`xaml.cs:219-224` 记载的真实事故） |
| M7 | 换链/续传必须用**任务自己的** PanKind/PwdId/Stoken，不能读界面全局值 | `Download.cs:2420-2426`、`:2492-2495`；`Pending.cs:1846-1856`、`:2284-2285` | 用户在任务运行期间解析了另一个分享/切了网盘 → 拿别人的凭证取自己的文件；轻则失败，重则取到另一个账号里的同名文件（`Download.cs:2424-2425` 原话） |
| M8 | 续传 QuarkOwn 必须优先全局活客户端；借来的实例**绝不 Dispose** | `Pending.cs:2322-2338`；`:2346-2367`；`IsBorrowedQuarkClient` `:1493-1501` | 用配置快照新建客户端 → `__puus` 约 3 小时过期，CDN 403；无条件 Dispose 借来的实例 → 全局会话失效，用户必须重新登录（`:2346-2349` 记载的上一轮回归） |
| M9 | 续传那条路有 45 秒单条预算，且必须传到请求层 | `Pending.cs:1650`（CTS）、`:1858-1861`（传进 `GetDownloadAsync`）；`QuarkClient.cs:342-343`（与 30 秒单请求超时合流）；`QuarkSession.cs:133` | 合并进一个不带 ct 的 fetcher → 单条任务最坏 3 入口 × 3 重试 × 30 秒，界面一直「正在续传」（`PLAN-DETAIL.md:301` 记载已修过一次） |
| M10 | 换链必须先 `Invalidate` 再取，不能命中缓存 | `Download.cs:2437-2441`；`LinkCache.Invalidate` `LinkCache.cs:197-203` | 下载器是因为旧链失败才来刷新；命中缓存会把同一条坏链喂回去 → 死循环 + 反复打取链接口（23018 风控） |
| M11 | 转存产生的副本 id 必须立刻登记，且按**任务网盘**记录 | `Settings.cs:257-262`（先登记再 await）；`Download.cs:2473-2475`、`:2538-2545`（`storedKind` 取 item） | 漏登记 → 网盘里留下孤儿中转文件；记错网盘 → 终态清理找错客户端删不掉，永久残留（`Settings.cs:257-262` 记载的「孤儿中转文件」坑） |
| M12 | 容量不足必须抛专用异常，由调用方降级免转存 | `Settings.cs:239-244`；`Download.cs:2029-2037` | 当成普通失败 continue → 容量满时每批都白试，整批任务失败；用户明明可以免转存下载 |
| M13 | 阿里/迅雷是「逐文件并发 fanout」，夸克是「一次请求多 fid」 | `LinkFetchFanout.cs:49-61`（4 路、失败隔离、按输入顺序）；`LEDGER.md:320-321` | 强行统一成批量接口 → 阿里/迅雷一个坏文件整批作废（`LEDGER.md:227` 记载的旧缺陷） |

### 2.2 重复、可合并（给下一步的靶子）

| 编号 | 重复内容 | 具体代码块 | 合并方式 |
|---|---|---|---|
| D1 | 路由 if 链 / switch 各写一遍 | `Download.cs:72-84`（OwnLinks）<br>`Download.cs:2219-2261`（FetchBatch）<br>`Download.cs:2444-2526`（RefreshLink）<br>`Pending.cs:2265-2294`、`:2318-2372`（RefreshForPending）<br>`Pending.cs:1663-1885`（续传入队） | 判据已经统一到 `LinkRoutePolicy`，剩下的「按路由取哪个 client / 调哪个方法」应收进一个 gateway；UI 只保留「构造上下文 + 失败文案」 |
| D2 | 客户端查找 5 套 | `Download.cs:2555-2563`（ClientForKind）<br>`Download.cs:2568-2576`（ProviderForKind）<br>`Pending.cs:2322-2368`（live / byKind）<br>`Pending.cs:2640`（CreateProviderFor）<br>`Pending.cs:1826-1843`（按账号建临时 client） | 抽 `IQuarkClientLease`（TryGetLive / EnsureLive / IsBorrowed），UI 实现凭证与缓存来源；刷新路径只描述「要哪家、哪个账号」 |
| D3 | Fid/Token 投影 9 处 | `Download.cs:74-76`、`:2228-2231`、`:2240-2242`、`:2615-2618`<br>`Adapter.cs:163-169`、`:186-190`<br>`Pending.cs:2296-2299`、`:2461-2464`、`:2652-2655` | `LinkTarget.FidsOf(batch)` / `TokensOf(batch)` 两个纯函数（可断言顺序与空 token） |
| D4 | 「取第一条非空 URL」+ 哈希/Size/StoredId 传递 6~7 处 | `Download.cs:2530-2547`<br>`Pending.cs:1862-1864`、`:2330-2332`、`:2358`、`:2372`<br>`Pending.cs:2658-2670` | `LinkPick.FirstUsable(IEnumerable<DownloadLink>)`；注意其中两处（`RefreshForPending`）只取 URL、**故意**不写哈希/Size，合并时用重载或参数保留差异 |
| D5 | 同一失败原因至少 6 种说法 | `Download.cs:2132`（接口报错）、`:2144`（接口未返回 download_url）、`:2179`（单个请求仍未返回）、`:2185`（单个请求报错）<br>`Settings.cs:193`（跳过（无直链））、`:325`（无直链）<br>`Pending.cs:2477`（服务端没返回直链）、`:2665`（同）、`:1918`（没重新取到直链） | 归因收进 `LinkFetchResult.Failures`（每 fid 一条 + 阶段枚举），文案在 UI 出口按阶段渲染；`PLAN-DETAIL.md:307` 要求「三套文案」收口 |
| D6 | 缓存访问分散且有一处缺失 | `Download.cs:2073-2081/2205-2207`（管线）<br>`Download.cs:2441/2475/2514/2546`（换链）<br>`Pending.cs:2240-2375`（**完全没有**） | 缓存读写收进 pipeline 的 `cacheGet/cachePut` 委托；刷新路径显式传 `invalidateFirst:true`；续传路径显式传 `useCache:false`（保留现状，不偷偷加缓存） |
| D7 | 重试参数两套值（不是重复，是两层） | `Download.cs:2067`（编排层 5 轮）<br>`QuarkSession.cs:507`、`:570`（传输层 3 次）<br>`QuarkClient.cs:1018-1026`（3 入口） | **不要合并**。三层各自解决不同问题；只把编排层参数抽成 `LinkFetchOptions`，传输层保持 |
| D8 | 缓存命中/轮次/逐条原因的日志只有一处 | `Download.cs:2080`、`:2088`、`:2163`、`:2194-2202` | 随 pipeline 一起搬，文本与顺序逐字保留（这是用户排障入口） |

### 2.3 已存在的分叉（登记，不在本轮「不改行为」的步骤里改）

| 编号 | 现象 | 证据 | 说明 |
|---|---|---|---|
| F1 | 换链失败日志用 `_panKind` 而不是 `item.PanKind` | `Download.cs:2481` | 只有文案错（报错网盘名），不影响请求；修它属于行为变化，需单独提交 |
| F2 | 续传换链的 QuarkShare 用全局 `ShareClient`，不是任务自己的 client | `Pending.cs:2287` vs `Download.cs:2495`（手动路径已改） | 用户解析新分享后 `_shareClient` 可能被替换；与 M7 同源，但这一处**尚未**修 |
| F3 | 续传换链的 QuarkOwn 不校验 `AccountTag`、不按账号建 client | `Pending.cs:2318-2338` vs `:1826`（入队路径有） | 同网盘多账号时可能用当前账号取旧账号的 fid |
| F4 | 分享批量取链读全局 `_pwdId/_stoken` | `Download.cs:2238-2242`；对比 `Settings.cs:158-160` 只快照 shareDir/passcode/startFid，`_pwdId/_stoken` 到 `:183` 才读 | 取链期间用户切分享，可能混用新旧分享；合并时 gateway 应显式收 `pwdId/stoken`，但**本步仍传全局值**以保行为 |
| F5 | 续传换链不碰缓存 | `Pending.cs:2240-2375` 无 `LinkCacheForAccount` | 每次自愈都打网络；是否加缓存是策略决定，不能顺手加 |
| F6 | 续传换链外层 `catch` 吞取消 | `Pending.cs:2374` | 与 45 秒预算的观测（`:1991-1999`）矛盾；取消被当成「取不到链」返回 null |
| F7 | 换链写缓存用当前账号作用域，不是任务账号 | `Download.cs:2546` + `xaml.cs:649` | 跨账号任务刷新时缓存归属不精确；实际是否出问题 **未核实** |

---

## 3. 收敛步骤（每步：单独编译 / 单独提交 / 外部行为不变）

### 总原则

- 顺序不能反：先搬**Quark 专有编排**（S1），再搬**通用机制**（S2/S3），最后才合并**调用方**（S4）和**Adapter**（S5）。
- 每一步只做「移动 + 等价改写」，不修 F1-F7、不改 UI 线程模型、不换日志出口。
- 编译门禁按 `AGENTS.md:44-50`：必须 PowerShell，不能 bash；改引用/移类型用 `-t:Rebuild`，验收 0 警告 0 错误；再跑 `tests\GeZi.SelfTest\bin\Release\net48\GeZi.SelfTest.exe`，末行 `SELFTEST_OK`。CI 的 `disk.c_detected` 红是既有问题（`AGENTS.md:80`），不作为本机门禁。

---

### S1：把「分享凭证过期 → 重解析」下沉到 `QuarkClient`

**改哪些文件**

- `src/GeZi.Providers/Quark/QuarkClient.cs`
  - 新增 `public async Task<ShareLinkResolution> ResolveShareLinkAsync(string fid, string token, string pwdId, string stoken, string passcode, string startFid, string shareRelDir, Action<string,string> onReResolved, Action<string> note, CancellationToken ct)`；`onReResolved` 在「重解析成功、第二次取链之前」调用，与现状 `Download.cs:3019-3020` 的时机一致。
  - 新增 private `FindShareEntryAsync(...)`（从 `MainWindow.Browse.cs:2066-2083` 原样搬入，改用 `ShareDetailPageAsync`）；
  - 新增结果类 `ShareLinkResolution { string Url; string Stoken; string Token; bool ReResolved; }`；首取失败/重解析失败由 `note` 在**原位置**打出（保持日志顺序），UI 不重排；
  - 给 `GetStokenAsync :678`、`ShareDetailAsync :687`、`ShareDetailPageAsync :738`、`GetShareDownloadAsync :1116` 加**可选** `CancellationToken cancel = default` 形参，内部传给 `RequestAsync`。现有调用点**一律不改实参**（仍不传）→ 行为零变化；新形参只供 S5 与后续步骤使用。
- `src/GeZi/MainWindow.Download.cs:2994-3049`
  - `GetShareLinkWithReResolveAsync` 保留原签名（3 个调用点：`:2503`、`Pending.cs:1796`、`:2286`），方法体变成「调 client + 打剩下两句日志（失败总结/重解析成功）+ 触发 `onReResolved`」；`TryShareDownloadAsync` 删除。
- `src/GeZi/MainWindow.Misc.cs:413-459`
  - `TryReResolveShareTokenAsync` 删除（唯一调用点 `Download.cs:3011`）。
- `src/GeZi/MainWindow.Browse.cs:2066-2083`
  - `FindShareEntryAsync` 删除（唯一调用点 `Misc.cs:436/447`）。
- 新增 `src/GeZi.Core/Support/ShareRelPath.cs`
  - `public static string[] Segments(string shareRelDir)`：严格复刻 `Misc.cs:428-435` 的 `Replace('/','\\').Trim('\\')` + `Split('\\')` + 跳过空段（**不 trim 空格**）。
- `tests/GeZi.SelfTest/Program.cs`
  - 新增 `shareresolve.path_split` 断言。

**调用链变化**

- 前：`MainWindow.GetShareLinkWithReResolveAsync` → `TryShareDownloadAsync` → `client.GetShareDownloadAsync`；失败 → `TryReResolveShareTokenAsync` → `client.GetStokenAsync` + `FindShareEntryAsync` → `client.ShareDetailPageAsync`；再 `TryShareDownloadAsync`。
- 后：`MainWindow.GetShareLinkWithReResolveAsync` → `client.ResolveShareLinkAsync(..., onReResolved, note: LogDetail, ct)`（内部顺序完全相同）→ 返回结果；client 用 `note` 在原位置打「获取分享直链失败」「自动重新解析分享失败」，并在重解析成功后、第二次取链前调用 `onReResolved`；UI 收尾与现状逐条对应：`Url!=null && !ReResolved` → 直接返回；`Url!=null && ReResolved` → 打「分享凭证已过期…」并返回；`Url==null && !ReResolved` → 打「分享直链获取失败…」并返回 null；`Url==null && ReResolved` → 静默返回 null（回调已发生）。
- 网络请求次数、顺序、参数、失败返回 null 的语义全部不变。

**为什么行为不变**

- 只是把 2 个私有辅助方法（`TryShareDownloadAsync`、`TryReResolveShareTokenAsync`）与 `FindShareEntryAsync` 的逻辑搬进 `QuarkClient`（Providers→Core，`PathUtil` 在 Core，可引用；`csproj:20`）；`GetShareLinkWithReResolveAsync` 保留为 UI 包装。
- 日志出口仍是 UI 的 `LogDetail`（通过 `note` 委托），分级/前缀/线程不变；只是两句文本常量随逻辑搬进 `QuarkClient`。`QuarkSession.DiagSink` 不被使用，避免变成 `"[网络] 夸克 …"` 前缀（`xaml.cs:955-958`）。
- 新增 ct 形参默认 `None`，所有既有调用点行为不变。S1 的 `ResolveShareLinkAsync` 也只保留原来的段间 `ThrowIfCancellationRequested`（`Download.cs:3007`、`Misc.cs:433`），**不**把 ct 传进单页/单请求 —— 取消时延与现状一致。
- `ShareLinkResolution.ReResolved` 只表示「重解析成功、拿到了新 stoken/token」；第二次取链是否成功看 `Url`。这个区分对应现状：重解析成功但取链失败时**不**打那句「也没有成功」，而是静默返回 null。
- `FindShareEntryAsync` 的 200 页上限、谓词匹配、`ShareDetailPageAsync` 分页顺序逐字保留（`Browse.cs:2070-2082`）。

**自证**

1. 编译 0 警告 0 错误（`-t:Rebuild`）。
2. 四条日志文本各只出现一处且逐字一致：`"获取分享直链失败: "`（搬入 client 的 `note` 调用处）、`"自动重新解析分享失败: "`（同）、`"分享直链获取失败，自动重新解析分享也没有成功"`、`"分享凭证已过期，已自动重新解析分享并拿到新直链。"`（后两条仍在 UI；原位置 `Download.cs:3015/3025/3046`、`Misc.cs:456`）。
3. 新断言 `shareresolve.path_split`：`null/""/"//"→空`；`"a/b"→["a","b"]`；`"a\\b\\"→["a","b"]`；`" a "` 保留空格（钉住「只 trim 反斜杠」这个现状）。
4. `git diff --stat` 只应出现 3 个搬出文件（Download/Misc/Browse）+ QuarkClient + 1 个新纯函数 + 自检；无逻辑新增。
5. 现有自检全过（尤其 `route.*`、`linkcache.*` 不受影响）。

**回滚点**：单提交；回滚只需恢复 3 个被删的私有方法（`TryShareDownloadAsync` / `TryReResolveShareTokenAsync` / `FindShareEntryAsync`）+ 1 个包装方法体、删除 client 新方法。

---

### S2：把「缓存 + 5 轮重试 + 单请求兜底 + 逐条归因」抽成 `LinkFetchPipeline`

**改哪些文件**

- 新增 `GeZi.Providers/Shared/LinkFetchPipeline.cs`（S2 待建）
  - `LinkFetchOptions { int[] Delays = {0,800,1600,3000,5000}; int BatchSize = 20; int Concurrency = 4; int SingleRetryMax = 30; int SingleRetryDelayMs = 150; }`
  - `LinkFetchResult { Dictionary<string,DownloadLink> Links; Dictionary<string,string> Failures; int Cached; }`
  - `RunAsync(IList<LinkTarget> targets, Func<IReadOnlyList<LinkTarget>, CancellationToken, Task<List<DownloadLink>>> fetch, Func<string,DownloadLink> cacheGet, Action<DownloadLink> cachePut, Action<string> detail, Action<string> log, LinkFetchOptions options, CancellationToken ct)`
- 把 `MainWindow.xaml.cs:1702-1707` 的私有 `LinkTarget` 移到 Core 的新文件 `GeZi.Core/Models/LinkTarget.cs`（S2 待建；字段 Fid/Token/Name 不变），删掉嵌套类。
- `src/GeZi/MainWindow.Download.cs:2057-2210`
  - `FetchUrlsWithRetryAsync` 变成约 20 行装配：构造 options、传 `FetchBatchAsync` 作为 fetcher、传 `LinkCacheForAccount.GetLink/PutLink`、传 `LogDetail/Log`。
- `tests/GeZi.SelfTest/Program.cs`
  - 新增 `linkfetch.*` 断言（用假 fetcher，不需网络）。

**调用链变化**

- 前：`NoSave/Save/Drive → FetchUrlsWithRetryAsync`（循环、缓存、日志都在方法体里）。
- 后：同样三个入口 → `FetchUrlsWithRetryAsync`（只装配）→ `LinkFetchPipeline.RunAsync` → 同一个 `FetchBatchAsync`。
- 请求顺序：缓存扫描 → 第 0 轮 → 延迟 → 第 1..4 轮 → 单请求兜底（≤30）→ 汇总日志 → 写缓存。逐字保留 `:2069-2209` 的现状。

**为什么行为不变**

- 常量全部从现有代码抄进 `LinkFetchOptions` 默认值（`:2067`、`:2098`、`:2100`、`:2161`、`:2168`）。
- 缓存委托在每次调用时求值 `LinkCacheForAccount`，Scope 同步时机与现在一致（`xaml.cs:645-652`）。
- fetcher 仍不接收有效 ct（`FetchBatchAsync` 签名不变），所以「在飞请求不可取消」这个现状也不变——这一步不修取消，只搬机制。
- 日志文本、顺序、`Log` vs `LogDetail` 的级别完全照抄（`:2080`、`:2088`、`:2163`、`:2194-2202`）。
- 写回缓存遍历的是 `urls`（**包含缓存命中项**，`:2076` 写入、`:2206-2207` 统一 Put），命中项会被重新 Put 一次、时间戳刷新（滑动 TTL）。不要「只写 miss 项」——那是行为变化。
- 日志文案 `"…（10 分钟内有效）"` 与实际 TTL 不一致：`LinkLifetime.CacheSeconds = 240`（`LinkLifetime.cs:45`）。这一步**逐字保留旧文案**，不要顺手改成 4 分钟——文案修正单独提交。

**自证**

1. 编译 0 警告 0 错误（移类型必须 Rebuild）。
2. 新断言：
   - `linkfetch.cache_hit_skips_fetch`：缓存命中 1 条，fetcher 只收到剩余 fid；
   - `linkfetch.retry_sequence`：假 fetcher 前 3 轮返回空，第 4 轮返回 → 调用轮次与 `Delays` 一致；
   - `linkfetch.single_fallback_only_small`：剩余 31 条不进单请求兜底、30 条进；
   - `linkfetch.partial_reason`：同一批里一条有 URL、一条没有 → `Links`/`Failures` 各一条，且原因文本与现状一致。
3. 现有 `link_fetch_fanout`（`Program.cs:5918-5966`）仍过；`route.*` 不受影响。
4. 真机对照日志（用户侧）：同一批文件改造前后，`"N 个文件命中直链缓存（10 分钟内有效）"`、`"N 个文件未返回直链，重试第 N 轮…"`、`"对剩余 N 个文件逐个单独重试…"`、`"仍有 N 个文件未取得直链，逐条原因:"` 四行应逐字一致。

**回滚点**：pipeline 是新增文件，回滚 = 恢复方法体 + 删除文件；`LinkTarget` 迁移可独立保留。

---

### S3：把「路由 → 具体客户端调用」下沉成 `LinkFetchGateway`

**改哪些文件**

- 新增 `GeZi.Providers/Shared/LinkFetchGateway.cs`（S3 待建）
  - `FetchTransitAsync(QuarkClient transit, IList<LinkTarget> batch, CancellationToken ct)`
  - `FetchQuarkShareAsync(QuarkClient shareClient, string pwdId, string stoken, IList<LinkTarget> batch, CancellationToken ct)`
  - `FetchProviderShareAsync(IPanProvider provider, PanShareRef shareRef, IList<LinkTarget> batch, CancellationToken ct)`
  - `FetchProviderOwnAsync(IPanProvider provider, IList<LinkTarget> batch, CancellationToken ct)`
  - `FetchQuarkOwnAsync(QuarkClient client, IList<LinkTarget> batch, CancellationToken ct)`
  - `FetchAsync(LinkFetchRoute route, LinkFetchContext ctx, CancellationToken ct)` 只做 switch；`LinkFetchContext` 只装 `Fids/Tokens/PwdId/Stoken` 与四个客户端引用，不含任何 `MainWindow` 状态。
- `src/GeZi/MainWindow.Download.cs:2213-2262`：`FetchBatchAsync` 只保留 `LinkRoutePolicy.Decide` + 构造 `LinkFetchContext` + 调 gateway；`:2266-2282 FetchOtherPanLinksAsync` 的请求体（`PanEntryMapper.ToPanEntries` + provider 调用）移入 gateway。
- `src/GeZi/MainWindow.Download.cs:2601-2628`：`OwnLinksForKindAsync` 保留「客户端怎么选」（`ClientForKind`/`ProviderForKind`）与失败 `LogDetail`，实际调用改走 gateway 的 `FetchQuarkOwnAsync`/`FetchProviderOwnAsync`。
- `src/GeZi/MainWindow.Download.cs:67-85`：`OwnLinksAsync` 保留 `OwnIsQuarkLike` 分派与 `PersistProviderToken()`（`:83`），调用改为 gateway 两个方法。
- `src/GeZi/MainWindow.Pending.cs:2371`：末级兜底改调 gateway `FetchQuarkOwnAsync`（client 仍是 `_client`），不改变「拿不到就 null」。
- `tests/GeZi.SelfTest/Program.cs`：用假 `IPanProvider` 断言 provider 两条分支的 fid/token 映射与返回顺序。

**调用链变化**

- 前：`FetchBatchAsync` 的 switch 里直接 `TransitClient.GetDownloadAsync` / `ShareClient.GetShareDownloadAsync` / `_panProvider.GetShareDownloadLinksAsync` / `OwnLinksAsync`。
- 后：`FetchBatchAsync` → `LinkRoutePolicy.Decide` → `LinkFetchGateway.FetchAsync` → 具体方法；客户端仍由 UI 传入，gateway 不读任何 `MainWindow` 字段。
- 请求参数与顺序不变：transit 用 `TransitClient`、分享用 `ShareClient`+`_pwdId/_stoken`、provider 用 `_panProvider/_panShareRef`、自有夸克用 `_client`。

**为什么行为不变**

- 客户端选择、空值判断、异常文案全部留在原调用点或逐字搬入：
  - `"转存目标网盘客户端未就绪，无法取直链。"` `:2227`；
  - `"多网盘客户端未就绪。"` `:2269`；
  - `OwnLinksAsync` 的 `ActivePanDisplayName + " 客户端未就绪，请重新登录。"` `:81`；
  - `OwnLinksForKindAsync` 的 `"换链失败：当前没有可用的 … 客户端/会话"` `:2611/:2624`。
- `PersistProviderToken()` 这个写设置的副作用仍留在 UI（`OwnLinksAsync:83`），gateway 保持无副作用。
- 不改变「OwnLinks 抛异常 vs OwnLinksForKind 返回空」的差异；gateway 只返回 links，异常/空由壳转换。

**自证**

1. 编译 0 警告 0 错误。
2. `route.*` 16 条断言（`Program.cs:5592-5656`）仍是唯一判据来源；新增 `gateway.provider_share_mapping` / `gateway.provider_own_mapping`（假 provider 记录收到的 `fids/tokens`，断言 `PanEntryMapper` 映射与输入顺序）。
3. `git diff` 中 `FetchBatchAsync` 应只剩 switch + 装配；五个分支的请求代码在 gateway 里逐字可对照。
4. 日志对照：`"按「X」的取链方式入队。"`（`Download.cs:1998`）、`"未登录，走「免转存」路径"`（`:2039`）等入口日志不变。
5. 真机未验证项：夸克分支无法用假 client（`QuarkClient` 方法非 virtual），只能靠代码对照 + 真机一次「分享免转存 / 转存 / 自有」三类下载。**标注未核实**。

**回滚点**：gateway 新增文件；回滚 = switch 恢复原调用。

---

### S4：换链/续传统一走 gateway，并共用「取第一条可用链」的挑选器

**改哪些文件**

- `src/GeZi/MainWindow.Download.cs:2444-2526`：三个分支的**取链调用**改调 gateway；以下语义原地保留：
  - 先 `Invalidate` `:2441`；
  - provider 分享的 `NoteStored` `:2474`、`Put :2475`；
  - 夸克分享的 `GetShareLinkWithReResolveAsync` `:2503-2512` 与 `Put :2514`；
  - 自有的 `OwnLinksForKindAsync` 客户端选择 `:2525`（或直接 gateway + `ClientForKind`）。
- `src/GeZi/MainWindow.Pending.cs:2265-2372`：QuarkShare / QuarkOwn 两支直接改 gateway；ProviderOwn / ProviderShare 两支经 `RefreshOwnLinkForPendingAsync` / `RefreshOtherPanLinkForPendingAsync`（保留错误原因），只替换其内部的 provider 调用。保留：
  - live client 优先与「借来的不 Dispose」`:2322-2367`；
  - 重解析与 `p.Stoken/p.Token` 回写 `:2286-2293`；
  - **不碰缓存**（现状）；
  - 外层 `catch { return null; }` `:2374`（这一步不改 F6）。
- `src/GeZi/MainWindow.Pending.cs:1771-1885`：续传入队的 QuarkOwn / QuarkShare 两支改 gateway；Provider 两支**仍经** `FetchShareLinkForPendingAsync` / `FetchOwnLinkForPendingAsync`（它们带 `Error/NeedLogin/Size` 三件套），只把这两个包装内部的 provider 调用换成 gateway。保留 45 秒 `linkCts`、账号择 client、`p.Size` 回填、`LinkSnapshot` 兜底。
- 新增 `GeZi.Providers/Shared/LinkPick.cs`（S4 待建）：`FirstUsable(IEnumerable<DownloadLink>)`，以及 `ApplyHashes` 不做（哈希写回留在 UI，因为写的是 `DownloadItem`/`PendingInfo`）。
- `tests/GeZi.SelfTest/Program.cs`：新增 `linkpick.*` 断言。

**调用链变化**

- 前：三条刷新路径各自「选 client → 调 client/provider → FirstOrDefault → 处理结果」。
- 后：三条路径「选 client → 调 gateway → `LinkPick.FirstUsable` → 各自的缓存/哈希/尺寸处理」。
- 请求次数与顺序不变；不新增重试、不新增缓存、不改变超时。

**为什么行为不变**

- gateway 只做「给定 client 的一次取链调用」，不决定 client；所有客户端租约、账号判断、缓存策略仍在原处。
- `RefreshLinkAsyncForPending` 继续用 `ShareClient`（全局）而不是 `ClientForKind` —— 这是现状（F2），**这一步不修**，否则就是行为变化。
- `RefreshLinkAsync` 继续写 `item.Md5/Sha1/Sha256`；`RefreshLinkAsyncForPending` 继续只返回 URL —— 用不同重载/不同后处理保留。
- 续传仍传 `linkCts.Token`；`FetchBatchAsync` 仍不传（S2 的现状）。

**自证**

1. 编译 0 警告 0 错误。
2. `route.refresh.*` 4 条断言（`Program.cs:5642-5655`）仍覆盖路由；`resume_route_policy`（`Program.cs:5811`）不变。
3. 新断言：
   - `linkpick.first_usable`：`[空URL, 有URL]` 取第二条；`null` 集合返回 null；返回对象保留 `Md5/Sha1/Sha256/Size/StoredId`；
   - `linkpick.none`：全空返回 null。
4. 日志对照：`"[续传] 用当前客户端取链失败(...)"` `Pending.cs:2336`、`"刷新直链失败（...）"` `Download.cs:2481`（文本不变，仍用原变量）、`"分享凭证已过期，已自动重新解析分享。"` `Pending.cs:1802`。
5. 真机：一次「下载中换链」+ 一次「重启续传」；对照日志里 `获取分享直链失败` / `续传取链失败` 的出现次数应与改造前同场景一致。**未核实（需真机）**。

**回滚点**：单提交；三条路径互相独立，可只回滚其中一条。

---

### S5：让 `QuarkProviderAdapter` 变薄（只转发 + 传 ct）

**改哪些文件**

- `src/GeZi.Providers/Quark/QuarkProviderAdapter.cs`
  - `GetShareDownloadLinksAsync :150-178`：保留 stoken 获取与「未取到凭证」文案 `:158-161`，改为调用 `GetShareDownloadAsync(..., cancel)`（S1 已加 ct 形参）；
  - `GetOwnDownloadLinksAsync :180-195`：`_client.GetDownloadAsync(fids, false, cancel)`；
  - `ListShareAsync :117-148`：`ShareDetailAsync(..., cancel)`（S1 已加 ct 形参）。
- 不动 `ProbeShareAsync :262-301`（它的 Unknown 判定是 2026-12-04 真事故的修复，且是 Adapter 唯一活跃生产路径）。
- 不动 `IPanLoginStateSource`、`Inner`、`Dispose`、`Capabilities`。

**调用链变化**

- 前：Adapter 自己组 `fids/tokens`、自己取 stoken、调 client 的无 ct 版本。
- 后：同样的字段翻译与 stoken 检查，但调用 client 的 ct 重载；取消信号能到 `RequestAsync`。
- UI 调用方不变（`History.cs:450/455`、`PanProviderRegistry.cs:140`），所以生产行为不变（这些路径本来就传 `CancellationToken.None` 或忽略）。

**为什么行为不变**

- 请求参数、异常类型/文案、返回顺序不变；`QuarkApiException("分享链接无效或提取码错误（未取到分享凭证）。")` 仍在 Adapter `:126/:161`。
- 不把 UI 改去走 Adapter；不删除 Adapter（`Account.cs:2277` 依赖 `IPanLoginStateSource`，`History.cs:450/455` 依赖构造）。
- `ProbeShareAsync` 一行不动。

**自证**

1. 编译 0 警告 0 错误；`Account.cs:2277`、`History.cs:450/455` 编译通过。
2. `git grep -n "GetDownloadAsync(fids)"` 应为 0 处（改成 `(fids, false, cancel)`）；`git grep -n "IPanLoginStateSource"` 仍命中 Adapter。
3. 无现有自检覆盖 Adapter 的取链（只有 `share_probe_classify` 覆盖探测分类）；因此这一步的行为自证只能靠「diff 仅参数变化」+ 真机一次历史探测。**未核实**。

**回滚点**：单提交，改 2~3 行调用参数。

---

## 4. 风险清单

| 编号 | 风险 | 改错会怎样（真实事故形态） | 只读条件下怎么先验证 |
|---|---|---|---|
| R1 | 自有/分享判据错，或把五态压成两态 | 阿里分享报「分享 ID 为空」；夸克分享缺 `fids_token` → 接口报参数错误/分享文件不存在（具体 code 未核实）；解析过分享再切「我的网盘」仍走分享路由 → 拿旧 stoken 取链 | 读 `LinkRoutePolicy.Decide :126-139` + 跑 `route.*` 16 条（`Program.cs:5592-5656`）；`git grep -n "LinkRoutePolicy.Decide"` 确认所有分支只此一处；手算 5 组真值表 |
| R2 | 缓存作用域丢失，或新 pipeline 直接摸 `_linkCache` | 换账号后命中旧账号签的链 → CDN 401/403；极端情况取到别人名下同名文件 | 读 `LinkCache.Scope :79-90`、命中校验 `:115-120`；跑 `linkcache.*`（`Program.cs:5844-5856`）；`git grep -n "LinkCacheForAccount"` 必须覆盖所有新读写点，禁止出现裸 `_linkCache` |
| R3 | ct 在合并中丢失（尤其 share primitives） | 45 秒预算失效：单条最坏 3 入口 × 3 重试 × 30 秒，界面卡「正在续传」；用户以为程序死了 | 读 `QuarkClient.cs:342-343`、`QuarkSession.cs:133`；`git grep -n "GetShareDownloadAsync("` 确认当前无 ct（`:1116`）；`git grep -n "GetDownloadAsync("` 数每个调用点是否带 ct；S1 之后确认新重载默认 None、旧调用零改动 |
| R4 | TransitClient 用错（拿 `_client` 取转存后的 fid） | 「登录迅雷、下 UC 分享」→ 401/403，取链全失败。`xaml.cs:219-224` 就是这次事故的注释 | 读 `TransitClient` `xaml.cs:226-242`；跑 `route.transit_wins`（`:5617-5620`）；确认 gateway 的 transit 方法只接受显式传入的 client，不接受全局 |
| R5 | 换链忘了 `Invalidate`，或 pipeline 默认先读缓存 | 下载器因旧链失败来刷新，却又命中同一条坏链 → 死循环、反复打取链接口 → 23018 风控 | 读 `Download.cs:2437-2441`；读 `LinkCache.Invalidate :197-203`；在 S4 的 diff 中确认 `Invalidate` 仍在 gateway 调用之前 |
| R6 | 把借来的 QuarkClient Dispose 掉 | 全局会话被弄死，用户必须重新登录（`Pending.cs:2346-2349` 记载的上一轮回归） | 读 `IsBorrowedQuarkClient :1493-1501` 与两处 `finally`（`:2360-2367`、`:1837-1842`）；grep `Dispose()` 与 `ReferenceEquals` 的组合 |
| R7 | 失败归因被合并成一句 | 用户无法区分会员额度、风控、分享关闭；已有「登录态失效被说成链接失效」的事故（`LEDGER.md:231`） | 先枚举现有文案：`Download.cs:2132/2144/2179/2185/2194-2202`、`Settings.cs:193/325`、`Pending.cs:1918/2477/2665`；S2 的 `LinkFetchResult.Failures` 必须能逐 fid 给出阶段，不能只有一个字符串 |
| R8 | 把业务日志下沉到 Providers 后用 `DiagSink` | 日志前缀变成 `"[网络] 夸克 …"`（`xaml.cs:955-958`），文案与出现顺序都变；用户排障习惯被打断 | 对比 `Download.cs:3015/3025/3046`、`Misc.cs:456` 四条原文；S1 明确用 `Action<string> note` 由 UI 传入，不碰 `QuarkSession.DiagSink` |
| R9 | 分享上下文继续读全局 `_pwdId/_stoken` | 取链期间用户切分享 → 请求里 pwd_id/stoken 混用新旧，报「分享不存在」或取到另一个分享的文件（F4，今天已可能发生） | 对比 `Settings.cs:155-160` 的快照与 `Download.cs:2240-2242` 的全局读；S3 的 gateway 必须显式收 `pwdId/stoken`，但 S3 仍传全局值（保行为），把「改传快照」留作单独一步并标注行为变化 |
| R10 | 转存副本登记漏/记错网盘 | 网盘里留下孤儿中转文件；清理时用错客户端删不掉，长期占配额（`Settings.cs:257-262`） | 读 `Settings.cs:257-262`（先登记再 await）、`Download.cs:2541-2545`（`storedKind` 取 item）；grep `NoteStored` 与 `_pendingCleanupFids` 的所有写入点 |
| R11 | 删/改 Adapter 签名 | `MainWindow.Account.cs:2277` 的 `IPanLoginStateSource` 转换失效；`History.cs:450/455` 的失效探测编译失败 | `git grep -n "IPanLoginStateSource"`、`git grep -n "new QuarkProviderAdapter"`；确认只剩 2 个构造点，且都要求该接口 |
| R12 | 把阿里/迅雷强行并进批量接口 | 一个坏文件让整批返回空（`LEDGER.md:320`、`LinkFetchFanout.cs:49-61` 的失败隔离就是为此加的） | 读 `LinkFetchFanout` 注释与 `fanout.isolated` 断言（`Program.cs:5961-5963`）；确认 gateway 的 provider 分支仍逐文件调用 |
| R13 | 顺手修 F1-F7 | 每一条都是行为变化：日志网盘名、分享客户端、账号校验、缓存策略、取消语义。混在「不改行为」的提交里就无法回滚定位 | 本文件 §2.3 已登记；任何一条要修，单独开一步、单独真机验证，不并入 S1-S5 |

---

## 5. 未核实清单

1. `GetDownloadCollectAllAsync` 是否还有生产入口：静态只见 `H2Bench.cs:185` 传 `collectAll:true`，UI 路径未见；未核实 bench 之外是否有脚本调用。
2. 跨账号任务在 `LinkCacheForAccount` 下的实际表现（F7）：`RefreshLinkAsync` 用当前账号作用域写缓存，任务可能属于另一账号；代码上不会串到别的账号，但「旧账号任务的链被写进新账号作用域」是否有实际影响，未核实。
3. `RefreshLinkAsyncForPending` 使用全局 `ShareClient`（F2）在实际用户操作序列下是否已经造成过取错分享；代码可证「可能」，无运行时证据。
4. 夸克/UC 分享取链在游客态的实际额度与 stoken 失效窗口；只能真机验证，不在本轮。
5. Adapter 的 `GetOwnDownloadLinksAsync` 是否完全不可达：静态看 `_ownProvider` 只承载阿里/迅雷，夸克走 `_client`；但 `PanProviderRegistry.Create(Quark)` 仍能造出 Adapter，未核实是否有测试/工具调用。
6. S3/S4 的夸克分支无法用假 client 做单测（`QuarkClient` 方法非 virtual），「行为不变」只能靠逐行对照与真机，不能靠断言证明。

---

## 6. 明确不做（按台账与本次约束）

1. **不让 UI 改走 `IPanProvider` / Adapter**。Adapter 不承载 5 轮重试、自动重解析、45 秒预算与任务上下文；改过去等于丢掉这些（`PLAN-DETAIL.md:380`）。
2. **不一次全合**。S1-S5 每步单独提交、单独编译、单独回滚；任一步真机不过就停在那一步。
3. **不删 `QuarkProviderAdapter`**。它实现 `IPanLoginStateSource`（`Account.cs:2277` 在用），且是解析历史失效探测的唯一路径（`History.cs:450/455`）；`ProbeShareAsync` 的 Unknown 判定是 2026-12-04 真事故的修复（`:274-300`）。
4. **不改 `QuarkSession.DiagSink` 的语义**，不把业务日志改成 `[网络]` 诊断行。
5. **不动 F1-F7**。它们是已存在的分叉，修它们需要单独的行为变更提交与真机验证。
6. **不把 `FetchBatchAsync` 的「无 ct」在 S2 里顺手修掉**。那是行为变化（取消从无效变有效），应单独一步并明确告知用户。

---

## 附录：证据索引（按文件）

| 文件 | 关键行 | 用途 |
|---|---|---|
| `src/GeZi/MainWindow.Download.cs` | 67-85 | `OwnLinksAsync` 全文 |
| | 1977-2043 | `GetDownloadItemsAsync` 分派（阿里/迅雷、forceNoSave、登录/未登录、容量降级） |
| | 2057-2210 | `FetchUrlsWithRetryAsync`：缓存、5 轮、并发、单请求、归因 |
| | 2213-2262 | `FetchBatchAsync` 路由 switch |
| | 2266-2282 | `FetchOtherPanLinksAsync` |
| | 2415-2549 | `RefreshLinkAsync` |
| | 2555-2576 | `ClientForKind` / `ProviderForKind` |
| | 2601-2628 | `OwnLinksForKindAsync` |
| | 2994-3049 | `GetShareLinkWithReResolveAsync` / `TryShareDownloadAsync` |
| `src/GeZi/MainWindow.Settings.cs` | 151-196 | `NoSaveGetItemsAsync` |
| | 199-368 | `SaveAndGetItemsAsync`（转存、容量降级、失败批兜底） |
| `src/GeZi/MainWindow.Pending.cs` | 1551-2010 | `ResumePendingBatchAsync`（45 秒 CTS、四支、快照兜底） |
| | 2240-2375 | `RefreshLinkAsyncForPending` |
| | 2426-2496 | `FetchShareLinkForPendingAsync`（provider 分享） |
| | 2634-2684 | `FetchOwnLinkForPendingAsync`（provider 自有） |
| `src/GeZi/MainWindow.Misc.cs` | 413-459 | `TryReResolveShareTokenAsync` |
| `src/GeZi/MainWindow.Browse.cs` | 1473-1500 | `DriveGetItemsAsync` |
| | 2066-2083 | `FindShareEntryAsync` |
| `src/GeZi/MainWindow.xaml.cs` | 206-242 | `ShareClient` / `TransitClient` |
| | 361-364 | `OwnIsQuarkLike` 由 `LinkRoutePolicy` 派生 |
| | 645-652 | `LinkCacheForAccount`（Scope 同步） |
| | 1702-1707 | 私有 `LinkTarget` |
| | 955-958 | `QuarkSession.DiagSink` 的 `[网络]` 前缀 |
| `src/GeZi.Providers/Quark/QuarkProviderAdapter.cs` | 117-195 | 列分享 + 两条取链 |
| | 262-301 | `ProbeShareAsync`（Unknown 判定） |
| `src/GeZi.Providers/Quark/QuarkClient.cs` | 678-720 | stoken / 分享列表（无 ct、无 RequireLogin） |
| | 1010-1114 | 自有取链（3 入口、RequireLogin、ct） |
| | 1116-1167 | 分享取链（`fids_token`、无 ct、无 RequireLogin） |
| | 188-226 | `RequestAsync` 401/412 鉴权重试 |
| | 342-343 | 调用方预算与单请求超时合流 |
| `src/GeZi.Providers/Quark/QuarkSession.cs` | 502-551 | 传输层 3 次重试（HttpClient 通道） |
| | 565-604 | 桥接通道等价重试 |
| | 620-630 | 退避曲线 0.6/1.4/3.0 ±40%，封顶 15s |
| | 133 | `Timeout.InfiniteTimeSpan` |
| `src/GeZi.Core/Support/LinkRoutePolicy.cs` | 78-160 | 五态路由与 refresh 路由的唯一定义 |
| `src/GeZi.Core/Support/LinkCache.cs` | 79-90 / 115-120 / 197-203 | 作用域、命中校验、单条失效 |
| `src/GeZi.Providers/Shared/LinkFetchFanout.cs` | 49-61 | 阿里/迅雷 4 路、失败隔离、保序 |
| `tests/GeZi.SelfTest/Program.cs` | 5592-5656 | `route.*` 16 条 |
| | 5838-5856 | `linkcache.*` 4 条 |
| | 5918-5966 | `link_fetch_fanout` |
| | 5642-5655 | `route.refresh.*` 4 条 |
| `docs/handoff/PLAN-DETAIL.md` | 140-159 | 五段取链的现状与合并建议 |
| | 297-308 | 已修的 45 秒预算 + 4 条待修 |
| | 373-380 | Adapter 不是收敛目标，方向向下 |
