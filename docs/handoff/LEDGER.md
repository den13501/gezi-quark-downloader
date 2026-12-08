# 68 条任务台账（2026-12-04 重建，唯一权威）

> 为什么有这份文件：早先的 68 条清单只存在于对话里，上下文压缩后编号正文丢失；用户明确指出
> 「做任务前要先写记忆文件」。本文件把 68 条（+T69）逐条落账，**状态以代码为准**，不按记忆。
>
> 状态口径：`✅ 完成` = 代码已在且自检/读码有据；`◐ 部分` = 主机制在、子项缺；
> `❌ 未做` = 代码里没有；`—` = 已撤销/已并入。
>
> 每条的状态都对应一次 `git`/`grep` 核对（2026-12-04，HEAD `0c41241`）。

## 一、总账

| 状态 | 条数 |
|---|---:|
| ✅ 完成 | 53 |
| ◐ 部分 | 4 |
| ❌ 未做 | 7 |
| — 撤销/并入 | 6（T13/T22/T41/T42/T46/T47） |
| 合计 | 68 行（T01–T69，其中 T25 并入 T12 不单列） |

**待办 = 7 未做 + 4 部分 = 11 条；另有 T70/T71 两条已完成。**

> 计数用 grep 复核：`grep -c '^| T[0-9]* |.*| ✅ |'` 等三条命令，与上表一致。

## 二、P0 致命（12 条）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T01 | 打包门禁 | ✅ | `package_release.py`：h2 五依赖 `required=True`、mtime ≥ 源码、bindingRedirect 目标齐全、同名包 WARN、参数门禁告警；mtime 门禁反向实测 exit=1 | deploy.py 清目录未做（脚本在仓库外，且整目录清会误删用户 config，白名单覆盖更安全） | 删一个 DLL / 用旧 bin 打包 → 非 0 退出 | 低 |
| T02 | 空间判定扣已落盘 | ✅ | `CheckSizes(ResumeState)` 用 `ReceivedBytes`；`MainWindow.Tasks.cs` 用任务行 `Done` 扣减 | — | 纯函数 + 真机续传不误报 | 低 |
| T03 | 目录降级 | ✅ | `OutDirFallbackFrom` 记录来源、可写时切回；本轮补 `OutDirFallbackRules.Pick`（可写 → 剩余 ≥1GB → 空间查不到则放行），候选循环改调它（`53dac49`） | 降级前确认→**不做**（用户 2026-12-05 拍板：兜底弹框会打断批量下载）；「不写回 OutDir」保持现有自愈链路（落盘 + `OutDirFallbackFrom` 下次启动切回），本轮不动 | 只读目录、小盘各一次 | 低 |
| T04 | 未观察异常兜底 | ✅ | `FinishBatchAsync` 整体进 try；`UnobservedTaskException` 调 `SetObserved()` | — | 注入必抛任务不崩 | 低 |
| T05 | Watcher 异常落状态机 | ✅ | `SetException` + `ForceResume` 已有；新增 `StreamFaultKind`（Write/FlushTimeout/Unknown），写线程异常标 Write | — | 写盘时把文件设只读（未真机） | 中 |
| T06 | 续传快照循环 | ✅ | `StartResumeSaver` 每轮 try/catch，连续 3 次失败停并记日志 | — | 模拟 IO 异常 | 低 |
| T07 | 刷盘超时 | ✅ | 新增 `FlushTimeoutException`：收尾刷盘（force）超时即失败，已故障时带内层异常；周期刷盘仍只告警 | `ForceResume` 未收敛到只留取消路径（见备注） | 慢盘注入（未真机） | 中高 |
| T08 | `actualLen == -1` | ✅ | `FusionDownloader.TryFileLength` 返回 -1 判失败 | — | 文件被占用时下载 | 低 |
| T09 | 并发预算 | ✅ | `ConcurrencyBudget` 纯函数（标准档自动：min(CPU×64, 内存GB×64) 夹 [64,256]；输出/超载档跟用户档位 1024/3000）+ `DownloadScheduler` 全局在飞池（至少 1 条、拿不满退网盘租约、finally 分开归还）—— `8bcf9c4`、`a7a737e` | 无（已实现） | 真机下载看「全局预算只给得出 N 条」日志 | 中 |
| T10 | ResumeGuard | ✅ | 三关齐：① 快照存活＝`FileResumeStore` 的 temp + `FileOptions.WriteThrough` + `Flush(true)` + 一次 `File.Replace`（读码确认）；② 计划签名＝本轮修真缺口：共写 `Chunk.Position` 是「已入队」不是「已落盘」，原来先刷盘再读 Position，刷盘期间推进的字节会进快照 → 下次跳过没写过的区间；改为**锁内先拍位置 → 再刷盘 → 按连续前缀裁剪**（`ResumeSnapshotPolicy`），并加「暂停期间不做周期保存」「共写刷盘失败本轮不保存」；③ 失败可续＝4.4.5 已有 `ResumeGuard.ValidatorUsable`（validator 探测不到时用本地 SourceKey 裁决），未重复实现 | 真实下载→强杀→续传→哈希比对 | 删文件/改线程数/杀进程 | 中 |
| T11 | 同路径互删 | ✅ | `HasOtherLiveTaskForDest` + `KeepLocalFiles`，只摘行不动磁盘 | — | 两条同 Dest 任务 | 低 |
| T12 | 同步等待 | ✅ | `ThrottledStream` 已改真阻塞；本轮修掉两处真死锁：① `DownloadPackage.Flush()` 的 `FlushAsync(force:true).Wait()` 会捕获调用方同步上下文 → 放线程池执行再取结果；② `AbstractDownloadService.Clear()` 的 await 同样捕获上下文，而 `Dispose` 用 `Clear().Wait()` 同步等 → 改全链 `ConfigureAwait(false)`、Dispose 先取消 + `Task.Run(Clear)` + 2 秒上限、finally 只在真拿到信号量时才 Release。`Flush()` 保留 Obsolete 标记未删（外部可能调用） | 限速下载 + 删任务各一次 | 编译 + 一次限速下载 | 中 |

## 三、P1 现场高频（16 条）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T13 | 并入 T10 | — | — | — | — | — |
| T14 | 停滞先换链 | ✅ | `LinkStalledException` + Fusion 单独一次停滞换链配额 | 真机断网复现 | 断网 6 分钟 | 中 |
| T15 | 链龄预换 | ✅ | `DownloadJob.UrlIssuedUtc` + `NeedsLinkRefresh`（75% TTL），自检 6 条 | 真机排队验证取链次数 | 并发压 1 排 3 个 | 中 |
| T16 | 总速度排除收尾 | ✅ | `MiniWindow.xaml.cs`、`MainWindow.Tasks.cs` 按 `Phase` 过滤 | — | 收尾阶段总速度归 0 | 无 |
| T17 | ObjectDisposed 分类 | ✅ | `ObjectDisposedException` 独立 catch（取消直接抛、非取消重建连接）；**本轮修掉真正的预算泄漏**：`when (Chunk.CanTryAgainOnFailover() && error.IsMomentumError())` 把有副作用的一侧放在左边，参数错/磁盘错/取消也会先吃掉一次重试预算再被判为非动量错误抛出 —— 真正需要重试时额度已耗尽。改为 `error.IsMomentumError() && Chunk.CanTryAgainOnFailover()`（先纯函数判类型，再消耗）。自检 `informal.*` 2 条钉死短路语义 | 读超时是否计入零进展熔断未改（`ContinueWithDelay` 记账属重试环核心，风险高于收益） | 单测异常分类 | 低 |
| T18 | 取链回 UI 线程 | ✅ | 读码确认换链回调不碰 UI 线程亲和对象：`Log`/`LogDetail` 走 `ConcurrentQueue`（`MainWindow.xaml.cs:1231`），`_linkCache` 内部加锁，任务上下文一律用 `item` 快照（`RefreshLinkAsync` 已按任务取 PanKind/PwdId/Stoken）。唯一捕获上下文的入口 `GetOwnLinksAsync` 用 `ConfigureAwait(true)` | 真机：下载中切页/切网盘/解析新分享，看日志有无跨线程异常 | 取链时切页/刷新 | 低 |
| T19 | guest 路由 | ✅ | `PanLoginGuard.RequireLogin` 已接入夸克 10 个自有/转存入口与 UC/阿里/迅雷的自有直链/删除/列目录入口；分享取链（GetStoken/ShareDetail/GetShareDownload）原样不动。**本轮补最后一处**：`TransitClient` getter 在 `CookieStr` 为空时返回 null（原来把游客客户端交出去，只在服务端吃 401，上层还得从 401 反推「其实没登录」） | 登录迅雷下 UC 分享各一次（真机） | 登录迅雷下 UC 分享 | 中 |
| T20 | 去重记 Skipped | ✅ | `JobState.Skipped`，不计失败、不亮重试、页签「失败/跳过」 | — | 同文件连点两次 | 低 |
| T21 | 自己的分享 | ❌ | Provider 侧**没有解析 owner** 的字段（`QuarkClient` 全仓无 owner_id） | 需真机抓一次分享详情响应确认字段名，否则写了也只是猜 | 下自己的分享 | 低 |
| T22 | 撤销（脱敏已修） | — | `LogRedactor` 已修 | — | — | — |
| T23 | Skip 文案 | ✅ | 判定收敛为 `VerifyDecision`（`VerifyFacts`/`HashProbe`/`Decide` 判定表），修掉三条真缺陷：① 算不出摘要被当成「哈希不一致」→ 会把 SourceKey 记进 `Md5Untrusted`，该源文件**以后永远跳过全量哈希**；② `Skip` 的 `Ok=true` 让「未校验」冒充「通过」，且 `verify.Message` 从不入日志；③ 长度完全不参与校验。新增 `VerifyOutcome.Verified`（= Ok && !Skipped && !HashMismatch）作为「能否显示已校验」的唯一判据、`HashExpectation.ExpectedLength`。11 条断言 | UI 侧把 Verified/Skipped 分别显示出来（`DownloadService.cs` 成功路径需按三态记日志）；「<1MB 强制全量哈希」未做 | 无哈希网盘下载 | 低 |
| T24 | 清理未完成任务 | ✅ | `MainWindow.Pending.SweepOrphanResumeFiles`：启动后后台扫当前下载目录**顶层**的孤儿 `.geziresume`（无对应任务 + 满 30 天）→ 先逐条写日志 → `RecycleBin.TryDelete` 移入回收站；已知任务在 UI 线程先快照 | 未真机（需造一个 30 天前的孤儿记录） | 低 |
| T26 | UI 线程 Sleep | ✅ | 审计结论：Browse/Download 在 `Task.Run`/后台线程，FragmentMerge 在合并线程，全仓**唯一**一处 `Clipboard.SetText`（`MainWindow.Browse.cs` 的 `TryCopyToClipboard`）在 UI 线程。**不能异步化**：WPF 剪贴板是 STA 线程亲和的，放线程池会抛 `ThreadStateException`；120ms 是「剪贴板被别的进程独占」时的重试上限，属正常分支，且已有 try/catch 返回 false 让调用方换提示 | — | 断网重试界面不卡 | 低 |
| T27 | 存储保存 | ✅ | 新增 `Core.Support.AtomicFile`（唯一临时文件 + Flush(true) + 一次 Replace/Move），`AdvisorStore`/`FavoriteStore` 改用它并把 `Save` 改成返回 bool，失败写 `LogStore`。这两处原来**写盘失败完全静默**：只读目录/磁盘满时界面说「已收藏」，重启全没。`HistoryStore` 保留自己的加密流程不动（它已经是对的，不为了统一去动正确代码） | 目录只读时保存看日志 | 目录只读时保存 | 中 |
| T28 | async void | ✅ | 前 5 处核查完毕，均有异常保护：`OnCapacityTick`（try/catch）、`LoadMoreItems`（try/catch/finally）、`EnterFolder`→`LoadDirAsync`（内部 try）、`RunJobs`→`RunJobsCoreAsync`（内部 try）、`ValidatePanSessionsAsync`→内部 try。剩余 27 处全部是事件处理器形态，归入 T40 的逐类标注 | 断网逐个点一次看是否崩 | 每个事件断网触发一次 | 低 |
| T29 | manifest 版本 | ✅ | `app.manifest` → 4.4.5.0 | — | 产物版本信息 | 无 |
| T30 | 手册版本 | ✅ | `使用手册.md` → v4.4.5 | — | 目视 | 无 |

## 四、P2 一致性（12 条）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T31 | tag/STATE/记忆 | ✅ | 本地 tag `v4.4.5`、`STATE.md` 重新生成、记忆第 86 篇 | — | 目视 | 无 |
| T32 | 分片数口径 | ✅ | 快速校验分片数改用 `coverage.Message`，不再两处各算 | — | 同一次下载两行日志 | 低 |
| T33 | 取链错误文案 | ✅ | 401/403/404/412 已有；新增 23018 文案（不武断定性）；原始 detail 由 `OnJobUpdate` 记进日志 | 每种错误真机各造一次 | 低 |
| T34 | h2 池在途 | ✅ | `FusionDownloader` 传给 `SetTargetStreams` 的从「设置上限」改成 `eff`（实得并发，已经过网盘租约 + 全局预算两层夹取），池容量自然从预算推导（`1173ffe`）；在途最少优先与 20 秒在途分布日志为既有实现 | 无（已实现） | 真机 h2 下载看「连接数」与实际在途是否匹配 | 中 |
| T35 | 迅雷续期终态 | ✅ | `Settings.XunleiRefreshFailStreak` 持久化；只在 HTTP 400 / invalid_grant 计数，连续 2 次停止自动续期并提示重扫码；续期成功或登录有效归零 | 未真机（需一条被吊销的刷新令牌） | 低 |
| T36 | WebView2 释放 | ✅ | `WebLoginWindow.OnClosed` 已经在关窗时 `_web.Dispose()` 并置空（读码确认）；数据目录按设计保留 | 开关登录窗 10 次看进程数（未真机） | 中 |
| T37 | 网盘容量提示 | ✅ | `MainWindow.Download.NoticePanCapacityShortfall`：容量已查到且不够时日志+灵动岛提示「必要时自动走免转存」，不改路径、查不到就沉默 | 未真机（需小容量账号） | 低 |
| T38 | 刷新图标 | ✅ | `TextSecondaryBrush` + 描边 1.5 | 未截图验收 | 目视 | 无 |
| T39 | 手写信号量 | ✅ | 手写信号量早已清零；本轮补上缺的那半——不变量断言：`ChunkPlanInvariants`（升序/不重叠/首尾相接/首片起点/末片终点/各片之和==总长/空表空片）+ `StorageInvariants`（写入偏移在文件内、`_flushed`/`_pendingBytes` 不越界）。接线到 `ChunkSplitter` 两个出口、`SequentialFileStorage.WriteAsync`、`SharedFileStorage.WriteAsync`，`[Conditional("DEBUG")]` 使 Release 调用点整个消失。11 条断言（2 条证不误报、9 条证能抓错） | Debug 配置跑一次真实下载，看有无误报 | 并发压测 | 中 |
| T40 | 空 catch 审计 | ✅ | 账号查重两处裸 catch 已改 `WriteAccountErrorLog`；新增 `tools/audit_empty_catch.py`（可重复运行、无副作用），在 4.4.5 树扫出 **412 处**无日志/无注释的空 catch（GeZi 308 / DownloadEngine 55 / Providers 25 / Core 12 / Application 11），Top 方法 Dispose 18 / MainWindow 9 / Save 8 / OnClosed 8；逐类判断在 `docs/handoff/SUBAGENT-4-REPORT.md` | 脚本可随时重跑；逐处补日志按需再做 | 抽样 | 低 |
| T49 | 23018 语义 | ❌ | — | 真机抓包确认语义 | 两种场景各一次 | 低 |
| T50 | 迅雷双轨 | ❌ | — | 网页轨默认关、双轨探活、失败回落 | 真机 A/B | 高 |

## 五、参考项目（10 条，4 条已并入）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T41 | 并入 T02 | — | — | — | — | — |
| T42 | 并入 T09 | — | — | — | — | — |
| T43 | 收尾放宽抢占 | ✅ | 判据最终用 `SlowWatchdog.ShouldReconnect(bps, 剩余字节, 重连成本)`——**剩余字节本身就是最准的尾部信号**，比原方案的「剩余可领片 ≤2」更直接；`EndgameNow` 再用更低的 `EndgameReconnectCostMs` 让尾部换链更便宜。原方案要的分片数在分片层拿不到，强行传进去属于改契约、收益不成比例，故不采用 | 25GB 尾部观测（真机） | 25GB 尾部观测 | 低 |
| T44 | `__pugs` | ✅ | 读码确认**框架层已自动满足**：`QuarkSession` 用 `CookieContainer`（`_jar`）且每次请求 `CookieContainer = _jar`，服务端 Set-Cookie 下发的一切（含 `__pugs`）自动收下，`CookieStr => BuildCookieString()` 实时读；下载侧 `DownloadCookie`/`CookieProvider` 也从它取 → 取链与下载天然同一批 Cookie，无需额外「绑定/复用」。全仓生产代码 0 处显式 `__pugs` 引用，也不需要 | 未登录公开分享是否要求它，只能抓包确认（当前实现下会自动带上） | 未登录下公开分享 | 低 |
| T45 | 分片 SHA-256 | ◐ | 原方案确认无落点（共写直接 seek 随机写，无合并阶段；预分配让长度恒等于总长，长度判据是瞎的）。替代实现：`ChunkWriteLedger`（写入区间并集）+ `CompletionAudit`（Complete/Incomplete/Unknown 三档），两个 Storage 都实现 `BuildCompletionAudit`；FusionDownloader 收尾调用，**只记日志不判失败**——账本记的是「落盘层接受了」不是「已落盘」，直接判坏会把正常文件判成坏 | 等真机证明零误报后再决定是否升级为判据 | 25GB 文件看尾部 | 低 |
| T46 | 并入 T10 | — | — | — | — | — |
| T47 | 合并不删片 | — | 撤销：共写无合并阶段 | — | — | — |
| T48 | 诊断包 | ✅ | `PackRedactor` 深脱敏 + `summary.txt`/`manifest.json`（逐文件 SHA-256）；自检 `pack_redact.*` 7 条 + `diag.redacted_*` 3 条 | — | 故意写 `E:\` 路径进日志（已断言不出现原文） | 低 |

## 六、历史修复审计（12 条）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T51 | 换链策略定稿 | ✅ | 策略已收敛到 `Core.Support.PanHealPolicy`（四家统一换链 + 各自掉速下限），`panheal.*` 共 8 条断言覆盖动作/阈值/顺序/理由 | 迅雷 503 对照（未真机） | M |
| T52 | 顺序写残留 | ✅ | `FragmentMergeStorage` 类注释、`DiskMedia` 入口注释已写「产品不调用」；本轮修掉最后一处自相矛盾的文案——切下载目录的弹窗仍写「落盘方式：共写（先按大小预分配…）」，而落盘方式早已下架成恒共写、设置页无对应控件，这句会让人以为「是不是有个模式没设」。改为「写入方式：自动，按文件大小分段写入（不需要选择模式）」 | 目视弹窗 | 目视 + 自检 | S |
| T53 | h2 参数定稿 | ✅ | `H2ChunkTransport.MaxConnections` 从常量改成可配置属性（默认 48 = 原值，夹 [2,64]）；配置项 `Settings.H2MaxConnections`（老配置 0 → 48）；宿主在 `RebuildPolicy` 注入。提交 `ea25820` | 无（已实现） | 单测已覆盖；真机一次下载确认池日志 | M |
| T54 | 限速策略定稿 | ✅ | 诊断包新增「全场限速 / 慢连接下限（四家）/ 机械盘并发上限」三个生效值；已撤销的限速分支未再动 | 未真机（导出一次诊断包即可看） | S |
| T55 | 终结器验收 | ❌ | — | 拔盘复现「报错重试」并记录 | 真机拔盘 | S |
| T56 | 补 9 个零覆盖断言 | ✅ | 已覆盖 3 类（h2 公式 5 条、换链上下文 6 条、限速）；本轮逐项核实剩下 5 项：**ResumeHint 落盘**已实现（`PendingTask.ResumeHint` 写入 + 续传列表显示）、**日志三级**已实现（简单/详细/仅诊断包，`IsDiagnosticOnly` 前缀判据）、**CI 门禁**由 T01 的 `verify_zip_package` 覆盖（清单+时间戳，实跑 25 项通过）、**终结器**由 `SafeFileStream`/`ConcurrentStream` 的「终结器不抛」写法保证（相关断言在 `stream.*`）、**一次全断**属事件流行为，只能在真机断网复现 | 断网一次全断的现场（真机） | 自检 | M |
| T57 | 集成宿主 | ◐ | **无 UI 部分已具备**：`GeZi.SelfTest.exe pan-probe <kind> <分享链接> <凭证> [验证码token]` 是真实账号的端到端探针（识别 → 客户端就绪 → 能力 → 列目录 → 取直链，退出码 0/2/3/4/5 分级），不依赖 WPF、可直接在 CI 里跑 | **UI 部分**要引用 `src/GeZi`（WPF）做最小 STA 宿主，才能在无窗口环境里驱动「解析 → 入队 → 下载」整链；这需要真机跑通一条，否则写了也没人验证 | 跑通一条 | L |
| T58 | 记忆修正 | ✅ | `MEMORY-INDEX.md` 重写「已过期」表：D1–D11 全部按代码改写，并立「只写类名.方法名、不写行号」规矩 | — | 逐条 grep（audit 报告为据） | S |
| T59 | 注释修正 | ✅ | B1 登录文案、B2 `DiagRow`、B3 菜单文档、C1/C2 已核 | — | 逐条对照 | S |
| T60 | ROUNDS 重排 | ✅ | `ROUNDS.md` 顶部加「读法」：文件顺序≠时序、四档验收取值、24 条待重验指向；未物理重排（重排无信息增益） | — | 目视 | S |
| T61 | 验收规矩 | ✅ | 新增 `docs/handoff/ACCEPTANCE.md`：A/B/C 三级、四种不许、回滚办法 | — | 流程检查 | S |
| T62 | 参数门禁 | ✅ | 新增 `tools/param_gate.py` 并接进 `package_release.py`（默认告警，`--strict` 可硬拦） | — | 对 v4.4.5..HEAD 实测 0 命中、c7acf0a..HEAD 正确识别 | S |

## 七、账号专项（6 条，T63–T68）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T63 | 账号身份判据统一 | ◐ | `AccountIdentity` 已是唯一判据（aid/pus/uid/ctk 稳定，dev/raw 不可比）；本轮修 `LiveCookieFor` 缺 `Comparable` 守卫——它会让 raw/dev 老指纹把「没换账号」判成未登录 | 真机验证：同账号续期后续传、换账号续传两条路径 | 换账号续传 | 中 |
| T64 | 换账号后续传判据 | ✅ | 读码确认已具备：`PendingInfo.AccountTag` 建任务时打标；`CheckAccountMismatch`（Pending.cs:2502，调用点 1561）比对当前指纹，`AccountIdentity.Comparable` 只让同类可靠身份判死，不一致时给出「换回原账号或重新下载，进度都在」的人话 | 真机：换账号续传看提示是否准确 | 换账号续传 | 中 |
| T65 | 凭据与直链加密落盘 | ✅ | 审计完成（`docs/handoff/SUBAGENT-4-REPORT.md`）：账号 Cookie / `GeZi.config.xml` 9 个凭证字段 / `state.json` 的 Url·Token·Stoken·Passcode 全是 DPAPI CurrentUser + `%LOCALAPPDATA%/GeZi/secret.key` 额外熵，换机/换用户解不开。**明确明文两处**：`HistoryStore.cs` 的 `PendingTask.ShareUrl`（注释说含提取码，但 EncryptSecrets 只加密 4 个字段）、`GeZi.favorites.json` 的 Url/Passcode（全文件 0 处 SecretProtector）。另：WebView2 `profile-*` 目录按 Chromium 常规明文存登录令牌，是为自动续期故意保留 | 两处明文要不要加密是产品决策（加密后换机读不出提取码，用户得重填） | 换机解密 | 中 |
| T66 | 四家登录态校验统一 | ✅ | 新增 `PanLoginState/PanLoginFailure/PanLoginClassifier/PanLoginGuard`：判据优先级「验证码 > 超时 > 网络 > 限流 > 401 > 412 > 403 > 5xx > 业务 401 > 明确失效文案」，只有 HTTP 401 / 业务 401 / 阿里 invalid_grant 算 Expired，412 风控/429/5xx/验证码一律 Unknown。四家 ValidateAsync 逐点写入；夸克心跳只有 NeedsRelogin 才计数；`MainWindow.Account.cs` 失败分支改成「Expired 才提示重登，其余提示稍后重试并保留凭证」。18 条断言 | 四家各真机断网/换号验证一次 | 四家各一次 | M |
| T67 | 多账号并存 | ✅ | ① 存储层按 `accounts/{kind}/` 分目录；② 下载续期侧：`LiveCookieFor` 账号切走后按指纹回 `AccountStore` 取该账号自己的 Cookie（`TryCookieFromAccountStore`），不再把「切了账号」报成「登录已失效」；③ **本轮补取链侧**：`TryBuildClientForAccount` 在「确实是另一个账号且档案还在」时用该账号 Cookie 建临时客户端取链，同账号/算不出/没档案一律返回 null 走原路径（零副作用），临时实例由现有 `IsBorrowedQuarkClient` 判据正确释放 | 真机两账号并行续传各一次 | 两账号并行续传 | 中 |
| T68 | 删号残留清理 | ✅ | ① 删号成功后清 `_linkCache`（缓存链是该账号凭证签的，删号后仍可下；key 只有 fid，换账号会命中旧链）；② 当前账号删除走 `DoLogout` 清配置凭据，`AccountStore.Remove` 会补主账号位；③ **本轮补**：删号后按指纹统计属于该账号的续传任务，日志里明确写「有 N 个任务需要重新登录该账号才能继续」——`AccountTag` 仍刻意不物理清除（清了等于不校验账号，更容易串） | 删号后重启看提示（真机） | 删号后重启 | 中 |

## 八、机械盘（T69，替代已撤销的 T47）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T69 | HDD 参数定稿 | ✅ | 预设 `{8,16,32,64,96,128,192,256,512,1024}`；**默认改为 32**（用户 2026-12-04 拍板，原 128）——`Settings.HddMaxConcurrency` 默认值与回填夹取两处同步，设置页兜底索引从 5 改 2。`HddPresetToIndex` 仍按就近匹配，老配置 128 的不会被动 | 真机拐点确认 32 是否最优 | 同一块 HDD 用 8/16/32/64/128 各跑一次 | 中 |

## 八·补、夸克直链质量（T70）

| 编号 | 任务 | 状态 | 位置 / 已做了什么 | 还差什么 | 验证 | 风险 |
|---|---|---|---|---|---|---|
| T70 | 夸克取链质量 | ✅ | ① `LinkQuality.Score` 增加剩余有效期四档（过期判负 / <10min −60 / 1h–6h +15 / >6h +25）；② `ExpiresUnix` 支持十进制、16 进制 8 位、13 位毫秒；③ 夸克两处快速路径加 `FreshEnough` 闸——有一条链剩余 <10 分钟就不许「入口 1 达标收工」，必须再问入口 2/3；④ `LinkCache.GetLink` 命中时校验链自身剩余量（<60 秒当未命中并清除），防止缓存喂死链。自检 `linkquality.*` 10 条 | 真机对照：同一文件三入口直链的 Expires 分布、命中缓存后是否还 403 | 长任务中途 403 计数 | 低 |

| T71 | 四家换链判据按真实有效期 | ✅ | 引擎原来用**一个固定 TTL（300 秒）**判断「该不该换链」。四家寿命完全不同：夸克/UC 约 300 秒、阿里 `expire_sec` **14400 秒（4 小时）**、迅雷随分享方。后果是**阿里任务每 225 秒白换一次链**（多一倍接口 + 速度掉一截）。现在 `DownloadJob.UrlExpiresUnix` 带上链自身过期时刻（三处构造点填入），`NeedsLinkRefresh` 优先按真实剩余（剩 ≤60 秒必换 / 剩余不足总寿命 1/4 换），没有 Expires 才退回固定 TTL。自检 `linkrefresh.*` 5 条 | 真机看阿里长任务换链次数（应从每 4 分钟一次降到接近 0） | 阿里 4 小时链跑 30 分钟 | 低 |
## 九、10 组对抗里还没定归属的 3 组

| 对抗 | 现状 | 还差什么 |
|---|---|---|
| T47（已撤销）↔ T02/T03 | T47 撤销后只剩「空间 + 目录降级」 | 降级后必须回到 T02 重算空间；要么把降级做成 T02 的入口 |
| T09 ↔ T14/T15 | 换链会重建连接，是否占在飞配额未定 | 换链/停滞换链路径也要申请租约 |
| T56/T57 ↔ T01 | 门禁只管产物，没规定 CI 必须跑集成宿主 | 不做的话 T57 做了也没人执行 |

## 十、下一步顺序（用户已拍板）

0. T59（✅ 已做）→ T58 → T60：只改注释/记忆/文档。
1. T56 → T57：先有验收能力。
2. 集 1：T04(✅) T05(◐) T48 T32(✅) T40 —— 有日志、不崩。
3. 集 2：T02(✅) T08(✅) T45 T03(◐) T23(◐) —— 空间与坏文件。
4. 集 3：T05 → T39 → T07(◐) → T12 —— 卡 99%。
5. 集 4：T09 T43 T51 T53 T54 T14(✅) T15(✅) T16(✅) T34 —— 速度与尾部。
6. 集 5：T10(◐) —— 续传。
7. 集 6：T33 T19 T44 T21 T18 T49 T35 T50 —— 取链。
8. 集 7：T26 T27 T28 T36 T17 T20(✅) T24 T37 T38(✅) T55 —— UI 与真机。
9. 集 8：T01(◐) T29(✅) T30(✅) T31(✅) T61 T62 —— 发布。

## 十一、四家横向覆盖矩阵（2026-12-04 复核）

> 用户点出「每次只想着夸克」。这里把每条关键能力按四家逐格核对，❌ 就是还没覆盖的。

| 能力 | 夸克 | UC | 阿里 | 迅雷 |
|---|---|---|---|---|
| 多入口取链择优 | ✅ 3 入口 + 打分 + 有效期闸（T70） | ✅ 3 入口 + 打分（分享）；自有盘单入口 | N/A（接口只返回一条） | N/A（转存后读文件详情） |
| 直链有效期解析 | ✅ `Expires` 十进制/16 进制/毫秒 | ✅ 同（共用 `LinkQuality`） | ✅ `Expires`（OSS 风格） | ⚠ 未抓包确认迅雷 `download_url` 参数名 |
| 换链判据 | ✅ 按真实剩余（T71） | ✅ 按真实剩余（T71） | ✅ 按真实剩余（修掉每 225 秒白换） | ✅ 按真实剩余；无 Expires 时退回固定 TTL |
| 直链缓存 | ✅ `LinkCache` + 剩余量校验（T70） | ✅ 同 | ❌ 无——而阿里取链要先转存，代价最大 | ❌ 无——迅雷也要转存 + 读详情 |
| 掉速换链 | ✅ `PanHealPolicy` | ✅ | ✅ | ✅ 热切换（默认开） |
| 请求头 / UA / Referer / OpenSSL | ✅ `PanClientProfile` | ✅ | ✅ | ✅ 且禁 `Sec-Ch-Ua` |
| 续传取链带全套头 | ✅ | ✅ | ✅ | ✅ |
| 取链按账号隔离 | ❌ 会串 Cookie（T67 未做） | ❌ | ❌ | ❌ |

**从矩阵能看出的下一步**：① 阿里/迅雷缺直链缓存（阿里尤其亏，取链=转存）；② 四家取链都没按账号隔离（T67）；③ 迅雷 URL 参数名需要一次抓包。

## 十二、四家功能审计（删除 / 转存 / 分享取链 / 分享解析）

> 2026-12-04 按用户点名逐项核对。✅=四家实现且一致；⚠=实现但不一致或有限制。

| 能力 | 夸克 | UC | 阿里 | 迅雷 |
|---|---|---|---|---|
| 删除自有文件 | ✅ `DeleteAsync` + `PurgeRecycleAsync`（真清空） | ✅ 同夸克路径（Kind 区分 API base） | ⚠ `/v2/recyclebin/trash`，**只移入回收站不清空** | ⚠ `files:batchDelete`，**只移入回收站不清空** |
| 删除失败处理 | ✅ 抛异常 | ✅ | ✅ 收集失败项后统一抛 | ✅ 抛异常 |
| 删除后回读校验 | ✅ 删除后 forceRefresh + 对比列表，假成功弹窗提示 | ✅ 同 | ✅ 同 | ✅ 同（迅雷列目录不过滤 trashed 时正是这条兜住） |
| 删除提示文案 | ✅ 说清空 | ✅ | **本轮修**：改为「移入回收站，空间不立刻释放」 | **本轮修**：同上 |
| 转存取链 | ✅ 兜底路径（`SaveShareAsync` + 轮询 task） | ✅ 免转存为主 | ✅ 建 `GeZi/子目录` → copy → 轮询；清理删**子目录** | ✅ 转存到固定复用目录（不删目录，避免堆积） |
| 清理转存副本 | ✅ | ✅ | ✅ 删子目录（连内容） | ✅ 删文件，目录按固定名复用 |
| 分享解析（列表） | ✅ 分页 `_total` + 子目录 | ✅ | ✅ | ✅ |
| 分享取链（他人分享） | ✅ 带 `fids_token` + 三入口 + stoken 过期自动重解析 | ✅ 同 | ✅ 免转存 `get_share_link_download_url`，失败降级转存 | ⚠ **本轮改成部分免转存**：分享条目自带 `web_content_link`/`link.url` 时直接用（不占网盘、不等 restore）；普通文件仍须转存 |
| 手动「保存到我的网盘」 | ✅ `SaveShareAsync` | ❌ 无 | ❌ 无 | ❌ 无 |
| 游客（未登录）行为 | ✅ 本轮 T19 挡板 | ✅ | ✅ | ✅ |

**本轮结论**：四家下载链路功能齐全，没有发现「取不到直链」的代码级断点。
两条用户报的症状（他人分享取不到链、解析分享出错）需要现场日志（401/403/23018/retry 行或诊断包）才能定位，不能靠猜。

### 免转存复核（2026-12-04，含线上资料核对）

| 网盘 | 是否真免转存 | 依据 |
|---|---|---|
| 夸克 | ✅ | `POST /1/clouddrive/file/download`（pwd_id + stoken + fids_token），代码三入口 + 有效期闸 |
| UC | ✅ | 同夸克（`pc-api.uc.cn`）；线上资料确认游客会话即可取链，登录更快 |
| 阿里 | ✅ | `POST /v2/file/get_share_link_download_url`（x-share-token），失败降级转存 |
| 迅雷 | ⚠ 部分 | 分享列表**自带直链**的文件可免转存（本轮实现，与 Gopeed 迅雷扩展行为一致：「prefers the direct file URLs returned directly by the share API」）；普通文件必须 restore 转存 |

**另一条线上佐证（能解释「有些人取不到直链」）**：夸克/UC 对**大于 10MiB** 的文件，非会员账号的直链能力受限（netdisk-fast-download 文档：超过阈值先查会员档位，非 SVIP/VIP 才退回 H5 文件地址）。若用户遇到的正是大文件 + 普通会员档，属于服务端限制，不是程序 bug。

## 十三、优化清单（2026-12-04）

### 已做

| 项 | 做法 | 为什么 |
|---|---|---|
| `LinkCache` 容量治理 | 4096 条上限：先清过期、再按写入时间丢最旧 1/4 | 原来只写不清理，过期条目只在被再次访问时删；批量下几千个文件会留几千条永不访问的带签名 URL |
| 日志去重字典上限 | 2048 个 key，超限整体清空一次 | `_logDupSince`/`_logDupCount` 只增不减，key 含文件名/路径；清空代价只是合并计数重来 |
| 每线程 `Random` | `[ThreadStatic]` + Guid 种子 | 全局共享的 `Random` 非线程安全，并发会持续返回 0；`__dt` 恒 0 更像机器流量 |
| `ChunkDownloader` 退订 | 分片下载结束时 `-=` `PropertyChanged` | 原来只在构造里 `+=`，4096 片 = 4096 个委托，每 2 秒全量广播 + 字符串分配 + 钉住已释放连接 |
| `AtomicFile` 收口 | `AdvisorStore`/`FavoriteStore` 共用，失败写 `LogStore` | 消重 + 落盘失败不再静默 |
| 包内清单与时间戳自检 | `verify_zip_package`，失败删包并非 0 退出 | 装错包是最难发现的一类问题 |
| `ConcurrentStream` 合并缓冲池化 | 固定 4MB 复用片（Watcher 独占线程反复用），`CopyRunSlice` 切片拷贝，Dispose 置空 | 原来每批 `new byte[segLen]`（≤16MB）全进 LOH，9.5GB 约 600 次大分配，每次都可能是阻塞式完整 GC |
| UC 的 OpenSSL 通道补节流/退避 | `QuarkSession.SendWithRetryAsync<T>` 重载：发送与状态码由调用方给，语义与 HttpClient 通道一致；`<=0` 也算可重试 | UC 域名 100% 走 OpenSSL 桥，绕开了令牌桶和 5xx/429 退避 —— 「限流靠令牌桶」这个前提对 UC 一直是假的 |
| `AllChunksDone` 环绕取样 | 记住「上次发现未完成片的下标」，下次从那里绕一圈（`TryFindUnfinishedChunk`，纯函数可测） | 收尾时几千片全完成、只剩几片在飞，每个空转 worker 每轮都从头扫几千个元素，正好压在最慢的收尾段 |
| DPAPI 字段记忆化 | `ProtectField`/`UnprotectField` 两个方向各 4096 条的缓存，满了整体清空 | state.json「Load 整份→改→Save 整份」，2000 个任务一次保存 = 1.6 万次 DPAPI 往返；签名去重只减调用次数，减不掉单次成本 |
| 失败任务自动慢速重试 | `AutoRetryPolicy`（纯函数）+ MainWindow 30 秒扫描：失败满 180 秒自动重来，最多 2 轮；轮数**按 Dest 记账**（重试会换新行，挂在行上等于无限重试）；只对 `RetryPolicy` 判定可重试的失败生效；手动重试清零 | 用户硬要求「文件不判死」，但原来引擎 3 次快速重试、右键重试、重启续传**都要求用户在场**；「出去一趟回来发现全红」时等于什么都没做 |
| 直链缓存按账号隔离 | `LinkCache` 迁到 `GeZi.Core` 并加 `Scope`：每条记录记住写入时的账号指纹，作用域不符直接当未命中；MainWindow 所有读写统一走 `LinkCacheForAccount`（读写前同步指纹） | 缓存 key 只有 fid，而链是拿某个账号的凭证签出来的 —— 以前靠「fid 是随机串」的数据巧合保证正确，架构上从不设防；删号/换号漏一处 Clear 就会把别家的链喂给下载器 |
| 引擎调试日志落盘（限流） | `[调试]`/`[debug]` 原来在 `LogFromWorker` 里直接 return —— **GeZi.log 里一行都没有**；现在写盘（界面仍不显示），每秒最多 200 条，超额丢弃并在下一秒补一条汇总 | 诊断包永远缺最细的那一层：续传命中扫描、连接租约、h2 档位、换链判定的调试行全丢了，排查只能靠猜；不限流会把 4MB 日志几秒写满 |
| 空 catch 基线门禁 | `tools/audit_empty_catch.py --check`：总数超过 `tools/empty_catch_baseline.json`（421 处）就返回 1，并指出是哪个文件新增 | 空 catch 是「静默失败」的源头，400+ 处不可能一次改完；冻结基线只禁止新增，比逐条标注更能止住腐坏 |
| 交接文档一致性校验 | `tools/check_handoff.py`：统计台账四类计数、校验 `src/tests/tools` 路径引用是否真实存在、核心文档是否齐全；打包时自动跑（只告警不拦包） | 台账是唯一权威却没人校验，最坑的腐坏是「引用的文件已改名」，后来人照着找只能猜 |
| 续传快照「没进展就不写」 | `ProgressSignatureOf`（位置和+异或+片数+起止偏移）先算几微秒的签名，与上次相同就整轮跳过写盘；收尾保存永远真写，清空续传时签名归零 | 原来每 3 秒都遍历全表+排序+写盘+fsync，4096 片时几毫秒到几十毫秒全在下载线程上；收尾只剩几片在飞、CDN 卡住时纯浪费 |
| 阿里转存省掉两次白跑 | ① `GeZi` 中转根目录 id 按客户端实例缓存（原来每个文件列一次根目录，20 文件 = 20 次请求，正好和 4 路并发一起撞限流）② 轮询从固定 1 秒×15 改成 120→240→480→960→1000ms 自适应，**总上限仍是 15 秒** | 实测转存通常 0.3~1 秒可见，固定 1 秒等于平均白等半秒、20 文件一批最坏 5 分钟 |
| 阿里/迅雷批量取链并发化 | `LinkFetchFanout`：4 路有限并发（上限 8），结果按输入顺序、每文件独立成败；部分失败经 `DiagSink` 记一条 | 原来 `foreach + await` 串行，20 个文件 = 20 次 RTT；而且**一个文件失败整批作废**（`PostJsonAsync` 一抛就中断）。两家没有批量取直链接口，并发化是唯一能做的 |
| 转存副本按 id 对账清理 | 迅雷 `handedOffIds` 逐个对账；阿里把 `storedFolder` 提到 try 外、catch 里补清理；清理统一 `CancellationToken.None` | 原来「有一个成功就算全部交接」，其余副本永不删；取消时用已置位的 token 去删，等于没删 |
| 分享探测三态化 | `ShareProbeClassifier`：先看 HTTP 状态码（408/429/5xx 可重试；401/403 算账号层面），再看**指向分享本身**的措辞；账号层面的句子（「登录态已失效」）先被 `LooksLikeAccountIssue` 挑走，分不清一律 `Unknown`。夸克/UC/阿里三家 `ProbeShareAsync` 换成它，空 token 也改 `Unknown` | 原来 `catch (QuarkApiException) → Invalid`，一次限流/5xx/超时/401 就把好分享写成「已失效」落进 state.json，重启照旧显示，用户只能重找链接；措辞判据若不区分主语，改密码会让所有任务一起变「已失效」 |
| 日志落盘句柄常驻 | `LogStore` 长期持有 `FileStream`+`StreamWriter`，每行写完仍 `Flush`；滚动/跨天归档/清空先放下句柄再动文件，写失败关句柄下一行重开。本机对照（20000 行 × 67 字符）：**3351.2 ms / 193750 KB → 44.0 ms / 9 KB**，两份文件字节数一致 | 原来每行三次分配 + 两次系统调用，全在全局锁里；512 并发 worker 与 UI 线程排队抢同一把锁。上次只把 stat 降成每 200 行一次，open/close 还在 |
| 迅雷探测收敛 | `XunleiClient.ProbeShareAsync` 的异常分支改为 `ShareProbeClassifier.FromApiException`；服务端 `error_description` 也不再「非空即失效」，只认指向分享本身的措辞 | 手写判据里 `Contains("失效")` 会把「登录态已失效」判成「链接已失效」，限流也没有分支 —— 与夸克/UC/阿里刚修掉的是同源问题，第四家不能留自己的版本 |
| 提取码判据细化 | 分类器新增 `LooksPasscodeError`：提到提取码**且**明确说错误才算失效；「需要提取码才能访问」是还没给码 → `Unknown` | 原来「提到提取码」就判 Invalid：用户没填码，界面直接说分享没了 |
| 取链路线判据纯函数化 | 新增 `GeZi.Core.Support.LinkRoutePolicy`：`IsProviderKind` / `ChannelOf` / `Decide` / `DecideRefresh`，四份取链实现改调它，`OwnIsQuarkLike`/`UsesProvider` 也由它派生；15 条 `route.*` 断言 | 同一判据在四份实现里各写一遍，且写成过 `PanKind != 0` 与 `== Aliyun || == Xunlei` 两种互相矛盾的形态，对 UC 结论相反 —— 2026-11-02 的 UC 续传 403 就是这么来的（只有一份改对了） |
| 日志分级判据进 Core | 新增 `GeZi.Core.Support.LogClassify`（`LogLevel` / `IsDiagnosticOnly` / `Of` / `PrefixOf`）；`MainWindow.IsDiagnosticOnly` 只留转发，`EnqueueLog` 用 `Of`/`PrefixOf` 算 trace 与落盘前缀；自检 +28 条 `log.*` 断言 | 这套规则原来在 WPF 类里三处各写一遍，自检引用不到 —— 前缀写错一个字符日志就静默换档，用户只看到「详细里没有我要的行」 |
| 下载策略快照 `DownloadPolicy` | `GeZi.DownloadEngine.Planning.DownloadPolicy`：14 个配置类字段（并发/档位/per-pan/机械盘/限速/严格校验/自动清理/目录/分片根/历史分片目录/AltLinks），`MaxParallelFor`/`ThreadsFor`/`DefaultThreadsFor`/`ThreadsOverrideFor`/`TotalSpeedCapBytes`/`SlowFloorFor` 六个判据搬进去；自检 +17 条 `policy.*` 断言 | 这四组规则原来直接读可变的 `_settings` 且全在 WPF 类里 —— 自检引用不到，「夸克 512 / UC 256 / 阿里 64 / 迅雷 16」这些实测拐点从来没有断言保护；凭证/身份/冷却计数明确不许进快照 |
| 快照接线（4 个捕获点） | 启动（`LoadSettingsToUi` 之后）、`ApplySettings`、`OnMaxTotalSpeedChanged`、`OnSpeedTierChanged` 四处 `RebuildPolicy()`；六个判据改读 `UiPolicy`；每版记一条「策略 vN」详细日志 | 后两条设置路径**不走** `ApplySettings`，漏一个就是「改了设置不生效」；后台读可变对象还可能读到半更新组合 |
| 日志落盘收口 `FileLog` | 6 处旁路（AdvisorStore/FavoriteStore/HistoryStore/App.LogFatal/H2Bench×3）统一走 `FileLog.Write`：级别前缀 + 脱敏一处实现；MainWindow 队列与引擎调试落盘也改走它 | 其中 4 处**没有脱敏**：GeZi.log 是用户会主动发出去的文件，而直链查询串里带 CDN 签名（阿里 Signature=/夸克 UC sign=/迅雷 auth_key=），拿到的人在有效期内能下别人的文件 |
| 续传分派纯函数 `ResumeRoutePolicy` | `Decide(PendingSource, PanKind)`：来源优先、只有 OwnDrive 才看网盘类型；`PendingSource` 枚举搬到 `GeZi.Core.Api`；自检 +10 条 `resume.*` | 这段三层 if/else 埋在 602 行方法里，四个分支各自对应过一次真机事故（阿里分享「分享 ID 为空」、UC 自有 403 两次、自有任务进分享实现） |
| 密钥文件不再被覆盖（静默数据损坏） | `SecretProtector.LoadOrCreateEntropy`：密钥文件**存在**就绝不覆盖 —— 读不出来退回内置熵并留痕（`DiagSink` 接到 `FileLog`），只有首次运行才生成；新增 `SecretProtector.DiagSink` | 原来读失败就生成新密钥覆盖：AV 锁文件、ACL 变化、文件被截断都会走到这条路，覆盖后所有既有密文永久解不开，表现是「账号一夜之间全掉线」而日志零线索 |
| 空 catch 标注推进 | Core 12 处逐条标注；Providers + DownloadEngine 82 处由审计逐条给文案后补齐（73 自动 + 9 手工）；基线 421 → **327** | 空 catch 是静默失败源头，但「都加日志」会刷屏；按 A 资源收尾/B 安全回退/C 应当留痕/E 纯诊断分类后逐条写依据，才能既降数字又不骗人 |
| 批处理入口用策略快照 | `StartDownloadFromItems` / `BuildJobs` / `ResumePendingBatchAsync` 三个入口各取一次 `DownloadPolicy`，`StrictVerify`/`PartsRoot`/`AllPartsRoots` 改读快照 | 原来这三条路径在 await 之后直接读可变 `_settings`：一批跑到一半用户改设置，同批会混用两版值（一半旧分片根、一半新分片根），日志看不出来 |
| 打包体检改成拦包 | `run_repo_health_checks(strict=True)`：空 catch 增加或交接文档引用失效 → 非 0 退出、不出包；应急用 `--allow-health-warnings` | 只告警等于没检查：12-04~12-05 十几个包每次都是一边警告一边产出，警告在滚动输出里看不见 |
| 转存失败不再整批跳过 | 非容量类失败按批记下，循环后按 `LinkRoutePolicy.SupportsNoSaveDirectLink` 判断：夸克/UC 走 `NoSaveGetItemsAsync` 兜底并播报；阿里/迅雷如实说明必须转存；兜底失败只记详细日志、取消原样上抛 | 原来只 `Log` 一句 `continue` —— 这一批 50 个文件直接没了，而夸克/UC 本来就有免转存直链，用户完全不必重来 |
| 续传取链的 45 秒预算生效 | `RequestAsync`/`RequestCoreAsync`/`GetDownloadAsync`/`GetDownloadCollectAllAsync` 全链加 `CancellationToken`，与内部 30 秒超时 `CreateLinkedTokenSource` 合流；续传那一支传 `linkCts.Token` | 审计核对：预算原本传不进取链（无 ct 参数），而夸克会话 HttpClient 是 `Timeout.InfiniteTimeSpan` —— 实际只剩 30s×3 入口×3 重试，单条任务最坏等几分钟，界面一直「正在续传」 |
| 全局限速落盘 + 三处注释纠错 | `OnMaxTotalSpeedChanged` 补 `SettingsStore.Save` 与详细日志；`SpeedTier` 注释改 512/1024/3000；`Threads` 注释改「无读取点，仅 XmlSerializer 兼容」 | 改完限速直接关程序会丢值（用户视角「限速开关坏了」）；注释与实际值不符会带偏后续所有断言与迁移 |
| 探活结论的**消费端**也三态化 | 收藏页/解析历史各有两处 `catch (QuarkApiException) → verdict = 2`，改成 `DeadShareVerdict(ex)` 走同一份分类器；只有措辞明确指向分享本身才判 2，分不清一律 0（不下结论、不落盘） | 上一轮只修了探测端等于只修一半：verdict 2 会经 `HistoryStore.SetShareValidity` **写进 state.json**，一次限流把好链接永久标红，重启照旧 —— 正是用户报的症状 |
| 「夸克系」事实收口到底 | 16 处调用点全部改调 `LinkRoutePolicy`（4 份取链实现 + 2 个属性 + `ResolveSource` + 续传 2 处 + 客户端选择/扫码登录/会话校验/容量 5 处）；「免转存能力」单列为 `SupportsNoSaveDirectLink`，与通道判据分开 | 同一个事实有 16 份手写拷贝，其中诞生过两种互相矛盾的形态（`!= 0` 与 `== Aliyun \|\| == Xunlei`），UC 续传 403 就是这么来了两次；能力与通道今天同集合但是两件事，混在一起就是下一颗雷 |

### 待做（按收益/风险排序）

> 每一项的**现状证据 / 改法 / 验收口径 / 风险 / 前置**都在 `PLAN-DETAIL.md`（第五节还有建议批次）。

| 项 | 现状 | 收益 | 风险 | 工作量 |
|---|---|---|---|---|
| 拆 `MainWindow`（**Step 1~6 全部完成**，路线见 `docs/handoff/SPLIT-MAINWINDOW-PLAN.md`） | 实测 167 个字段里 79 个会被声明文件之外的文件写，所以走「先把状态所有权收口成类，方法留作 UI 适配层」。Step 1 `256ecc2` 续传来源判据合一到 `PendingSourceRules`（+4 断言）；Step 2 `d46b809` 策略快照收口到 `DownloadPolicyProvider`（零调用点改动）；Step 3 `7cc5654` 转存清理 → `StoredCleanupService`（305 → 80 行）；Step 4 `3c4e922`+`d592209` 分享会话 → `ShareSession`（11 字段 / 177 处）；Step 5 `76eb589`+`9138417`+`e2debb0` 登录账号 → `PanAccount`（14 字段 / 318+52 处）；Step 6 `ece5251` 设置所有权 → `SettingsAccess`（1 字段 / 393 处零改动）。Step 7 `BrowseState` 与 Step 8 `LogPipeline` **判定不做**：前者 `_files` 与 `FileList.ItemsSource` 同一实例、强耦 UI 绑定，后者没有日志黄金样本，动它们等于把「列表串目录/日志丢失」的风险引进来 | 高 | 高 | L |
| 拆 `DownloadService`（3888 行）/`FusionDownloader`（1979 行） | 调度+续传+校验+清理混在一起 | 高 | 高 | L |
| ~~收敛两套取链~~ **✅ 已完成 2026-12-05（S1~S5）** | S1 `37f23be` 分享凭证重解析下沉 `QuarkClient`（+`ShareRelPath`，6 断言）；S2 `dec24e1` `LinkFetchPipeline`（缓存/5 轮重试/单请求兜底/逐条归因，+9 断言，`LinkTarget` 挪进 Core）；S3 `39b12a5` `LinkFetchGateway`（路由→客户端调用唯一一处，+3 断言）；S4a `0349535` 换链/续传换链走网关 + `LinkPick.FirstUsable`（+4 断言）；S4b `baf2c15` 续传入队走网关；S5 `65b009a` `QuarkClient` 四个取链接口补可选 ct、Adapter 只转发。**刻意未修**：F2/F5/F6 —— 每条都是独立的行为变更 | — | — | — |
| ~~空 catch 逐类标注~~ **✅ 已完成 2026-12-05** | 基线 421 → 327 → **0**：305 处（三组并行审计）+ 25 处（`src/GeZi.Application` 等）全部标注，`tools/empty_catch_baseline.json` 同步为 0，新增一处即拦包 | — | — | — |
| ~~日志收敛~~ **✅ 已完成 2026-12-05** | 判据进 Core（`LogClassify`）、落盘收口 `FileLog`；核对：全仓库 `LogStore.Append` 只剩 `FileLog` 一处调用点，`LogRedactor.Redact` 也只剩 `FileLog` 与 `PackRedactor`（诊断包，走自己的路径规则）两处 —— `AppendEngineDebugToDisk` 早已改为 `FileLog.Write(Trace, …)`，队列/诊断包没有第二条落盘旁路 | — | — | — |
| `_settings` 直读改快照注入（**Step 6a 已完成，6b 判定不做**） | ① 策略子集快照 + 三个批处理入口快照已完成；② `SettingsStore.Save` 改序列化副本 `bee23f6`（XmlSerializer 往返深拷贝，副本上加密 + 置 `ClipboardAutoParseSet`，内存对象一字段不动），消掉「Save 期间别的线程读到密文」与「finally 漏还原导致二次加密」两个真风险；③ **6b 凭证拆 `LiveCredentials` 判定不做**：200+ 直读点拆成两份状态 + 每次写入重建，同步漏一处就是两份凭证打架 | — | — | — |
| 集成测试宿主（T57 UI 部分） | 只有 `pan-probe` 无 UI 探针 | 高（唯一防回归手段） | 中 | L |
| 交接文档进 CI 校验 | 打包已是**硬失败**（2026-12-05）；仓库里仍无 `.github/workflows`，等有 CI 宿主再挂 | 低 | 低 | S |
| **`HistoryStore` 的 JSON 往返** | DPAPI 成本已由记忆化消除（见已做表）；剩下的「每次整份 JSON 序列化/反序列化」仍是 O(N)，2000 任务一次约几毫秒，暂不动 —— 再压只能改落盘时机，需真机验证 | 中 | 中 | M |
| ~~拆 `ResumePendingBatchAsync`~~ **✅ 已完成 2026-12-05（613 → 184 行）** | 实测 613 行。Step 1 `2cf3463` 三个内联判据上移 `ResumeBatchRules`（+11 断言）；Step 2 `ec97855` 四个收尾叶子；Step 3 `cb1fafb` `BuildResumeJob`；Step 4a `472fd52` `ResumeClientRef` 客户端租约；Step 4b `60ae820` `FetchResumeUrlAsync` 四路取链。Step 5（`ResolveResumeItemAsync` 再组装）**不必再做**：主方法已到 184 行，继续搬只会把一口气读完的流程切碎 | — | — | — |
| ~~「给一条任务取直链」多份实现合并~~ **✅ 机制已完成 2026-12-05** | 重试/缓存/单请求兜底/逐条归因统一进 `LinkFetchPipeline`（S2）；「挑第一条可用链」统一成 `LinkPick.FirstUsable`（S4）；「按路由调哪个客户端」统一进 `LinkFetchGateway`（S3）。剩下的分支只是「按任务网盘选客户端」（`ClientForKind`/`ProviderForKind`），那是客户端获取，不是取链编排 | — | — | — |

## 十四、用户反馈三症状：根因与处置（2026-12-04）

| 症状 | 根因（按证据强度排序） | 处置 |
|---|---|---|
| **卡死，但下载还在进行** | ① `Dispose().Clear().Wait()` 同步上下文死锁（**已修**）；② UI 线程被持久化 IO 拖住：`HistoryStore` 每次待续变化整份读+DPAPI 解密+加密写（**DPAPI 部分已修**：字段记忆化；剩下的 JSON 往返待评估）；③ `LogStore.Append` 每行 `new FileInfo().Length` 一次 stat + `new FileStream`/`StreamWriter`/`UTF8Encoding` 三次分配，且**全局锁**与下载 worker 抢（**已修**：stat 降到每 200 行一次；2026-12-04 再改成句柄常驻，实测 76 倍提速） | 死锁已修；日志 stat 降频；`HistoryStore` 内存缓存列入待做 |
| **开启软件后网络卡顿** | 启动瞬间四家**串行**校验（每家 1.5~3 秒，夸克/UC 走 OpenSSL 桥更慢），与首屏渲染、更新检查、自动续传同时抢网络/CPU | **本轮**：校验延后 2.5 秒再跑，错开启动高峰 |
| **内存占用过高** | ① `LinkCache` 只写不清理（**已修**：4096 上限）；② 日志去重字典只增不减（**已修**：2048 上限）；③ `ChunkDownloader` 订阅 `PropertyChanged` 从不退订，4096 片=4096 个委托并钉住已释放连接（**已修**）；④ UI 日志队列无上限，生产快于消费时无界堆积（**本轮修**：20000 条上限）；⑤ `ConcurrentStream` 合并缓冲每次 new 16~64MB 直接进 LOH（**已修**：4MB 复用片） | 5 项已修 |

**验证方式**：以上均为「编译 + 自检」+ 静态证据链；三项症状的真机复现（长任务时的内存/句柄曲线、启动后 30 秒的网络占用）仍需现场数据确认。


## 十五、日志与续传诊断增强（2026-12-04）

目标不是「记更多日志」，而是让用户的一句「卡了 / 慢了 / 续传没接上」能直接落到代码行。

### 日志侧：三类证据

| 新增 | 怎么产生的 | 它能回答什么问题 |
|---|---|---|
| `[卡顿]` | `DiagProbe` 后台线程每 500ms 往 UI 线程扔一个 `DispatcherPriority.Send` 空操作；400ms 内扔不进去 = 界面没在泵消息。超过 1.5 秒记一条，恢复时记「共卡 X 秒」 | 卡了多久、是不是 UI 线程（下载线程独立，所以「卡但还在下」能一眼区分）、卡的时候哪个操作在拖 |
| `[慢操作]` | `DiagProbe.Measure` 包住 UI 热点（已接：`SyncPending`），>150ms 记一条并进环形缓冲 | 卡顿报告直接带上「SyncPending 620ms」这类归因，不用再猜 |
| `[资源]` | 每 60 秒一行：工作集 / 私有 / 托管堆 / **累计分配** / 句柄 / 线程 / GC 0-1-2 次数 | 内存涨在托管堆（泄漏）还是累计分配飙而托管堆不高（LOH 反复压实）；句柄/线程有没有单调增长 |
| `[网络]` | 夸克/UC 每次重试（状态码 + 第几次 + host+path）、本地节流等待 >1 秒时记一条 | 「今天这家特别慢」是服务端限流，还是本地并发把令牌桶打空 |

诊断包 `info.txt` 额外带：资源快照、最近慢操作、以及**任务现场**（下载中速度为 0、有错误、卡在暂停/取消的任务，最多 30 条，含已下/总长/连接数）。

### 续传文件：三处加固

| 新增 | 做法 | 为什么 |
|---|---|---|
| `crc` 行 | 保存时对「crc 行之前的全部字节」算 CRC-32 追加到末尾；加载时校验，不通过整份作废 | 被坏块改掉几位数字的分片表**照样能解析成功**，于是按错偏移续传 → 「长度对、内容坏」，要等下载结束校验才发现，白下一整遍 |
| `diag` 行 | 保存现场摘要（分片数 / 已落盘 MB / 总长 / 刷盘字节 / 落盘模式），只写文件、只给人看，**不参与** `IsUsable` | 用户报「续传没接上」时，能直接看出上次快照停在哪、是不是只存了一半 |
| 失败留痕 | 读写失败不再裸 `catch {}`，经 `FileResumeStore.LogSink` / 引擎 `_logger` 写一条（异常类型 + 消息） | 以前「续传凭空消失」日志里一个字都没有，磁盘满/权限/掉盘无法区分 |

版本兼容：`crc`/`diag` 都是**新增可选行**，旧文件没有 → 跳过校验照常读（`ResumeState.CurrentVersion` 不动），升级不丢进度。5 条断言：`resume.crc_roundtrip` / `resume.diag_roundtrip` / `resume.crc_rejects_tamper` / `resume.tamper_prepared` / `resume.legacy_without_crc`。

### 尚未覆盖（留给真机）

- `[卡顿]` 只在 UI 真的卡住时出现，正常使用的会话里不会刷屏；但它**不能**替代内存曲线 —— 用户报「内存高」时仍需要一次 `[资源]` 采样序列（至少 10 分钟）才能判断是泄漏还是峰值。
- `Measure` 目前只接了 `SyncPending`。其余 UI 热点（任务列表整表刷新、`HistoryStore` 整份落盘）在 `HistoryStore.Save` 里已有 memeo 化前置，暂不逐个插桩，避免日志噪音。


## 十六、四网盘等价矩阵（2026-12-04，用户要求「不要只看夸克」）

用户原话：「我四个网盘下载不同的文件都不会再出错了吗……不要只看夸克，要把所有的网盘都看一遍」。
下表逐家核对，**代码里确实没有** 的当场补，补不了的标明原因。

| 能力 | 夸克 | UC | 阿里 | 迅雷 |
|---|---|---|---|---|
| 请求节流（令牌桶） | ✅ `QuarkSession.ThrottleAsync`（260ms / 突发 8） | ✅ 同一份 | ⚠️ 无独立节流（只有 429 退避） | ⚠️ 无独立节流（靠 429 退避兜） |
| 5xx / 429 / 408 退避 | ✅ 3 次，2.2 倍增长 + 抖动 | ✅ 同一份 | ✅ 4 次 | ✅ **本轮补**（原来 0 次，直接抛给用户） |
| 传输层异常重试（DNS/连接重置/TLS/EOF） | ✅ | ✅ | ✅ **本轮补**（原来只认状态码） | ✅ **本轮补** |
| 401 / 412 刷新一次令牌 | ✅ `RefreshPuusAsync`（互斥，防 401 风暴） | ✅ 同一份 + UC 自己的 `TryRefreshCookieAsync` | ✅ `_tokenGate` + 401/带 token 的 403 | ⚠️ 无刷新令牌可用（pan_token 只能重新登录）；已由 T66 统一归到「登录态失效」 |
| 取链失败隔离（一个坏文件不连累整批） | ⚠️ 批量接口，由服务端决定（`GetDownloadAsync(fids)`） | ⚠️ 同左 | ✅ **本轮补**（原来一个 404 让整批返回空） | ✅ **本轮补** |
| 取链并发 | 批量（1 请求） | 批量（1 请求） | ✅ 4 路有限并发（**本轮**） | ✅ 4 路有限并发（**本轮**） |
| 链接有效期判据 | ✅ T71（按链真实有效期） | ✅ | ✅ | ✅ |
| 转存副本清理 | ✅ `CleanupTransferredAsync` | ✅ | ✅ **本轮补异常分支** | ✅ **本轮补按 id 对账** |
| 完成校验（长度 + 从磁盘重算哈希） | ✅ 引擎统一 | ✅ | ✅ | ✅ |
| 失败可重试（不判死） | ✅ 引擎 + 续传保留 | ✅ | ✅ | ✅ |

**结论**：能力差距最大的两家正是用户反馈最多的两家 —— 阿里（无传输层重试、取链整批作废）与迅雷（**完全没有重试**）。
本轮把这两家的三项缺口补齐，并把判据收敛成 `RetryPolicy.IsRetryableHttpStatus` 一份，四家共用。

**仍未对齐的两项（写明原因，不装作已做）**：
1. 阿里/迅雷**没有令牌桶节流**：它们的接口量与分片数据量都不靠高频 API 撑，加节流只会在取链时凭空变慢；现在是「撞到限流再退避」。若真机出现持续 429，再补节流。
2. UC 的 OpenSSL 通道与夸克的 h2 通道**行为不同源**：UC 那条桥是同步阻塞实现，超时靠 `timeoutSeconds`，取消无法中断在途请求（已在 `SendWithRetryAsync<T>` 里用令牌兜住重试次数，但打断不了单次发送）。


## 十九、拆 `DownloadService` / `FusionDownloader`：判定不做（2026-12-05）

两个文件合计约 6000 行（`DownloadService` 4013 / `FusionDownloader` 1984），50 个方法。
**判定不做**，理由不是"没时间"，是这三条：

1. **它不是"状态散落"，是"单一职责的主循环"。** MainWindow 的问题是 167 个字段被 79 个外部文件写；
   引擎这两个文件的问题相反 —— 分片队列、并发信号量、在飞计数、写合并窗口、刷盘节流
   本来就属于同一个调度职责，拆开必须跨类传 20+ 个参数或引入宿主回调，
   制造出比现状更难读的耦合（正是"互相制衡"的那种结构）。
2. **没有 golden 样本。** 真机下载曲线（h1/h2、机械盘/SSD、四家网盘）没有一份可复跑的基线，
   拆完无法证明等价；而这两个文件出错的代价是「下载卡住/文件损坏」，不是「界面难看」。
3. **收益可以用局部抽取拿到。** 可读性问题（单方法过长）用 extract method 就能解决，
   不需要跨文件搬状态；跨文件只在"同一份状态被两个职责争用"时才值得。

**将来若要拆，前置条件**：先把真机下载采样（分片数、在飞、速度曲线、落盘窗口）
做成可复跑的自检基线，再按「尾部补片策略 / 写合并 / 重试退避」三个纯计算簇逐个搬。
没有基线之前动它，等于在无网环境走钢丝。

## 十八、MainWindow 拆分收口（2026-12-05 第三批）

Step 3~6 在同一天做完，全部走同一条安全套路：**先建状态类 + 同名转发属性（0 调用点变化，单独编译验收）
→ 再机械替换标识符 → 删转发 → 再编译验收**。每一步都单独提交，出问题能精确 revert。

| Step | 新文件 | 搬走的字段 | 行数/引用变化 | 提交 |
|---|---|---|---|---|
| 3 转存清理 | `StoredCleanupService.cs`（含 `IStoredCleanupHost`） | 5 字段 + 9 方法 | `MainWindow.Cleanup.cs` 305 → 80 行 | `7cc5654` |
| 4 分享会话 | `ShareSession.cs` | 11 字段 | 177 处替换，11 文件 | `3c4e922` + `d592209` |
| 5 登录账号 | `PanAccount.cs` | 14 字段 | 318 + 52 处替换，16 文件 | `76eb589` + `9138417` + `e2debb0` |
| 6 设置所有权 | `SettingsAccess.cs` | 1 字段 | 393 处零改动（纯转发） | `ece5251` |

**刻意不搬的东西**（不是遗漏，是判定）：

- `ShareClient` / `TransitClient` 两个合成属性留在 MainWindow —— 它们跨到账号侧读 `_client`/`_activeKind`，
  搬进 `ShareSession` 就会让分享类与账号类互指；
- 登录编排 `ApplyLoginAsync` / `ApplyProviderLoginAsync`（约 570 行 UI + 四家协议分支）与
  `PanAccount` 的 28 个生命周期方法留在宿主编排层 —— 字段所有权已收口，方法以后要搬只是改这一层引用；
- `_settings` 的 99 处写入、27 处 `Save` 时机不动（6b 需要单独一轮 + 设置项清单）。

**每次改动的硬门禁**（全部通过才提交）：`dotnet build -t:Rebuild` 0 error CS；
`GeZi.SelfTest.exe` 末行 `SELFTEST_OK`（1044 条）；`audit_empty_catch.py --check` 0/0；
`GeZi-download.exe --uihost` 输出 `UIHOST_OK`。状态类另加反向引用门禁：
`grep "_client|_activeKind|MainWindow" ShareSession.cs PanAccount.cs` 为空。

**踩过的坑（写下来免得下次再踩）**：机械替换会把**转发属性的声明名**也换掉
（`private string _pwdId { get => ... }` → `private string _share.PwdId { ... }`），
必须先删转发再替换、或替换后按模式清理；另外多行声明的字典（`private readonly Dictionary<...> _x =`
换行 `new Dictionary<...>();`）用单行匹配会漏，脚本要按两行窗口匹配。

## 十七、UI 宿主与空 catch 清零（2026-12-05 第二批）

### A. `BeginInvoke` 重载写反：四条路径从来没跑过

`BeginInvoke(delegate, DispatcherPriority.X)` 命中的是 `BeginInvoke(Delegate, params object[])`
—— 优先级被当成**委托参数**传进去，执行时抛 `TargetParameterCountException`，异常被外层
catch 吞掉，于是这些回调**一次都没执行过**，界面上表现为「代码写了但没反应，日志也没有一行」：

| 位置 | 原本应该发生的事 | 实际 |
|---|---|---|
| `MainWindow.xaml.cs`（Loaded） | 登录后询问「要不要继续未完成任务」 | `ShowPendingAfterLoginAsync` **从未被调用**，询问永不出现 |
| 同处 | 启动检查更新 | 从未跑过 → 更新提示长期失效且无痕 |
| `MainWindow.Tasks.cs` | 任务为空时刷新空状态 | 从未跑过（列表清空后仍显示上一次的空状态文案） |
| `MainWindow.Browse.cs` | 右键菜单异步关闭 | 从未跑过 → 菜单可能留在屏幕上 |

`DiagProbe.LagWatch` 是同一类错误：`Invoke(priority, (Action)(() => {}), TimeSpan)` 命中
`Invoke(priority, delegate, object)`，TimeSpan 被当委托参数，抛的不是 `TimeoutException`，
**卡顿探测从未生效**，`[卡顿]` 日志永远不会有。改成 `InvokeAsync` + 带超时的 `Wait`，
超时才 `Abort` 并抛 `TimeoutException`。

结论：这四条修好之后会**开始出现**以前没有的行为（登录后的待续提示、更新提示、空状态刷新、
菜单关闭），属于修复而不是新增毛病，真机第一次看到不必当成回归。

### B. 无窗口 UI 宿主 `--uihost`

`GeZi-download.exe --uihost`：构造 `MainWindow` 但**永不 `Show()`**，用 `DispatcherTimer`
驱动的 `PushFrame` 泵 3 轮启动期消息（策略快照、面板重建、异步初始化都在这跑），
按结果退出：0 = 窗口构造成功且 `Content` 非空；1 = 泵消息抛异常；2 = 构造失败。
阶段日志写 `%TEMP%\gezi-uihost.log`。

宿主自己在成型过程中踩了两个坑（都写在代码注释里，防止后人再踩）：

1. 第一版同样把 `BeginInvoke(delegate, priority)` 写反 —— 跑起来就是
   `TargetParameterCountException` + 超时，绕了一圈才发现问题在自己身上；
2. 用 `DispatcherPriority.Background` 的回调去结束 `DispatcherFrame` 会被启动期更高优先级的
   渲染/输入任务饿死，帧永不退出 —— 改成 `DispatcherTimer`（Send 优先级）定时结束。

第三个坑：**在从未 `Show()` 过的窗口上调 `Close()` 会卡死**（进程 159MB 常驻、日志停在
「泵第 3 轮完成」之后）。冒烟的目的是「构造 + 启动期初始化能不能跑通」，关闭路径本来就有
真机双击覆盖，所以宿主不调 `Close()`，直接 `Application.Shutdown(code)` 收尾。

实测输出（Windows 桌面，非真机双击）：
`MainWindow 构造完成 → Content=ok → 泵 3 轮完成 → UIHOST_OK`，进程退出码 0。

### C. 空 catch：327 → 0

三组并行审计（A 93 / B 92 / C 120 行，共 305 处）逐条读上下文后写中文说明，脚本按 catch
自身的花括号定位插入；`src/GeZi.Application` 等剩余 25 处（含 `LagWatch` 的超时 catch）单独补齐。

第一版脚本按「行内第一个 `{`」定位，遇到 `try { … } catch { }` 这种一行两对花括号的写法会把
注释插到 try 块上，并把 `H2Bench.Append` 里的一段失败日志挤掉。已全部回滚重做，并用
「逐文件字符流对比 HEAD」确认**没有第二处代码丢失**（唯一一处丢失就是 H2Bench 那段，已复原）。

门禁基线 `tools/empty_catch_baseline.json`：421 → 327 → **0**。以后任何一处新增空 catch
都会让打包门禁非 0 退出（应急 `--allow-health-warnings`）。

### D. C/D 类静默失败（审计报的「不能只加注释」）

| 位置 | 原来 | 现在 |
|---|---|---|
| `SettingsStore.Load/SaveCore` | 失败只写 `LastError`，而它全项目零读取点 —— 设置没存上，用户和日志都不知道 | 落 Detail（异常类型 + 路径） |
| `MainWindow.Cleanup` 转存恢复日志 | 读失败后空集合会被写回，把崩溃恢复记录永久抹掉 | `_storedJournalLoadFailed` 时本次运行不写回；写失败落 Detail |
| `AccountStore.SetPrimary` | 标记写盘失败无痕 | 进 `account-errors.log` |
| `AccountStore.SetRemark` | `void`，失败后调用方仍报「已改为」 | 返回 `bool`；失败记日志，界面改为「没能保存」 |
| `MainWindow.RefreshCapacityAsync` | 失败静默 | Detail（带网盘名） |
| `UpdateService` 启动检查 | 断网/接口改版静默 | 对用户仍静默，Detail 留痕 |
| `H2Bench` DNS / body | 报告里看不出这一轮数据是否可信 | `dns=ERR`、`body=<读取失败:类型>` |

### E. 验证边界（诚实版）

- 已实测：`dotnet build -t:Rebuild` 0 error CS；`GeZi.SelfTest.exe` 末行 `SELFTEST_OK`；
  `audit_empty_catch.py --check` 0/0 且退出码 0；`--uihost` 输出 `UIHOST_OK` 退出码 0。
- 未验证：上面四条行为修复要真机双击才看得见；`--uihost` 只覆盖「构造 + 启动期」，
  删除/取消/入队等交互场景尚未接进宿主（清单第 ⑧ 项）。
