# 剩余任务详细展开（2026-12-04）

这份文档把台账里剩下的活逐条拆到「能直接开工」的粒度。台账（`LEDGER.md`）仍然是**唯一权威**：这里只是把每一行展开成现状证据、改法、验收口径和风险；两边冲突时以台账为准，改完回台账记一行。

**状态标记**：`✅ 已做` / `◐ 部分` / `❌ 未做`。
**验收口径**：`本机` = 编译 + 自检断言 + 代码证据就能认定；`真机` = 必须在你自己的账号/网络/磁盘上跑一次才算数。凡是只有本机证据的，汇报时一律写「未真机验证」。

---

## 〇、一页总览

台账 70 行任务里还剩 **11 条**（4 部分 + 7 未做）；第十三节「待做」表还有 **12 条**本机可做的工程项。按「谁能推进」分三组：

| 组 | 条数 | 编号 |
|---|---|---|
| 一、要你拍板 | 3 | T09 并发预算、T34 h2 池在途、T03 目录降级策略 |
| 二、只能真机 | 8 | T21、T45、T49、T50、T53、T55、T57（UI 部分）、T63 |
| 三、本机可做 | 12 | 日志入口收敛、HistoryStore 落盘、`_settings` 快照、四份取链合并、`ResumePendingBatchAsync` 拆分、拆 `MainWindow`、拆 `DownloadService`、空 catch 标注、两套取链收敛、集成宿主 UI、交接文档进 CI、免转存降级 |

---

## 一、要你拍板的 3 条

### T09 并发预算（❌ 未做）

**现状**：每任务上限与全局预算只活在讨论里 —— 代码里是 `ThreadAllocator.DefaultBudget`（诊断包里已经在报这个值）加上各网盘的速度档位（`SpeedTier`：标准 512 / 输出 2048 / 超载 4096），没有「按内存/CPU/磁盘推导」的预算函数。证据：`src/GeZi.DownloadEngine/Scheduling/ThreadAllocator.cs`、`MainWindow.Log.cs` 诊断包 info 里的「全局连接预算」一行。

**要拍的三件事**：
1. 每任务上限定多少（旧讨论是 64）；
2. 全局在飞上限定多少（旧讨论是 256）；
3. 归属：这个预算算「引擎的」还是「界面的」——决定它放 `GeZi.DownloadEngine` 还是 `GeZi.Core.Support`。

**改法**（你拍完我照做）：新增 `ConcurrencyBudget.For(memoryMb, cpuCount, isHdd)` 纯函数 + 一个在飞信号量（`SemaphoreSlim`），每任务取 `min(每任务上限, 全局剩余)`。默认值取你拍的数字，纯函数可断言。

**验收**：本机 —— 纯函数用例（内存 8G/32G、CPU 4/16、机械盘/SSD 各一组）+ 断言「每任务上限 ≤ 全局上限」；真机 —— 内存与线程曲线（诊断包已有 `[资源]` 行）。

**风险**：预算调小会让大文件下载变慢；调大撞网盘风控。这也是必须你拍板的原因。

### T34 h2 池在途（❌ 未做）

**现状**：h2 池参数是写死的常量，日志里能看 `inflightUsed` 但没有「按在途最少优先」的调度。证据：`src/GeZi.DownloadEngine/Framework/ConcurrentStream.cs`、`src/GeZi.Providers/Shared/` 下的 h2 相关实现（`grep -rn "inflightUsed" src/`）。

**要拍**：池是「每网盘一个」还是「每账号一个」；池上限是否跟着 T09 的预算走。

**改法**：池参数从 T09 的预算推导，取连接时按在途最少优先。

**验收**：本机 —— 参数推导的断言；真机 —— 日志里的 `inflightUsed` 与吞吐对照。

**风险**：h2 池调错的表现是「偶发卡住」，很难复现 —— 所以它排在 T09 之后。

### T03 目录降级（◐ 部分）

**现状**：`OutDirFallbackFrom` 已记录来源，可写时能切回；**缺**「候选目录空间检查」与「降级前确认」。证据：`MainWindow.Settings.cs` / `SettingsStore` 里的 `OutDirFallbackFrom`，`grep -rn "OutDirFallbackFrom" src/`。

**要拍**：降级前要不要弹窗确认（我的建议：要，且只在**首次**降级时弹一次，避免每次都烦人）。

**改法**：`DirectoryProbe.HasFreeSpace(path, needBytes)` 纯函数 + 降级前调用；确认框只在第一次出现。

**验收**：本机 —— 断言「剩余空间 < 需求 → 判不可用」；真机 —— 只读目录、小盘各一次。

---

## 二、只能真机的 8 条

这 8 条的共同点：判据取决于**服务端真实响应**或**真实磁盘/网络行为**，代码里没有可推断的依据；硬写就是猜。每条的「要什么」都尽量压缩到一次操作。

| 编号 | 要你做什么 | 我要从现场拿什么 | 现在卡在哪 |
|---|---|---|---|
| T21 自己的分享 | 解析一次**自己账号**的分享链接 | 分享详情响应里的 owner 字段名与形态 | `QuarkClient` 全仓无 `owner_id`，字段名未知，写了也是猜 |
| T45 分片写账本 | 一次中断后再续传的大文件（>1GB） | `ChunkWriteLedger` 的收尾审计输出（Complete/Incomplete/Unknown 三档各出现几次） | 目前只记日志不判失败，需要真实误报率数据才敢升级判据 |
| T49 23018 语义 | 触发一次 23018（通常是并发过高/风控） | 触发前后的请求与响应 | 语义（限流？鉴权？）未确认 |
| T50 迅雷双轨 | 一次迅雷分享下载（网页轨/开放轨 A/B） | 两轨的成功率与速度 | 双轨默认关，缺 A/B 数据 |
| T53 h2 参数定稿 | 一次正常下载 | 连接数、成功率、吞吐 | 参数要进配置 + 断言，缺真实基线 |
| T55 终结器验收 | 下载中**拔盘**一次 | 是否报错并进入重试 | 「拔盘后能否重试」只有代码推断 |
| T57 集成宿主（UI 部分） | 不需要你操作，但需要一次真机跑 | 最小 STA 宿主能否在无窗口下驱动入队 | 现在只有 `pan-probe`（无 UI），UI 部分要引用 WPF 程序集 |
| T63 账号身份判据 | ①同账号续期后续传一次 ②换账号续传一次 | 两次的 `AccountIdentity` 判定结果 | 判据已是唯一实现，缺两条真实路径的确认 |

**共同风险**：这些项的「代码改动」往往很小（改一个字段名、加一条判据），但改动方向完全取决于现场证据。所以我不动它们，等你的现场数据。

---

## 三、本机可做的 12 条（逐条展开）

### 1. 日志三入口收敛成 `ILogSink`

**现状**：三条入口 + 两处特例。注意所有路径最终都汇到 `EnqueueLog`，而它在 **`src/GeZi/MainWindow.Download.cs:98`**（不在 Log.cs 里）；其余逻辑在 `src/GeZi/MainWindow.Log.cs`（1366 行）：
- `Log(msg)`（118 行）：45 秒去重窗口（`_logDupSince`/`_logDupCount`，2048 key 上限）、白名单 `LogDupExempt`；
- `LogDetail(msg)`（217 行）：专业级；
- `LogFromWorker(msg)`（424 行）：worker 线程入口，跳过 UI 去重、直接 `AppendEngineDebugToDisk`；
- `EnqueueLog(msg, detail)`（约 137 行）：算 `trace`（`IsDiagnosticOnly` 的 9 类前缀：`[调试] [警告] [h2] [诊断] [信息] 续传命中 [信息] 收尾 [卡顿] [慢操作] [资源]` + 「连接租约」），拼时间戳，入 `ConcurrentQueue`，**同步**写 `LogStore`（落盘前 `LogRedactor.Redact`，前缀 `[诊]`/`[详]`）；
- `AppendEngineDebugToDisk`（392 行）：引擎 `[调试]` 200 条/秒限流，超额丢弃并在下一秒补一条汇总；
- 队列上限 `MaxQueuedLogLines = 20000`，超了丢新行并提示一次。

**问题**：这五件事（去重、分级、脱敏、落盘、上屏）缠在一起，任何一件要改都得在 1366 行里找；级别判断靠**字符串前缀**（`IsDiagnosticOnly`），调用方写错前缀就静默降级/升级。

**改法**：
1. `GeZi.Core.Support.LogLevel`（`Daily` / `Detail` / `Trace`）+ `LogClassify.Of(level, msg)` 纯函数，把「前缀 → 级别」这条规则搬进 Core 并加断言（现在这段完全没法测）；
2. `ILogSink { void Write(LogLine line); }`，实现三个：`MemoryQueueSink`（上屏）、`FileSink`（`LogStore`）、`DiagPackSink`（诊断包用全量）；
3. `MainWindow` 的三个入口只做「构造 `LogLine` → 交给 sink」，去重与限流留在 `MainWindow`（它们依赖 UI 生命周期），脱敏下沉到 `FileSink`。

**验收**：本机 —— `LogClassify` 的断言（9 类前缀 + 3 个级别 + 未知前缀）、`FileSink` 的前缀断言；对照：同一批日志改造前后落盘字节数一致。

**风险**：日志是排查的唯一证据来源，改错会「丢日志」而不报错。所以分 4~6 步，每步都能编译提交，且每步都保留旧的落盘行为作对照。

**工作量**：M（2~3 天口径）。**依赖**：无。

### 2. `HistoryStore` 落盘时机

**现状**：`HistoryStore` 是「Load 整份 → 改一块 → Save 整份」，11 处 `Save(` 调用，全局 `Gate` 锁，`Save` 用 GUID 临时文件 + `File.Replace` 原子替换。DPAPI 成本已由字段记忆化消除（已做表），剩下的是每次整份 JSON 序列化/反序列化，2000 任务时几毫秒一次。

**问题**：不是慢，是**频率不可控** —— 待续任务的进度变化会频繁触发保存，而每次都是全量。

**改法**（三档，按风险从低到高）：
- A（推荐先做）：`SaveSoon()` —— 200ms 合并窗口 + 关闭时强制落盘；
- B：把 `Pending` 与 `Shares` 拆成两个文件，各自全量（减小单次体积）；
- C：增量日志 + 定期压缩（最复杂，暂不做）。

**验收**：本机 —— 断言「200ms 内 10 次 `SaveSoon` 只落 1 次」「关闭时一定落盘」；真机 —— 待续列表 2000 条时拖进度条的卡顿是否消失。

**风险**：合并窗口会让「强杀后丢最后 200ms 的进度」—— 可接受（续传从上一个快照接着来），但要在文档里写明。

### 3. `_settings` 直读改快照注入

**现状**：`_settings.X` 共 **365 处引用（267 读 + 98 写）**，`AppSettings` 55 个属性里 46 个被真正读；分布：`MainWindow.Account.cs` 108、`Settings.cs` 56、`xaml.cs` 32、`Tasks.cs` 26、`Download.cs` 26、`Pending.cs` 23、`XunleiRenew.cs` 18、`Log.cs` 17、`Browse.cs` 13、`Misc.cs` 11、`History.cs` 9、`Tray.cs` 8。

**问题**：`Settings` 是可变对象，跨线程读可能读到半更新状态；而且「当前生效值」和「配置里的值」不是一回事（例如 `Who`、`Cookie`、`Threads` 运行期会变）。

**进度（2026-12-05）**：Step 1~4 已做 —— `DownloadPolicy` 类型 + 17 条断言、4 个捕获点接线、6 个判据改读快照、三个批处理入口各取一次策略。剩下 Step 6（凭证/身份拆 `LiveCredentials`、`Save` 改序列化副本）与 98 处就地写点的清理。

**改法**：区分两类字段 ——
- **配置类**（`OutDir`、`Theme`、`MaxTotalSpeedKb`、`AutoClean`、`AltLinks`…）：构造 `SettingsSnapshot`（不可变），在设置保存后重建并注入；
- **运行态**（`Who`、`Cookie`、`UcCookie`、`AliyunAccessToken`、`Threads`、`CurrentAccountKey`…）：**保持直读**，快照化会让界面显示旧账号。

**验收**：本机 —— 断言「快照字段与 `Settings` 同名同值」「运行态字段不在快照里（编译期就挡住）」；真机 —— 改设置后立即生效、切账号后显示正确。

**风险**：快照过期 = 用户改了设置不生效，这是最容易被骂的一类 bug。所以只快照「保存后必然重建」的字段，且保存路径唯一。

### 4. 五段取链实现的重复逻辑合并

**现状**（判据已收敛到 `LinkRoutePolicy`，2026-12-04 已做；剩下的是**机制**重复。审计确认是**五段**实现，不是四段）：
- `OwnLinksAsync`（`MainWindow.Download.cs:66`）：一次取链，无重试无缓存；
- `FetchUrlsWithRetryAsync`（`:2040`）：5 轮退避 `[0,800,1600,3000,5000]`、4 路并发、20 个一批、剩余 ≤30 逐个兜底、`LinkCache` 命中/写回；
- `FetchBatchAsync`（`:2196`）：按路线分派；
- `OwnLinksForKindAsync`（`:2581`）：按指定网盘取自有链接，无重试；
- `RefreshLinkAsyncForPending`（`MainWindow.Pending.cs:2220`）：45 秒超时、活客户端优先、`EnsureLiveQuarkClientAsync` 兜底、借来的实例不 Dispose；
- 续传入队分支（`MainWindow.Pending.cs:1700-1800`）：又是一套。

**重复的机制**：重试轮次与间隔（两套不同的值）、超时（45s / 无）、缓存读写（只有一份有）、失败归因文案（三套）、并发控制（4 路 / 无）。审计逐格比对后给出 **8 处行为分叉**，其中 3 处会直接导致 401/403 或任务卡死（其中「45 秒预算不生效」已在本轮修掉）。

**改法**：抽 `LinkFetchPipeline`（`GeZi.Core.Support` 或 `GeZi.Services`）：
- 入参：`Func<IReadOnlyList<LinkTarget>, CancellationToken, Task<IReadOnlyList<DownloadLink>>> fetcher` + 策略（重试序列、并发度、缓存开关、超时）；
- 出参：`LinkFetchResult { Links, Failures(逐条原因), FromCache }`；
- 四份实现各自只剩「提供一个 fetcher 委托」。

**验收**：本机 —— 断言「重试序列用策略里的值」「缓存命中不进 fetcher」「失败原因逐条可归因」；真机 —— 同一批文件改造前后取链成功率与耗时对照。

**风险**：续传路径动错会掉任务；`CancellationToken` 与 `Dispose` 语义必须逐处对齐。

**工作量**：L。**前置**：先做 5（拆续传方法），否则第五份实现仍然藏在 600 行方法里。

### 5. `ResumePendingBatchAsync` 拆分

**现状**：`MainWindow.Pending.cs:1532-2133`，**602 行**。台账旧记的 489 是旧版本的真实值，不是口径差异 —— 审计逐版量过：`c28fca5`/`e3d511c` 时 490 行，`c8b90bd`（存量直链落盘）一口气加到 589 行，本轮又 +3。增长主因是「存量直链兜底」整段（1863-1886）塞进了单任务流程中段。内含：账号指纹校验、45 秒 `CancellationTokenSource`、四条取链分支、线程分配 `myAlloc/allocIdx`、失败原因与跳过列表、`needReparse` 收集、UI 编组。

**难点**：十几个局部变量被多个段落共享（`captured`、`allocIdx`、`knownSizes`、`skipped`、`needReparse`、`client`、`failWhy/failLogin/accHint`），直接拆会变成十几个 `out` 参数 —— 那是拿一种屎山换另一种。

**改法**：先用一个可变的 `ResumeContext`（普通类，不是 record）收拢共享状态，再把「取链」一段抽成 `ResolvePendingLinkAsync(ResumeContext, CancellationToken)`，UI 编组留在原方法。

**验收**：本机 —— 纯逻辑部分（`PendingSource` 判定、账号指纹比较、跳过原因生成）抽出来后加断言；真机 —— 续传一次（同账号）与换账号续传各一次。

**风险**：掉任务、丢「失败原因」、丢跳过列表 —— 这三样是用户能直接看到的。

**工作量**：L。**前置**：无（但建议在 4 之前做）。

### 6. 拆 `MainWindow`

**现状**（审计实测，2026-12-04）：**22 个 partial + 1 个主文件，共 24575 行 / 494 个方法 / 165 个字段**。最大的几个：`Download 3074 / Pending 2704 / Tasks 2686 / Account 2532 / Browse 2200 / xaml 2041（其中 98 个字段声明 + 493 行构造函数）/ Log 1366`。这两个数都比台账旧记的大（旧记「1905 行 + 12 个 partial」）。

**问题**：不是「文件长」，而是**共享可变状态太多** —— 十几个 partial 都在改 `_client`/`_ownProvider`/`_panKind`/`_activeKind`/`_settings`，任何拆分都要先冻结这些状态。

**改法（最小第一步，推荐）**：抽「纯计算/纯数据」到 `GeZi.Core`，不改 UI 结构：
- `ThreadAllocator` 已有；再抽 `PendingSourceRules`（`ResolveSource` 的判据）、`RetryDecision`、`ShareUrlRules`；
- 每抽一个，`MainWindow` 里只留一行转发。
**不建议先做**：「把日志/历史拆成独立 Presenter」—— 事件订阅与 Dispatcher 亲和会让行为变化无法靠自检验证。

**验收**：本机 —— 每抽一个都有断言；真机 —— 一次完整下载 + 一次续传。

**风险**：高。分步做，每步单独提交、单独编译。

### 7. 拆 `DownloadService`（4012 行）/ `FusionDownloader`（1979 行）

**现状**：调度、续传、校验、清理、事件、统计混在一个类里；`DownloadService.cs` 实测 **4013 行 / 57 个方法 / 27 个字段**（台账旧记 3888）。注意：引擎侧的**持久化已经抽成 Store 了**（`Resume/IResumeStore.cs` 接口 + `FileResumeStore` 实现 + `NullResumeStore` 空实现，经 `DownloadConfiguration` 注入），剩下的是「判定与状态构造」，不是「把持久化抽出去」。

**改法（最小第一步）**：把「收尾校验与清理」抽成 `CompletionAuditor`（已有 `CompletionAudit` 雏形），把「分片记账」抽成 `ChunkLedger`。

**验收**：本机 —— 审计器三档结论的断言；真机 —— 一次下载的收尾日志（`[信息] 收尾长度核对`、`CompletionAudit` 输出）。

**风险**：高，且这部分正是用户报「续传坏了」的区域，必须配真机。

### 8. 412（现 421）处空 catch 逐类标注

**现状**：`tools/audit_empty_catch.py --check` 冻结基线 421 处，按目录：`src/GeZi 318 / DownloadEngine 55 / Providers 27 / Core 12 / Application 11`；Top 方法：`Dispose 25`、`MainWindow 13`、`OnClosed 8`、`Save 7`。

**改法**：不是「都加日志」（会刷屏），而是按类标注：
- `Dispose/OnClosed` 类（33 处）：加 `/* 关不掉也没有补救动作 */` 注释即可；
- `Save/持久化` 类：必须落 `LogStore`（这类吞掉会导致「设置没保存」无声无息）；
- 网络/取链类：必须落 `LogDetail` 并带上操作名。
建议顺序：Core(12) → Providers(27) → DownloadEngine(55) → GeZi(318)。

**验收**：本机 —— 基线随每批下降并在台账记录新数字；`--check` 通过。

### 9. 收敛两套取链（`QuarkProviderAdapter` vs `QuarkClient`）

**现状**：夸克分享取链在 `QuarkProviderAdapter` 与 `QuarkClient` 各有一套；UC 的删除也是两套。

**改法**：让 `QuarkProviderAdapter` 只做「适配」—— 全部转发给 `QuarkClient`，不再自己拼请求。

**验收**：本机 —— 断言「两套实现返回同一结构」；真机 —— 夸克分享下载一次。

**风险**：中。这与 4 有重叠，建议 4 之后做。

### 10. 集成测试宿主（T57 UI 部分）

**现状**：`tests/GeZi.SelfTest` 只有无 UI 断言；`pan-probe` 是真实账号端到端探针（识别 → 客户端 → 能力 → 列目录 → 取直链，退出码 0/2/3/4/5）。**缺** UI 部分：要引用 `src/GeZi`（WPF）做最小 STA 宿主，才能在无窗口下驱动「入队 → 分配 → 取消」这条路径。

**改法**：新增 `tests/GeZi.UiHost`（STA + 无窗口 `Application`），暴露 `RunScenario(name)`，先做三个场景：入队 3 个文件、取消 1 个、删除 1 个。

**验收**：本机 —— 三个场景退出码为 0；真机 —— 不必须。

**风险**：WPF 无窗口模式对 `Dispatcher` 的要求苛刻，可能要做「隐藏窗口」兜底。

### 11. 交接文档进 CI

**现状**：`tools/check_handoff.py` 已接入 `tools/package_release.py`（打包时跑，只告警不拦包）。**缺**：独立的 CI 步骤（现在没有 CI 配置文件）。

**改法**：`git log` 里没有 `.github/workflows`，所以这一步目前是「无宿主可挂」—— 建议先把 `--check` 加进 `package_release.py` 的**硬失败**（现在是告警），等有 CI 再挂。

**验收**：本机 —— 故意改坏一处路径引用，打包应当失败。

### 12. 夸克/UC 转存失败不降级免转存

**现状**：`MainWindow.Settings.cs:238` 只在**容量不足**（`IsCapacityMessage`）时整批降级（`CapacityDowngradeException`）；其它 `QuarkApiException`（`:246`）只是 `Log("转存失败") + continue`，这一批直接跳过 —— 而夸克/UC 分享本来有免转存直链这条路。

**改法**：非容量类失败时，若该网盘支持免转存（`LinkRoutePolicy.SupportsNoSaveDirectLink`），把这一批改走免转存取链，并在日志里写明「转存失败，已改走免转存」。

**前置**：需要确认夸克/UC 的免转存接口对**这些文件**真的有效（子代理 21 的建议，`get_share_link_download_url` 的适用范围未抓包确认）。所以：先做「失败分类 + 日志」，降级动作等真机确认后再打开。

**验收**：本机 —— 断言「容量失败 → 整批降级」「其它失败 → 走免转存分支（开关默认关）」；真机 —— 触发一次非容量转存失败，看是否降级成功。

---

## 四、建议批次

按「一次编译、逐条提交」的节奏，建议这样排（每批都能独立回滚）：

| 批次 | 内容 | 为什么这个顺序 |
|---|---|---|
| 第 1 批 | 12（免转存降级，只做分类与日志）+ 11（门禁硬失败） | 小、安全、马上减少「转存失败就整批跳过」的哑火 |
| 第 2 批 | 1（日志入口收敛，分 4~6 步） | 后面所有排查都靠日志，先把它弄干净 |
| 第 3 批 | 2（HistoryStore 落盘合并窗口） | 直接减轻「切待续列表卡」 |
| 第 4 批 | 5 → 4（先拆续传方法，再合并四份取链） | 4 依赖 5 的产物 |
| 第 5 批 | 6、7 的最小第一步（各抽 1~2 个纯逻辑类） | 大手术的探路，风险可控 |
| 长期 | 8（空 catch 按目录推进）、10（UI 宿主）、3（`_settings` 快照） | 机械活，穿插做 |

---

## 五、我不确定的地方（需要回代码/真机核对）

1. `ResumePendingBatchAsync` 的实际行数：台账写 489，我数到约 610（1532–2140），需要确认是**增长了**还是当初统计口径不同。
2. `_settings` 的 395 处里，哪些字段属于「运行态」—— 我按名字推的（`Who`/`Cookie`/`Threads` 这类），需要逐字段核对写点。
3. 夸克/UC 免转存接口（`get_share_link_download_url`）对哪些文件有效 —— 没有抓包证据。
4. `HistoryStore` 的保存频率到底有多高 —— 没有真机计时，只有代码推断。
5. 空 catch 的 421 处里，`Dispose/OnClosed` 类占多少 —— 上面写的 33 是按 Top 方法数估的，不是精确统计。

---

## 六、审计智能体回填（2026-12-04）

这一节是 5 个只读审计智能体（日志入口、五段取链、续传拆分、`_settings`、大类拆分）的结论摘要。每条都被我回代码抽查过；与上文冲突时**以本节为准**，因为本节带更细的行号。

### 6.1 日志三入口（智能体 23）

**结论**：三条入口其实已经是同一根管子的三个包装 —— 所有路径最终都汇到 `EnqueueLog`（`MainWindow.Download.cs:98`）。所以收敛**不需要碰 394 个调用点**，只需要把 `EnqueueLog` 里的隐式策略拆成 Core 里的纯函数 + 一个有状态的 `LogHub`，三个入口退化成「构造日志记录的适配器」。

**它还查出 5 条旁路**（这些才是「日志为什么对不上」的根源）：

| 旁路 | 位置 | 后果 |
|---|---|---|
| `App.LogSink` 未处理异常 | `MainWindow.xaml.cs:857` → `EnqueueLog` | 绕过 `Log()` 的去重 |
| `AppendEngineDebugToDisk` | `MainWindow.Log.cs:392-421` | 直写 `LogStore`，不进 `_logAll`（诊断包里看不到引擎调试行） |
| 7 个静态 `Action<string>` 出口 | `MainWindow.xaml.cs:935-967` | 全部落到 `Log`/`LogDetail`（这条没问题） |
| `DiagProbe.Sink` | `MainWindow.xaml.cs:752` → `LogDetail` | 卡顿/慢操作/资源 |
| 存储类直写 `LogStore`（**无脱敏**） | `AdvisorStore.cs:135`、`FavoriteStore.cs:198`、`HistoryStore.cs:289`、`App.xaml.cs:136`、`H2Bench.cs:62/92/93` | 绕开脱敏与级别前缀；目前只在失败路径触发 |

**两个去重窗口不一样**：`Log` 是 45 秒，`LogFromWorker` 是 8 秒（`Log.cs:148` vs `:80`），而且 key 上限 2048 只有 `Log` 路径有 —— 收敛时必须显式决定「worker 侧要不要也加 2048」。

### 6.2 五段取链（智能体 24）

**结论**：五段实现里真正因协议不同**不能**合并的只有两件事 ——「一次请求装几个 fid」和「分享凭证要不要重解析」；其余重试、退避、超时、缓存、失败归因、并发、空结果判定都是同一件事的 3~5 份拷贝，已经分叉出 **8 处不同行为**，其中 3 处是真问题。

**已修**：「45 秒预算不生效」—— `ResumePendingBatchAsync` 里的 CTS 传不进 `GetDownloadAsync`，而夸克会话 HttpClient 是 `Timeout.InfiniteTimeSpan`（`QuarkSession.cs:133`）。本轮已把 ct 一路传到请求层并合流（提交 `f7a95c3`）。

**待修（清单）**：
1. `FetchBatchAsync` 没有 ct 参数（`Download.cs:2196`），批量取链不受调用方取消控制；
2. `RefreshLinkAsyncForPending`（`Pending.cs:2210-2345`）完全没有超时，而且把取消吞掉（`P:2344`）；
3. 两套退避序列不同值（`Download.cs:2050` 的 `[0,800,1600,3000,5000]` vs provider 内部 3 次重试）；
4. 失败归因文案三套，同一个「没拿到 download_url」有三个说法。

### 6.3 `_settings` 快照（智能体 26）

**结论**：46 个字段被真正读、267 个读点，但**能进快照的只有 14 个**（全部是「只有设置页会改、且下载中已被设置锁锁死」的配置项）；另外 32 个是凭证/身份/冷却计数，快照一定会让界面和请求拿到旧值。

**四类绝对不能快照**：
- 凭证 12 个（`Cookie`/`UcCookie`/`AliyunRefreshToken`/`AliyunAccessToken`/`XunleiPanToken`/`XunleiRefreshToken`/`XunleiWebRefreshToken`/`XunleiCaptchaToken`/`AliyunDevicePrivateKey`/`AliyunDeviceId`/`XunleiDeviceId`/`XunleiWebDeviceId`）—— 3 小时（`__puus`）或 2 小时（迅雷 pan_token）就轮换，快照会让请求 401；
- 身份 8 个（`Who`/`AvatarUrl`/`WhoAccountKey`/`CurrentAccountKey`/`ActivePanKind`/`LastBrowsePanKind`/`AliyunUserId`/`XunleiWebSub`）；
- 冷却计数 3 个（`XunleiRefreshFailStreak`/`AliyunRenewFailedTicks`/`XunleiRenewFailedTicks`）—— 快照会让「别再试了」失效；
- 启动期 1 个（`OutDirFallbackFrom`）。

**四个捕获点，少一个就「改了不生效」**：启动（`xaml.cs:1036` 之后）、`ApplySettings` 末尾（`Settings.cs:954`）、`OnMaxTotalSpeedChanged`（`Settings.cs:733`，**它不走 ApplySettings**）、`OnSpeedTierChanged`（`Settings.cs:630`，**也不走**，而且会就地夹 4 个 per-pan 值）。

**它顺带查出的真 bug（已修）**：`OnMaxTotalSpeedChanged` 只改内存不落盘 —— 见提交 `e2b940c`。

### 6.4 对我上文数字的更正

| 上文写的 | 实际 |
|---|---|
| `_settings` 395 处直读 | 365 处引用（267 读 + 98 写），46 个字段被读 |
| 四份取链实现 | 五段（还有 `OwnLinksForKindAsync`，`Download.cs:2581`） |
| 日志入口都在 `MainWindow.Log.cs` | 汇聚点在 `MainWindow.Download.cs:98` 的 `EnqueueLog` |
| `SpeedTier` 天花板 2048/4096 | 实际 512/1024/3000（已改注释，提交 `e2b940c`） |

### 6.5 拆分边界（智能体 27）

**三个数都不对**（按实测改正，上文已同步）：

| 项 | 旧说法 | 实测 |
|---|---|---|
| `MainWindow.xaml.cs` | 约 1905 行 | **2041 行** |
| partial 数 | 12 个 | **22 个** |
| MainWindow 总量 | 约 2 万行 | **24575 行 / 494 方法 / 165 字段** |
| `DownloadService.cs` | 3888 行 | **4013 行 / 57 方法 / 27 字段** |

**为什么拆了 22 个文件还是拆不动**：`MainWindow.xaml.cs` 里 966 行是注释、727 行是代码，主体是 **98 个字段声明 + 493 行构造函数**。也就是说，它几乎不承载逻辑，承载的是**状态**；按方法拆 partial 拆的是方法，状态没动。

**三个「谁都改」的公共可变状态**（拆不动的根因）：
1. `_settings`：18 个文件读、**10 个文件就地改**，394 处属性访问里 **100 处是赋值**；
2. pan/share 上下文簇：11 个字段、8 个 partial 共同读写，本质是「当前浏览哪家 / 当前分享属于哪家 / 当前登录是哪家」三个维度混在 11 个字段里，**没有类型**；
3. `_pendingLightSig` / `_pendingSuppress`：声明在 `xaml.cs`，却被 `Download.cs`、`Tasks.cs`、`Pending.cs` 三处直接改 —— 典型的「partial 之间隐式依赖」，编译器不报错。

**依赖链与 AGENTS.md 不一致**（需要你知道）：`AGENTS.md:12` 写的是 `Core ← DownloadEngine ← Providers ← Application ← GeZi`，但 csproj 实测 `GeZi.Application`、`GeZi.DownloadEngine`、`GeZi.Providers` **各自只引用 Core**，三者是兄弟关系。这直接决定「抽出来的类放哪个项目」。我没有改 AGENTS.md（那是你的铁律文件），先记在这里。

**最小第一步（推荐）**：只抽「纯数据/纯判定」，不动 UI 结构 —— `ThreadAllocator` 已抽；接着抽 `PendingSourceRules`、`RetryDecision`、`ShareUrlRules`。每抽一个，`MainWindow` 里只留一行转发。

### 6.6 续传拆分（智能体 28）

**段落地图**：602 行切成 18 段（S1 前置门 → S18 finally），每段的起止行号、依赖的局部变量、是否 await 都列了。三个结构性事实：

1. **45 秒是单条超时，不是整批**：`using` 从 1628 包到 1965，catch 在外，所以一条超时只跳一条；
2. **线程落点不一致**：1836 是全方法**唯一**没有 `ConfigureAwait(false)` 的 await，夸克/UC 自有分支之后的代码跑在 UI 线程，其余三个分支在线程池；
3. **`captured`（1958）是冗余的**：C# 5+ 闭包捕获不会串，删掉不改语义。

**真正的难点是三个耦合**：
- `p` 是**可变落盘记录**，五个分支都会写它（PwdId/Passcode/StartFid/Stoken/Token/Size/ResumeHint）—— 抽方法时若克隆或按值传，写回就丢，而且只在**下次重启**才暴露成「又要重新解析分享」；
- `client` 是**跨任务、所有权不明**的可变引用（借来的不能 Dispose；1754 自建的既没进缓存也没人 Dispose）；
- `alloc` 是**按原下标的位置契约**（改成遍历「成功列表」会整体错位，正是 2026-11-02「只剩 4 路」那个 bug 的形态）。

**方案**：两个对象而不是一个大 ctx —— 批次级 `ResumeContext`（Tasks/PreAlloc/Client）+ 单条 `PendingResolve`（Url/Size/FailWhy/FailLogin/AccHint/NeedReparse/Skip/Cached）。不变式（今天成立，可作断言）：**每条任务恰好落在 {Jobs, Skipped, NeedReparse} 之一**，守恒日志 `Jobs + Skipped + NeedReparse == Tasks.Count`。

**迁移 5 步**，从第 2 步开始能加断言（`ResumeRoutePolicy` 纯函数，16 组真值表）；第 3 步起是函数级搬运，只能靠真机 + 守恒日志。

**它指出的一个已存在文案漂移**（我本轮改动带来的副作用，记录在案）：`f7a95c3` 之后，夸克自有网盘的 45 秒取消会被 `QuarkClient` 转译成 `QuarkApiException`，用户看到「请求已取消（上层超时或终止）」，而不是原来那句「45 秒无响应」。两条都诚实，但文案不统一，下次改文案时一起收。

### 6.7 两套取链收敛（智能体 29）

**结论与直觉相反**：**Adapter 不是收敛目标**。

- Adapter（`QuarkProviderAdapter`）并不是它注释里写的「只做字段翻译」—— 列分享、取分享直链、探测、删除四个能力都在它里面自己编排网络调用；真正的字段翻译只占一小段。
- **生产主链路根本不走 Adapter**：夸克/UC 的分享解析、目录翻页、批量取链、换链、续传全部走 `ShareClient`/`_client`（`QuarkClient`）；`_panProvider` 对夸克/UC 恒为 null。Adapter 唯一活跃的生产路径是「解析历史/收藏夹时的探测」。
- 所以实际是**三层**：Adapter 编排、`QuarkClient` 网络原语、`MainWindow` 取链编排（重解析在 `Download.cs:2979`，不在 Client）。
- **正确方向是向下收敛**：把编排下沉到 `QuarkClient`，Adapter 变薄；**不要**反过来让 UI 改走 Adapter —— 那会丢掉 5 轮重试、自动重解析、45 秒预算和任务上下文。

### 6.8 无窗口 UI 宿主（智能体 31）

**结论：可行**，但「无窗口」要精确定义为「构造 `MainWindow`、永不 `Show()`」。构造函数里没有任何一行依赖 HWND；它需要的是 STA 线程 + 加载了 App.xaml 资源的 `Application` + 跑起来的 `Dispatcher`。依赖 HWND 的都在 `Loaded` 里（托盘、圆角、续传弹窗、更新检查），三个场景都不触发。

**一个硬阻塞**：`OnTaskDeleteLocal` 无条件弹模态 `AppDialog.ShowDialog`（`MainWindow.Tasks.cs:935-942`）—— 不把这个确认框抽象成可注入的委托，无窗口宿主一进「删除」场景就卡死。

**下一步**：先把确认框抽成 `Func<..., bool>`（默认真弹框，宿主注入恒 true），再建 `tests/GeZi.UiHost`，三个场景（入队 3 个 / 取消 1 个 / 删除 1 个），退出码 0/非 0 约定。
