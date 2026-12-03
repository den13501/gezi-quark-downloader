# 轮次日志 —— 每轮一段

> 规矩：一次改动一段，≤15 行，必须写「什么没验证」。`STATE.md` 是机器生成的快照，本文件是人写的流水账。
> 写之前先 `python tools/handoff_state.py` 刷新快照。

## 🚨 读法（2026-12-04 重排，T60）

**文件顺序不是时序。** 各轮按 `SELFTEST_OK N 项` 的递增梯子可以还原真实先后
（审计见 `rounds-audit.md`）：11-19 610→653 → 11-21 断档 → 11-22 晨 684…772 → 11-22 午后 782…790 → 12-03 之后。

**每轮必须带「验收结果」一行**，取值只能是：

| 取值 | 含义 |
|---|---|
| `验收：自检绿` | 只有编译/自检/部署哈希，行为未测（等于「未验证」） |
| `验收：真机通过` | 用户复测或现场日志证明现象消失 |
| `验收：未通过` | 后续轮次/日志推翻了它 |
| `验收：未验证` | 明确没条件验，等真机 |

全文件 43 轮里只有 3 轮有可核对证据、12 轮被后续推翻、24 轮停在「只声称未验证」。
**那 24 条要重验的清单**见 `rounds-audit.md` §5，已并入 `LEDGER.md` 的 T55/T56；
在它们拿到「真机通过」之前，不许在任何地方写成「已修复」。

**写新轮次时**：标题写现象不写方案，正文按「现象 / 改法 / 验收结果 / 什么没验证」四段，
引用代码写「类名.方法名」，别写行号。

---

## 2026-11-22 顺序写进度与速度脱节：头片按并发缩放 + 进度口径统一

**现象**：用户指定顺序写后，117MB / 512 路那一轮显示「8.42 MB/s 却 3.9%」，
最后 1 秒从 19% 跳到 100%。

**根因**：`ChunkSplitter` 的头片写死 1MB（2026-10-13 为 16~64 路定的）。512 路下
总带宽摊薄，1MB 头片要约 30 秒才下完（≈整轮下载时长），而顺序写的前缀必须等头片
完成才推进 —— 于是全程停在几%，收尾一次性跳满。进度与速度本来就是两把尺子
（速度=网络，进度=已刷盘前缀）。

**改了什么**
- `ChunkSplitter.Split` 新增 `zoomHead` 参数（**默认 false，共写/老引擎走的原路径一字未改**）：
  头片数 = min(并发, 512)，片长 = 头区 ÷ 片数，夹在 32KB~1MB。
  117MB/512 路 → 头片 60KB（原来 1MB），几秒就能推进前缀。
- `AdaptiveChunkPlanner` 只在 `StorageMode.Sequential` 传 `zoomHead=true`。
- `DownloadPackage.EffectiveReceivedBytes` 统一返回「已接收」（共写本来就是这个值，
  零影响）；磁盘事实新增 `FlushedBytes`，完成/播放判据仍读它（红线 13 不破）。

**验证到哪**
- 编译 0 错误；`SELFTEST_OK`，**772** 条 PASS。新增：`split.shared_unchanged`
  （共写 × 6 档大小 × 4 档并发，头片必须仍是 1MB 且片数 = min(256, 头区/1MB)）、
  `split.seq_head_zoomed`、`split.seq_head_parts`、`split.seq_full_coverage`、
  `split.seq_low_threads_not_finer`（16 路时头片仍 1MB）、`eff.sequential_flushed_*`。
- 部署 `GeZiRelease`（`6fa313d8`），包 SHA-256 `472d7462`。

**什么没验证**
- 真机顺序写跑一轮，看前缀是否几秒内开始推进、进度与速度是否对得上。
- 机械盘数据仍缺失（本机只有 SSD）。
- 头片变多会让请求数增加（头部最多 512 个请求），对 CDN 的实际影响未测。



**用户诉求**：① 99% 卡住要有兜底 ② 确认限速期 5 分钟再试一次换链，没提速再等 5 分钟
③ 顺序写「固态机械都该能用」，要修好。

**改了什么**
- 停滞看门狗（`DownloadService`）：已收字节连续 6 分钟不增长 → 报失败而不是「已取消」；
  三个豁免：暂停、阶段非空（合并/写盘/校验）、总长未知。判据取 `max(网络已收, 已刷盘)`，
  否则顺序写背压时 `Position` 冻住会被误判（`Chunk.Position` 是在 WriteAsync 之后才 +=）。
- 停滞换链配额（`FusionDownloader`）：`LinkRefreshReason.Stalled` 只换一次，第二次直接失败，
  文案写明「进度已保留，点重试接着下」。
- 换链改冷却制：首次掉速先换一次；换完没回线 → 记 5 分钟冷却（`LimitCooldownSeconds=300`），
  期内只记录不动手；到点再真换一次。换链有效后也至少隔 60 秒（`MinHealIntervalSeconds`）。
  **撤掉上一轮的同主机跳过** —— 叠在冷却制上会导致冷却到点也跳过、永远不真换。
- 顺序写（`SequentialFileStorage`）：刷盘移出 `_gate`（锁内只摘连续块，锁外写，写完才推进 `_flushed`）；
  单次最多摘 4MB 合并写；窗口满的等待从 `Task.Delay(10)` 改成 `_spaceSignal` 唤醒；
  **`position == _flushed` 的块无条件接收**（窗口满时头块进不来会死锁，原来就存在）。
- 头片（覆盖已刷盘位置的那片）在整体限速时仍允许换一次连接 —— 它是顺序写流水线的咽喉。
- 掉队连接重连补两道闸（`SuppressSlowReconnect` + `SpeedReconnectGovernor`），
  与慢检测分支口径一致；实测限速期一轮漏出 605 次重连。

**验证到哪**
- 编译 0 错误；`SELFTEST_OK`，**764** 条 PASS（新增 5 条 `seqstorage.*`：无死锁、内容、长度、
  `Length` 语义）。部署 `GeZiRelease`（`efc6b895`），包 SHA-256 `fad99585`，包内 exe 与 bin 一致。

**什么没验证**
- **机械盘顺序写性能仍未实测**（本机只有一块 SSD）。
- 限速期 5 分钟节奏只在代码层成立，需真机跑一轮看日志里「确认限速期」是否每 5 分钟一次。
- 头片换连接的效果没有对照数据。

：实心几何被当描边图标用了

**用户反馈**：「点击任务右键之后的重试图标太丑了，不能用我常用的图标库里的图标吗」。

**根因**：项目的图标本来就是一整套 Lucide 手抄几何（`Resources/Icons.xaml`，24×24），
绝大多数是**描边**路径，菜单里统一用 `Stroke` + `StrokeThickness=1.7` 渲染。
唯独 `IconRefresh` 是**实心**几何（`F1` 前缀 + 闭合环带 + 实心三角），只能上 `Fill` ——
而任务右键菜单和「刷新中…」的转圈都拿它配了 `Stroke`，画出来是实心图形的一圈轮廓：
箭头变成两团乱线，所以丑。

**改了什么**
- `Icons.xaml` 新增 `IconRefreshStroke`（Lucide `refresh-cw` 描边版，ISC 许可，24×24）。
  保留 `IconRefresh` 给需要填充的场合（工具栏「刷新」按钮用的是 `Fill`，语法正确，未动）。
- 任务右键「重试下载」改用 `IconRefreshStroke`。
- 「刷新中…」的旋转 spinner 同样改用描边版（同一个错误）。
- 用 WPF 的 `Geometry.Parse` + `RenderTargetBitmap` 把新几何渲染成 PNG 核对形状，
  确认是两个圆弧 + 两段箭头，不是乱线（本地临时脚本，未入库）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `ae902d9e` 与 bin 一致；
包 SHA-256 `1b8e2d15…`。

**什么没验证**：没有在真界面里右键看实际效果（要看菜单需要先有失败任务），
只核对了几何渲染。14px 显示下的笔画粗细观感未验。

---

## 2026-11-22 下载前检查磁盘空间，不足就弹窗

**用户诉求**（第二次提）：「我下载文件的时候磁盘内存不够你怎么没给弹窗提示呀」。

**实情**：整个程序**没有任何一处**在下载前看目标盘剩多少。引擎里有现成的
`FileHelper.ThrowIfNotEnoughSpace`，但从头到尾没人调用（而且是 internal，UI 层够不着）；
磁盘满了只能等下到一半写盘抛 IOException、任务失败，用户事后才知道。
（网盘容量那条也只是日志一行、没有弹窗 —— 这一条本轮仍未做。）

**改了什么**
- `MainWindow.Tasks.cs` 新增 `EnsureDiskSpaceForJobs(jobs)`，在 `RunJobsCoreAsync` 开头调用：
  这批文件总大小（读 `job.Pending.Size`）对比目标盘剩余空间，不够就 `AppDialog.Show`
  弹「磁盘空间不足」——列出需要多少、剩余多少、还差多少，按钮「仍然开始 / 取消」。
- 取消时把刚加进任务列表的行一并移除，不留「排队中但永远不动」的僵尸行。
- 新增 `FreeSpaceOn(dir)`（`DriveInfo.AvailableFreeSpace`，引擎内部类够不着）。
- 三条兜底：算不出大小（`Size=0`）、查不到磁盘（UNC / 盘未就绪）、任何异常 —— 一律放行。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `c2f1d46f` 与 bin 一致；
包 SHA-256 `a4c5b4d4…`，包内 exe 与 bin 的 SHA-256 均为 `d2a9c108…`。

**什么没验证**：弹窗本身没真机试过（要造一个「磁盘剩余 < 文件大小」的场景）。`TaskItem`/主窗口
在主程序集里，自检工程引用不到，也没法写断言。链式取链路径每块都会调一次检查，理论上磁盘持续变少时
可能连续弹窗，实际体验未验。

**下一步**：把「网盘容量不足」也做成下载前提示（`QuarkClient.GetCapacityAsync()` 现成，能算剩余）；
再跑一次下载，故意把目标盘剩到小于文件大小，看弹窗文案与「取消」后的行清理是否正常。

---

## 2026-11-22 池改回单向消费：实测否定「复用旧链能恢复速度」

**上下文**：上一轮把池改成「带冷却的轮换」，用来验证用户假设「每条直链有阶段性配额，歇一阵复用又能快」。

**实测结果（15:27~15:31 那轮，日志实证）**：整个下载只在 15:27:48 取过一次链（3 条），之后七次换链全是池内复用，`池内 3 条` 从头到尾没变过。「上一条均速」分别是 7.2 / 4.1 / 4.3 / 3.7 / 4.6 MB/s——**没有一次过 5 MB/s 掉速线**。每次换完短暂冲到 7.0~8.7，十秒后掉回 3.5~4.5。
对比同一天用「新链」时：单次冲 16.11（15:14:19）、新任务 28.10（14:54:44）。

**结论**：快的是**新签发的链**，不是「哪条链」。复用旧链即使全断重连也还是低配额，30 秒冷却远不够恢复（也可能根本按 IP/账号限，不按链）。

**改了什么**
- `FusionDownloader` 的池改回单向消费：`List<string>` + `linkPoolCursor`，一路往前，用完立刻 `AlternateUrlsRefresher` 重新取三条。加锁（`linkPoolGate`）保留，因为热切换在任务线程取链。
- 删除 `GeZi.Core.Support.LinkRotationPool` 及其 10 条 `pool.*` 自检（不再使用，不留死代码）。
- **保留**这一轮其他有用的东西：一次性全断（`RequestReconnectUnfinished` 先 `ResetSpeedReconnects`、覆盖 `_splitChunks`）、采样跳过换链后前 5 秒、`healFutileStreak` 用平均速度判定（节流实测已生效：6 秒 → 16 秒 → 30 秒）、日志带「上一条均速」、界面速度/车道平滑。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `c1f8fe87` 与 bin 一致；包 SHA-256 `19f686df…`，包内 exe 与 bin 的 SHA-256 均为 `9afb6fd4…`。

**什么没验证**：改回单向消费之后「能不能回到 16~28 MB/s」还没跑过。按日志推断应该能（新链才快），但没实测。

**下一步**：跑一次，看每次换链是否都落在新链上、速度能否回到 15 MB/s 以上。如果改回去还是不行，那说明连「新链」也不再给满配额，就是 IP/账号级限速，该停下来做用户提示，不再动换链逻辑。

---

## 2026-11-22 链池改成带冷却的轮换（验证「每条直链有阶段性配额」）

**用户假设**（有日志支持）：「夸克对每一条直链有阶段性限额，刚开始给你很大的流量然后限速，等一段时间再用这条直链又可以快。所以三条直链可不可以复用。如果三条都被限速考虑再取新的。」

**日志证据**：新任务 11 秒到 28.10 MB/s 后一路滑到 4.7；第 6 次全断重连后 11 秒冲到 16.11 MB/s，十秒后又掉回 4.2 —— 两次都是「新的就快、用一会儿就慢」。

**原来的问题**：池只单向消费（`linkPoolCursor` 一路往前），用过的链永不回头，等于把三条可轮换的资源当三次一次性消耗品；而且没有任何「这条链现在还能不能快」的记录。

**改了什么**
- 新增 `GeZi.Core.Support.LinkRotationPool`：每条链记 `LastUsedTicks` / `CooldownUntilTicks` / `CooldownMs` / `LastAvgBps` / `UseCount`。
  选链规则：排除当前链，在**已过冷却**的候选里取「最久没用」的；三条都在冷却返回 null → 调用方去取新链（池容量 6，超出淘汰最久没用）。
  结算规则：一条链用完后的**平均**速度达到掉速线 → 冷却复原到基础 30 秒；没达到 → 翻倍（封顶 180 秒）。
- `FusionDownloader` 的池换成它；热切换与外层重建两条路径共用同一个局部函数 `ResolveNextLinkAsync()`（消除了上一轮「池有两个消费者、逻辑写两遍」的问题）。
- 采样窗口刻意**跳过换链后前 5 秒**（冲高期），把「上一条链均速」记进日志：`上一条均速 x.x MB/s`。
- 节流 `healFutileStreak` 改用这个**平均**速度判定（原来用峰值，被换链后的冲高永远判「有效」，实测 15:13 连换 7 次）。
- 顺带修两处「全断断不干净」：`RequestReconnectUnfinished` 里先 `ResetSpeedReconnects()`（原来额度用完的分片会丢掉重连标记、连接继续挂旧链，日志里「第 2/3 次」一百多条），并把 `_splitChunks`（抢占切出的后半段）一起纳入遍历。
- 自检加 10 条 `pool.*`（选链、排除当前、跳过冷却、全冷却返回 null、冷却到期复用、结算复原/翻倍、容量淘汰、去重）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 769 项；部署 md5 `bfb2265f` 与 bin 一致；包 SHA-256 `c85335ef…`，包内 exe 与 bin 的 SHA-256 均为 `90bfec34…`。

**什么没验证**：这套「冷却后复用同一条链能恢复速度」的核心假设一次真机没跑过 —— 它本来就是拿来验证假设的。冷却 30 秒、翻倍上限 180 秒、跳前 5 秒采样这些参数全是猜的。日志里会带「上一条均速」，跑一次十分钟就能看出假设成不成立。

**下一步**：跑夸克大文件十分钟，看日志里同一条链复用后均速是否回到掉速线以上。回得来 → 调参数（冷却时长）；回不来 → 说明配额按 IP/账号算，这套轮换该整个撤掉，改成「明确提示用户正在限速」。

---

## 2026-11-22 回到本源：一次全断 + 界面平滑，归零只发生在数据里

**用户纠正**：「你忘了最开始我只想让你干什么吗，我只是想让换链的时候速度车道都变为零的界面消失在用户眼中看起来更好」「热切换其实还行，但是我感觉要一次性把所有链接断开然后再重新连就能再次像之前一样跑到 20 兆」「是不是把我链接池也改了」。

**认账**：上一轮我为了「能不能更快」去改引擎策略，把「界面不归零」这个原始诉求丢了；分批重建反而把低谷拉成 64 秒窗口（8 批 × 8 秒），而换链判定是 16 秒一轮，三批叠着跑——全程都在重建，速度在 3.7~5.2 晃（15:04 实测），比一次全断更差。链池方面：规则没动，但我在热切换路径里复制了一段池轮换代码 + 加了锁，等于池有了第二个消费者，这个要抽公共方法（下一轮）。

**改了什么**
- `FusionDownloader`：热切换成功后**一次性** `RequestReconnectUnfinished()`（不再分批），512 条连接同时断流、用新直链重建；删掉 `ShouldBatchReconnect` 与 `RequestReconnectBatch`。
- 判据修回正轨：`absArmed` / `worthHealing` 改用**全局峰值** `globalPeakBps`（跨轮不清零），换链后 `peakSmoothBps` 重新清零 —— 这样既不会「卡死后永不自愈」，`healFutileStreak` 的节流也重新生效（上一轮的连环换链就是它俩撞出来的）。
- `TaskItem.DisplaySpeed`：下载中状态走「保持 + 衰减」——新值掉到幽灵值 1/3 以下时不立刻采纳，按每秒 ×0.7 衰减，几秒内平滑落到真实值。暂停/完成/失败不受影响。
- `TaskItem.ActiveConnections` / `LaneFilled` / `LaneText`：下载中状态下活跃数掉到 0 时保留上次亮灯数最多 8 秒（比诊断快照的 5 秒周期长），真停下来立刻清零。
- 自检删掉两条 `panheal.batch_*`（分批已移除）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `7eda64bc` 与 bin 一致；包 SHA-256 `9b70d4d5…`。

**什么没验证**：界面平滑只能真机看——`TaskItem` 在主程序集里，自检工程引用不到，没法写断言。一次性全断后速度能否回到 20 兆也没跑过。衰减曲线（每秒 ×0.7、阈值 1/3）是拍出来的初值，实际观感可能偏慢或偏快。

**下一步**：真机跑夸克大文件，看两件事——换链那几秒车道和速度是否连续不闪，以及一分钟内速度能否回到 20 兆以上。再把热切换里那段复制的池轮换抽成和外层共用的方法（池规则不变，只消除重复实现）。

---

## 2026-11-22 换链之后必须重建连接：四家统一换链，分片多的分批

**用户原话**：「之前换链虽然说中间会重新加速从零开始，但确实重新跑到 20 兆，现在怎么回事儿」「肯定是直链的问题」「链接池是有用的，你不要给我改这个东西」。

**关键纠正**：上一轮我把「换链能提速」误判成「换到了更好的链」，于是给夸克判了「不换链」。实测证明真正起作用的是**换完之后连接有没有重建**——原来是 `CancelAsync` + 新 service，512 条连接全部换新，速度确实回到 20 兆以上；热切换只改地址，512 条旧连接一个没断，等于没换。日志对照：14:54:34 新任务（全新连接）28.10 MB/s；14:38:30 热切换后 4.5 MB/s 纹丝不动。

**改了什么**（链池一行未动，取链频率与池轮换逻辑保持原样）
- `PanHealPolicy.ActionFor` 四家统一返回 `HotSwitchLink`（`None` 保留但当前无人走）。
- 新增 `PanHealPolicy.ShouldBatchReconnect`：迅雷不分批（16 路一次断完就是 16 次握手），其余分批。
- 新增 `DownloadService.RequestReconnectBatch(batch, batches)`：按 `Package.Chunks` 顺序按比例切批，只给这一批的未完成分片打 `RequestExternalReconnect`。
- `FusionDownloader` 热切换成功后：分批时起一个 8 批 × 8 秒的任务逐批重建（全程至少七成连接在传），迅雷走一次全断（`RequestReconnectUnfinished`）。
- 日志改为「未完成分片分 8 批改用新链（每批间隔 8 秒）/ N 个分片立即改用新链」。
- 自检 `panheal.*` 跟着改：四家都要换链、夸克分批、迅雷不分批。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 761 项；部署 md5 `c03cbe5e` 与 bin 一致；包 SHA-256 `7f90ff36…`，包内 exe 与 bin 的 SHA-256 均为 `0aabaa51…`。

**什么没验证**：分批重建本身没真机跑过——8 批走完要 64 秒，期间速度曲线是不是「缓降再回升」只能靠推算；也还没证明走完之后速度是否真能回到 20 兆（如果回不去，说明是 IP 时间窗限速，不是直链问题，那客户端再折腾也没用）。

**下一步**：跑一次夸克大文件，等它掉速触发自愈，看日志出现「未完成分片分 8 批改用新链」以及一分钟后的总速度是否回到 20 兆以上。回不去就说明该换思路（给用户明确的「正在限速」提示），而不是继续改换链逻辑。

---

## 2026-11-22 降速自愈按网盘分流：夸克/UC/阿里不换链，只有迅雷换

**用户原话**：「不同的网盘有不同策略」。上一轮热切换上线后实测：夸克 30 MB/s 掉到 4.4，热切换成功但速度一动不动，而且此后再也不自愈。

**日志实证**（`GeZi.log` 14:38:18~14:39:18）：29.91 → 8.84 →（14:38:30 热切换）→ 4.51/4.49/4.47/4.48/4.46，四十几秒钉死在 4.4~4.5，且一条后续自愈都没有。

**三层根因**
1. **链池同主机**：14:39:32「已取出 3 条直链，分布在 1 个主机（dl-pc-zb.drive.quark.cn）」—— 换链只换签名，服务端按主机限速，换哪条都一样。这是决定性的：换链本身没有提速空间。
2. **温和热切换在满连接下等于没换**：512 路在飞连接全挂旧链，分片 1.45 MB、单连接 8.6 KB/s → 一片要 170 秒才下完，三分钟后新链才被用上。
3. **我上一轮引入的锁死**：换链时把 `peakSmoothBps` 清零，而换链前提是 `worthHealing = peakSmoothBps >= 掉速线`；清零后新速度 4.4 永远够不到 5，于是再也不自愈。

**改了什么**
- 新增 `GeZi.Core/Support/PanHealPolicy`：按 PanKind 给动作与阈值。
  夸克/UC/阿里 → `None`（单主机或单 IP 总带宽，换链无效）；迅雷 → `HotSwitchLink`。
  阈值也按家分开：夸克 5 MB/s、UC 2、阿里 1、迅雷 0.5（迅雷峰值实测 0.6~1.5，用 5 永远触发不了）。
- `FusionDownloader`：`None` 时只记录一条 `[诊断] 降速观察…`（只进 GeZi.log）并复位连击，不 cancel、不换链；`HotSwitchLink` 时才走热切换。
- 热切换成功后**不再清零峰值**（速度是连续下降的，旧峰值仍可比），改为只重置爬升时间与连击数 —— 修掉「卡死后永不自愈」。
- 新增 `DownloadService.RequestReconnectUnfinished()`：给未完成分片打 `RequestExternalReconnect`，让它们在下一轮读取循环开头断流、用新链重连（解决「要等三分钟」）。
- `IsDiagnosticOnly` 认 `[诊断]` 前缀，该行不进界面。
- 自检加 12 条 `panheal.*`（四家的动作、阈值量级、阈值顺序、理由文案）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 759 项；部署 md5 `98b64ebe` 与 bin 一致；包 SHA-256 `02440474…`，包内 exe 与 bin 的 SHA-256 均为 `91a7c6f5…`。

**什么没验证**：迅雷热切换 + 重连在真机上没跑过（本机是夸克任务，走 `None` 分支，只验证了「不做动作」）；`RequestReconnectUnfinished` 一次性断掉全部未完成分片会不会造成比预期更长或更短的低谷，未知。夸克降到 `None` 之后，速度掉下来时界面不会有任何提示（只在 GeZi.log 里有一条「降速观察」），用户可能觉得程序卡住了 —— 是否需要一条可见提示，待定。

**下一步**：跑一次迅雷下载，确认日志出现「已换新直链，N 个分片改用新链继续」且速度真的回升；再跑一次夸克，确认降速后日志里有「降速观察…夸克的多条直链都在同一台 CDN 主机上」而不是反复换链。

---

## 2026-11-22 换链改成「热切换」：连接不断、速度不归零，顺带迅雷 6/8 档

**用户诉求**：「换链的时候还是有瞬间在界面上看到的左边车道现场归零并且下载速度速度也消失不见」「日志里为什么有这么多合并多少项」「给迅雷网盘增加一个六线程档还有8线程档」。

**根因**：`FusionDownloader` 判掉速后 `service.CancelAsync()`，整个 `DownloadService` 被丢掉、外层 `new` 一个新实例。四层代价同时发生：连接池全灭（16 次 TCP+TLS 握手空窗）、速度计从 0 起、`DiagnosticsSnapshot` 读到活跃连接 0（车道全灰）、5 秒平滑要重新爬。日志实证 13:38:58 自愈 → 13:39:01「总速度 0 B/s」→ 13:39:11 才回到 2%。上一轮的分片级换链只覆盖 401/403/412，没碰到这条路径。

**改了什么**
- `DownloadService.HotSwitchLink(address)`：只对模板请求 `Request.Redirect`，改的是「下一次请求用哪个地址」，在飞的连接继续用旧链把手里的分片下完。连接池、速度计、进度适配器原地不动。
- `FusionDownloader` 的降速自愈：从「`CancelAsync` + continue 重建」改成「异步取链（池轮换 / 重取多链 / 单链兜底）→ `HotSwitchLink` → 重置本轮判定窗口（`roundStartTicks`、`peakBps`、`peakSmoothBps`、`lowStreak`、`lastEvalTicks`）」。取不到链才退回原来的 `CancelAsync` 重建，兜底还在。
- `linkPool` / `linkPoolCursor` 加锁：热切换在线程池里取链，与外层重建路径互斥。
- 迅雷单独档位 `XunleiThreadPresets = { 6, 8, 16, ... 4096 }`；设置弹窗里四家的初值、恢复默认、写盘都改成按网盘取对应数组，杜绝「下拉显示 8、实际写进去 16」。默认值仍是 16，只放开可选范围。
- 日志去重摘要行（「（同类 N 条已合并）」）降为诊断级，界面不显示、只进 GeZi.log —— 那份诊断包里 1166 行有 319 行是它，占 27%。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 747 项（新增 3 条 `progress.*` 钉住引擎 Percent 语义）；部署 md5 `1119eede` 与 bin 一致；包 SHA-256 `44940eab…`，包内 exe 与 bin 的 SHA-256 均为 `cc2e3389…`。

**什么没验证**：热切换本身没有真机跑过 —— 没验过「自愈发生后速度曲线是否真的不断崖」、也没验过「旧连接自然结束时新链能不能及时接管」的过渡期表现。迅雷 6/8 档只验证了候选数组与写盘路径，没有实测 8 路下 503 是否真的减少。另外热切换线程写判定变量没有 volatile，理论上回调线程可能晚几秒看到新值（不会出错，只影响判定时机）。

**下一步**：真机跑迅雷限流的大文件，看日志出现「已换新直链，连接与速度不中断」而不是「中断本轮重新取链」，同时速度曲线和车道都不该再掉到 0；再把迅雷调到 8 路跑同一个文件对比 503 次数。

---

## 2026-11-22 单分片 503 不再判死整任务 + 界面不再一瞬间归零 + 切详细不再卡两秒

**用户诉求**：「在 ui 层面上用户还是能看到一瞬间的归零」「切到详细会卡两秒」+ 一份 13:32 诊断包。

**根因（两条链，都有日志实证）**
- 判死链：迅雷按 16 路并发限流，个别分片持续 503（0107/0130/0131），其余十五路正常下、总进度 35.5%→40.8% 还在涨；
  但 `ChunkDownloader` 的「连续 30 轮无进展」直接抛 `ChunkStalledException` → worker 取消全局 → **整个任务失败**。
  11:18、12:01、12:28、12:30、12:32、12:37、12:39、12:42、12:44 共九次，每次都从 41% 重来。
- 归零链：`Percent = Total > 0 ? Done*100/Total : 0`。service 重建（失败重试 / 降速自愈）头几帧拿不到总长，
  `Total = 0` → `Percent = 0` → 任务行照抄 → 进度条归零、文本变「—」，3~10 秒后才跳回真实值。
  证据：用户日志 12:35:09「总进度 —」→ 12:35:19「42.4%」；本机日志 13:39:01「总进度 —」。
- 切档卡顿：`OnLogLevelChanged` 两个方向走同一个 `RebuildLogBox`，差别全在渲染量 —— 同一天日志里简单 87 行、详细 1079 行，
  `LogBox` 是 `TextWrapping="Wrap"` 的 TextBox，一次赋 2000 行要逐行折行排版。

**改了什么**
- `Chunk`：新增 `MarkCooldown` / `IsCoolingDown` / `CooldownRemainingMs` / `ClearCooldown`；`Clear()` 一并重置计数与冷却。
- `DownloadConfiguration.StalledChunkCooldownSeconds`（默认 30 秒）。
- `ChunkDownloader`：熔断不再抛异常，改为 `MarkCooldown` + 计数清零 + **正常返回**；
  502/503/504 也走 `TryRefreshLinkAsync` 换链，但**记一轮无进展**（有界，避免服务端整体不可用时无限换链空转）。
- `DownloadService` worker `finally`：冷却中的分片延迟 `cooldownMs` 后再放回队列，连接立刻释放给别的分片。
- `MainWindow.Tasks.cs`：`Total <= 0` 的帧只更新速度，不覆盖 `Percent` / `Done` / `Total`。
- 日志：`LogVisibleMaxLines = 800` 按**可见行**截断（顶部注明省略条数指向 GeZi.log）；增量 `AppendText` 累积 200 条整体重建一次。
- 自检加 12 条 `chunk.cool_*` / `chunk.stall_*` / `chunk.clear_*`。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 744 项；部署 md5 `a2f98c32` 与 bin 一致；
包 `artifacts/test/GeZi-v2.4.4-win-x64.zip` SHA-256 `c5f48738…`，包内 exe 与 bin 的 SHA-256 均为 `96e92982…`。

**什么没验证**：没在真机 503 环境跑过「一片被熔断 → 让路 30 秒 → 自动回队 → 任务不中断」；也没实测切详细是否真回到几十毫秒（只能靠行数推算）。
另外 `ChunkStalledException` 现在没有抛出点，类保留但已成死代码，等真机确认后再删。

**下一步**：真机跑迅雷限流的大文件，确认日志出现「让出连接 30 秒，其它分片继续」而不是「融合引擎失败」，且任务全程不失败、进度不回零。

---

## 2026-11-22 换链改成「分片级」：速度与连接不再重来

**用户诉求**：「每次换链都会让线程以及速度重新开始，希望在无形中就已经换好链」。

**为什么原来做不到**：`ChunkDownloader` 撞到 403 时抛错 → 整个 `DownloadFileTaskAsync` 结束 → 外层 `FusionDownloader` 换链后 `continue`，**重新 `new DownloadService`**。新实例的速度统计从 0 起、连接车道全灭、还要重扫一遍续传表（日志里「续传命中：4100 片」就是那几百毫秒）。所以换链必然「重来」——这不是 UI 问题，架构就是这样。

**改了什么**
- `Request.Address` 加 `Redirect(url)`；新增 `LinkRefreshedException`（零退避、不消耗 FailoverCount）。
- `DownloadConfiguration` 加 `LinkRefresher` 回调 + `TryRefreshLinkAsync`：**3 秒内复用同一条新链**（512 路同时撞 403 时只取一次），取链异常吞掉不崩分片。
- `ChunkDownloader`：响应码 401/403/412 → 就地要新链 → `Redirect` → 抛 `LinkRefreshedException` → `Download()` 接住后**原地递归重试**。service 实例、连接数、速度统计、进度全程不动，已下字节一个不重下。
- `FusionDownloader.BuildOptions` 把 `job.LinkRefresher` 注入引擎；外层那一套换链保留作兜底（连续失败/取不到链时仍会重建）。
- 自检加 5 条 `hot_link.*`（重定向、空地址不清链、节流只取一次、回调抛异常不崩）。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 732 项；部署 md5 `ab3d8164` 一致。

**什么没验证**：没有真机跑到「分片撞 403 → 就地换链 → 速度曲线不回零」。要看日志里新加的那行「分片 N 直链已更新（403），原地继续」是否出现、且前后速度没有断崖。另外外层兜底仍在，所以「连续失败到重建」这条老路径没有删，也没有专门验证。

**下一步**：真机跑那个会频繁换链的文件，确认日志出现分片级换链、且「降速自愈：中断本轮重新取链」的次数明显下降。

---

## 2026-11-22 日志三级：简单更少、详细也少、全量进诊断包

**用户原话**：「简单和详细日志都减少，简单更少，详细也减少，真正全部的日志留在诊断包里」。

**实测数据**（`GeZiRelease/GeZi.log` 5289 行）：用户可见（非 `[详]`）729 行，其中「自动登录」72 次、`try args=` 68 次、「已加入下载队列」71 次、「阻止/恢复系统休眠」56 次；`[详]` 里绝大多数是分片慢连接换连、掉队重连、读取超时重试。更关键的是**启动时会把文件日志整段回填进界面**，于是用户一开机就看到昨天几百条重试，印象就是「怎么一直在出错」。

**改了什么**
- 新增第三级 `Trace`（诊断级）：`[调试]`/`[警告]`/`[h2]` 前缀、`续传命中`、`收尾`、`连接租约` → **简单与详细都不显示**，只落盘；落盘前缀 `[诊] `。
- 启动回填跳过 `[诊] ` 行 —— 界面只留该给用户看的，历史去 GeZi.log 里翻。
- 去重从「7 类 UI 白名单」改成**所有日常级都参与**（结果性信息仍豁免），窗口 15 秒 → 45 秒。
- `H2Bench` 那行 `try args=` 原来在判断开关**之前**就打，普通用户每启动一次多一行；现在只有真跑基准才记。

**验证**：`SELFTEST_OK` 732 项（本段无新增断言，日志分级属 UI 行为）；部署 md5 `ab3d8164` 一致。

**什么没验证**：没在真机界面上对比过改前改后的两个视图（这台机器没有 GUI 会话）。按代码推断：简单视图会从「每次会话几十行」降到个位数，详细视图去掉全部 `[警告]` 后大约剩三分之一。

**下一步**：真机启动一次，看简单视图是否只剩登录/入队/完成这类；点「详细」确认分片重试确实消失了。


---

## 2026-11-22 修「换链后进度倒退」：ETag 变了不等于换了文件

**用户反馈**：「软件换链的时候似乎还是会进度倒退」。

**根因**（不是界面，是真把进度删了）：`FusionDownloader` 每换一次直链都会 `continue` 回循环顶部、**重新 `new DownloadService()`** 再下；新实例会重新探测资源标识（`Range: bytes=0-0` 拿 ETag/Last-Modified）并重读续传状态。而换链拿到的通常是**另一个 CDN 节点的新签名地址**，ETag 跟着变是常态 —— 原来 `LoadResumeAsync` 里「标识变了 → `ClearResumeAsync()`」的判据把这种正常情况当成「换了另一个文件」，于是每次换链都把进度删光从头下。

我上一轮只补了「本次没探测到标识」那条分支，**漏了「探测到了但和旧的不同」** —— 而换链恰恰最容易走这条。

**改了什么**
- 新增 `GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable`：资源标识只用来**证明相同**，不能单独**证明不同**；标识不同或本次没探测到时，一律交给本地源文件指纹（`总长|网盘|fid`，来自任务定义、与网络无关）裁决。
- `LoadResumeAsync` 里原来那两段（`hasNow && hasOld` 不同 / `!hasNow && hasOld`）合并成这一处判断；标识变了但指纹一致时**保留进度**，只记一行「可能是换链换了 CDN 节点」。
- 自检新增 6 条 `resume_guard.*`，其中「标识变了但指纹一致 → 必须保留」就是这次的回归测试。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **727** 项；部署 md5 `f154a2d4` 一致。

**什么没验证**：没有真机跑到「速度低触发降速自愈 → 换链 → 看进度是否连续」。日志里应该能看到新加的那句「资源标识已变化…但本地源文件指纹一致，保留续传进度」；看不到就说明这条路径没被触发（或换链拿到的 ETag 恰好一致）。

**下一步**：真机跑一个会触发换链的大文件，盯日志这两句：换链那句「降速自愈：已换新直链」之后应紧跟「保留续传进度」，进度条不该回跳。


---

## 2026-11-22 取链失败也能续：直链与请求头加密落盘 + 快照 1 秒

**来源**：与 YunX（云析）对比后挑的两条。它有 `DownloadTuning`（参数集中、500ms 落盘）和「请求头加密入库」两处做法，我们两处都更保守，保守的代价在这次事故里都显出来了。

**改了什么**
- 新增 `GeZi.Core.Support.LinkSnapshot`：把「上次用的直链 + Cookie/Referer/UA/Origin」打包，用 `SecretProtector`（Windows 上是当前用户 DPAPI）加密；`PendingTask.LinkSnapshot` 随任务落盘（Order 27，旧记录缺省为空）。加密失败**不落明文**，直接放弃快照。
- `ResumePendingBatchAsync`：取链失败时先试存量快照 —— 断网、网盘维护、分享失效、账号被切这些情况下，用上次的直链把剩下的下完。链真过期了引擎会如实报 403/401，用户照样看得见原因。**这一步是纯增益**：原来这些情况直接 skip，现在多一次机会（红线 14）。
- 续传快照间隔 3000ms → **1000ms**：512 路跑满时 3 秒就是几 MB 空白，强杀/断电要重下；快照只有几十 KB，多写两次的代价小得多。
- 自检加 6 条 `link_snapshot.*`，其中一条专门断言「密文里不许出现 Cookie 或域名片段」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **721** 项；部署 md5 `e7d675d7` 一致。

**什么没验证**：没真机验证「断网后点继续下载会用存量链跑起来」—— 要真断网才能试。也没验证直链的实际有效期（各网盘从几小时到几天不等），所以「存量链能用多久」是未知的，只能说不行时会报错而不是判死。
另外**没有**照搬 YunX 的「参数集中化」（`DownloadTuning` 单例）：那属于重构，收益偏内部，而且上一轮审计已确认「机制不多余，只是没聚到一处」，不该顺手大动。

**下一步**：真机断网试一次续传；若存量链普遍很快过期，可以考虑在快照里存签发时间，界面上标「上次的链还剩多久」。


---

## 2026-11-22 把「换账号续传」的提示开回来（带兼容判据）

**为什么之前关掉了**：阿里/迅雷的账号指纹原先用设备号，同一账号换登录方式就变，误判成「换了账号」，所以 11-22 中午只能先把它整条关掉（返回空串＝不校验）。

**现在有了可靠的 id**（阿里 `user_id`、迅雷 `sub`），可以开回来 —— 但不能直接开：历史待续传记录里的 `AccountTag` 是 `dev:xxx`，新算出来的是 `aid:xxx`，格式不同、天然不等，直接比会把**所有**老任务标成「可能换过账号」，正是这一整轮在修的误报。

**改了什么**
- `AccountIdentity.Comparable(a, b)`：前缀相同且属于稳定类（`aid:`/`pus:`/`uid:`/`ctk:`）才允许比较；`dev:`（登录方式级）与 `raw:`（含轮换 token）一律不可比。
- `ComputeAccountTag`：阿里用 `_settings.AliyunUserId`、迅雷用 `_settings.XunleiWebSub`，算出 `aid:`；拿不到 id 仍返回空串（＝不校验，红线 14）。
- 两处校验（`CheckAccountMismatch` 续传、`CheckItemAccountMismatch` 换链）在「不相等」之后加一道 `Comparable`：不可比就当没事，只记日志不提示。
- `Settings.AliyunUserId` 新增；登录成功时落盘账号 id（空值不覆盖已有）。
- 自检加 6 条 `account_identity.cmp_*`，共 **715** 项。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 715 项；部署 md5 `892bda23` 一致。

**什么没验证**：没有真机走一遍「两个迅雷账号切换后续传」确认提示真的出现、且不误报 —— 这需要两个真实账号。另外 `XunleiWebSub` 只在**网页登录**路径写入，用令牌登录（短信那套）的账号算不出 `aid:`，仍然不校验；要让那条路也有身份，得把 `XunleiLoginResult.UserId` 也存下来。

**下一步**：把 `XunleiLoginResult.UserId` 落盘（账号登录路径也能算身份），然后做一次双账号真机验证。


---

## 2026-11-22 阿里的账号 id 接上：档案不再靠昵称和设备号

**上一轮留下的洞**：迅雷的账号 id（`sub`）能从凭证串里解析了，但阿里的 `user_id` 不在凭证串里（凭证只有 `rt:…` / `at:…`），
所以阿里的档案身份仍靠「昵称 + 设备号」——同昵称不同账号、换设备都会多出一份档案（11-03 那次 `accounts/aliyun/` 堆 2 份）。

**其实数据早就在手里**：`AliyunClient.ValidateAsync` 调 `/v2/user/get` 时**本来就取了 `user_id`**（设备签名要用，存在 `_userId`），
只是没暴露出来。所以这轮只是把它露出去，不用新增一次网络请求。

**改了什么**
- `IPanProvider` 新增 `AccountId`（稳定 id），四家实现：阿里返回 `user_id`，夸克/UC/迅雷返回空串
  （它们的身份来自 Cookie 或凭证串，由 `AccountIdentity` 解析）。
- `AccountIdentity.Fingerprint(credential, accountId)` 加可选 id 参数，**优先于**任何解析。
- `AccountStore.StableCookieFingerprint` / `Save` 同步加可选 `accountId`，档案查重与「同名不同号加后缀」都按它判。
- `ApplyProviderLoginAsync`：先取 `provider.AccountId`，取不到再从凭证串解析（迅雷走这条），档案 key 与存档都用它。
- 自检加 2 条（显式 id 必须优先、且压过 Cookie 字段），共 **709** 项。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 709 项；部署 md5 `4932345a` 一致。

**什么没验证**：阿里的 `user_id` 只在 `ValidateAsync` 成功后才有值 —— 若登录流程里取资料失败，档案仍会退回昵称+设备号。
旧档案同样不迁移（与上一轮同一个取舍）。
另外**没有恢复** `ComputeAccountTag` 的账号校验：现在阿里/迅雷仍返回空串（=不校验）。
理由：旧记录里的 `AccountTag` 是 `dev:xxx`，新算的是 `aid:xxx`，两者天然不等，贸然恢复只会把历史任务全标成「可能换过账号」。
要恢复得先做「两侧都是 aid: 才比较」的兼容判据，那是下一轮的事，不做半成品。

**下一步**：`ComputeAccountTag` 对阿里/迅雷改用 aid + 兼容判据，把「换账号续传」的提示真正开回来。


---

## 2026-11-22 账号身份：把「谁是同一个账号」收敛成一份判据

**怎么找到的**：按要求通盘审机制冲突。全项目统计出「当前账号」有六种表示（`Who` 20 处、`CurrentAccountKey` 16、`AccountTag` 46、`AccountKey` 32、`StableCookieFingerprint` 18、`ComputeAccountTag` 12），其中**同一件事有两套指纹实现** —— 11-03 修过 `AccountStore.StableCookieFingerprint`，11-14 修过 `ComputeAccountTag`，各改各的，本轮第三次踩同一个坑（设备号当账号身份）。

**更关键的发现**：真正的账号 id 一直躺在凭证串里没人读。迅雷网页登录的凭证是 `xlrec:at|rt|sub|dev|cap`，而 `ExtractDeviceId` 只认 `xlrec:{json}`（账号登录那条路）—— 于是网页登录恒解析出空设备号，指纹退回「整串凭证」，而整串里含两小时轮换的 access_token。**同一个账号每次续期都算成新账号**，账号列表堆满自己，续传被判「换了账号」；`acctKey` 也退化成纯昵称「迅雷用户」，同名冲突靠加后缀区分。

**改了什么**
- 新增 `GeZi.Core.Support.AccountIdentity`：`AccountIdFrom`（迅雷 sub / user_id）、`DeviceIdFrom`（补上 `at|rt|sub|dev|cap` 形态）、`Fingerprint`（`aid:` 账号 id → `pus:`/`uid:`/`ctk:` Cookie 字段 → `dev:` 设备号 → `raw:` 整串兜底）。
- `AccountStore.StableCookieFingerprint` / `ExtractDeviceId` 改为只做委托，自己那套实现删掉；新增 `AccountIdOf`。旧的 `ExtractJsonField` 随之无调用者，已删。
- `ApplyProviderLoginAsync` 的档案 key 优先用账号 id（`昵称-uid前8位`），设备号只做兜底。
- 自检新增 11 条 `account_identity.*` 断言，其中「同账号换 token 换设备后指纹必须不变」正是这次事故的回归测试。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **707** 项；部署 md5 80538b8b 一致。

**什么没验证**：没有真机登录迅雷确认 `sub` 在网页登录记录里确实是账号 id（只能从 `TryParseRecord` 的第 3 段与 OAuth 语义推断）。旧档案不会被自动迁移——已有 `迅雷用户-xxxxxxxx` 这类历史档案仍留在列表里，用户可能一次性看到新旧两条，得手动删旧的。阿里的账号 id 还没接（要改 `AliyunClient.ValidateAsync` 返回 user_id），本轮只做了迅雷这条。

**下一步**：阿里拿 user_id；然后可以把 `ComputeAccountTag` 对阿里/迅雷的校验恢复回来（现在为了不误伤旧记录仍是空串），判据是「两侧都以 aid: 开头才比较」。


---

## 2026-11-22 失败原因落盘：把「设计好却没接上」的字段接上

**发现**：`PendingTask.ResumeHint` 注释写得很清楚 ——「上一次续传失败的真实原因（人话，直接显示在界面上）。原来失败原因只在日志里闪一下，用户重开软件后什么都看不到」。但全项目只有一处**写**它（缺分享 ID），`SyncPending` 建新记录时根本没复制，界面也没读它。于是这个字段一直是死的：用户重开软件只看到「失败」两个字，不知道上次怎么断的。

**改了什么**
- `SyncPending`：失败任务把 `t.Error`（已经过 `ErrorText.DescribeDownloadError` 翻成人话）写进 `ResumeHint`。
- 「未完成」窗口的每行：副文本从「只有大小」变成「大小 · 上次失败：<原因>」，鼠标悬停看到完整原因 + 「进度都在，勾选后点继续下载会从断点接着下」。
- 启动日志的未完成清单也从 `- 文件名 [失败]` 变成带上原因 —— 以后用户发日志就能直接看出上次为什么断。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 696 项；部署 md5 `6419c334` 一致。

**什么没验证**：界面文案没截图确认（无真机 GUI），只保证绑定的字段有值。以及 `t.Error` 对**续传阶段**的失败（取链失败，任务根本没建起来）不适用 —— 那种失败不会进任务列表，走的是通知条那条路。

**下一步**：故意制造一次中途断网 → 重开软件看「未完成」里那一行是不是写着上次的原因。

---

## 2026-11-22 病根复盘：同一个错误在三个层各犯了一次

「拿**设备号**当账号身份」这件事，代码里出现了三次，前两次都是「修了一个症状、埋下另一个」：
1. `ComputeAccountTag`（续传账号校验）—— 2026-11-14 从 token 改成设备号，本轮证明设备号是**登录方式级**的，已改为阿里/迅雷不校验。
2. `AccountStore.StableCookieFingerprint`（账号档案查重）—— 2026-11-03 同样从 token 改成设备号，**至今未改**。后果：同一迅雷账号换个登录方式可能建出第二份档案，用户删除再登录（日志 10:54:12 就是）。
3. `SourceKey` 的 `总长|网盘|fid` 里的「总长」—— 不是设备号，但同一类错误：把**不确定的值**当成身份的一部分，已修（`SourceKeyRule`）。

**为什么没改第 2 处**：改它需要「账号合并策略」—— 指纹认不出来时，覆盖还是新建？覆盖会毁掉真正属于另一个账号的档案，新建会让同一账号重复。目前的行为（同名 + 指纹不同 → 加后缀）是保守且安全的：宁可多一份，不毁一份。真要修，得先有「按昵称+头像+首次登录时间」的合并规则，风险高于收益，本轮不动，**列为已知隐患**。


---

## 2026-11-22 续传进度不再被元数据缺失白丢

**为什么要做**：用户要「最好的体验」。账号误判修好之后，还有一类更隐蔽的坑 —— 进度是好的，程序自己把它判成「换了文件」然后从头重下，用户体感就是「续传又坏了」。

**两处判死**（`DownloadService.LoadResumeAsync`）
- 本次探测拿不到 ETag、而记录里有时，**一律丢弃**。可 CDN 不回 ETag、走 OpenSSL 桥、探测超时都会让标识拿不到 —— 本地指纹（`总长|网盘|fid`，必然有值）本来就能证明是同一个文件。
- 指纹整串比较：`?|3|fid`（建记录时还没测到大小）对 `8666546176|3|fid` 判成换了文件。

**改了什么**
- 新增 `SourceKeyRule.Same`：网盘 + Fid 一致时，总长有一侧是 `?` 就算同一文件（长度还有 `ResumeState.TotalBytes` 那道校验兜着）。
- `LoadResumeAsync`：无 ETag 时先让 `SourceKeyRule` 判，证明同一文件就**保留进度**并记一行日志；只有连指纹都证明不了才丢。
- 指纹严格比较也改用 `SourceKeyRule.Same`。
- 续传失败提示把「账号疑似不同」单独存（`accHint`），不再被取链错误覆盖 —— 现在是「真实原因（另外：这条任务是另一个账号创建的…）」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **696** 项（新增 9 条 `sourcekey_rule.*` 全部 PASS）；部署 md5 `043b7899` 一致。

**什么没验证**：没有真机复现「探测不到 ETag」的场景（要 CDN 不回 ETag 或走 OpenSSL 桥）。`SourceKeyRule` 只有单元级断言，没在真实续传里跑过。放宽后理论上仍有一种串进度风险：Fid 相同、总长未知、恰好同一路径 —— 但 `TotalBytes` 与分片覆盖检查还在前面挡着。

**下一步**：真机找一个走 OpenSSL 桥的 UC 任务，下到一半强杀进程再续，确认日志出现「保留续传进度」而不是「丢弃旧状态重下」。


---

## 2026-11-22 续传不再被「账号指纹」判死（现场事故）

**现场**：用户诊断包（2.4.4 / Win10）。同一个迅雷账号，10:49 令牌登录 → 10:54 删号改网页登录，之后 10:56、11:06 四次点续传全失败，日志一律「跳过续传：这条任务是用『另一个 迅雷云盘 账号』下载的」。而设置摘要是「迅雷云盘: 在线 · 账号 1 个」—— 他从来没换过账号。

**根因**：`CheckAccountMismatch` 拿**设备号**当账号指纹。11-14 那次为躲「token 会轮换」改用设备号，但设备号是**登录方式级**的：令牌登录写 `XunleiDeviceId`、网页登录写 `XunleiWebDeviceId`，而 `ComputeAccountTag` 优先取 Web。同一账号换个登录方式指纹就变 → 判成「另一个账号」→ 直接 `continue` 拒绝续传；用户重登一次指纹再变一次，死循环。雪上加霜的是 `jobs.Count==0` 的兜底提示无条件写「需要登录对应网盘」，把「账号判错」说成「没登录」，把人往错方向推。

**改了什么**
- `ComputeAccountTag`：阿里/迅雷一律返回空串（=不校验）。直链按 fid 取，换账号后 fid 在新账号里不存在，取链自然失败，不会下到别人的同名文件 —— 这道门槛只剩误伤。
- `CheckAccountMismatch` 的两处调用（重启续传、任务栏换链）**只记日志不拦**，照常取链；真换了账号时取链会失败，那时这句才拿来归因。
- 新增 `SkippedResume`（跳过的每条带真实原因 + 是否真缺登录态），`RefreshedLink` 带 `Error`/`NeedLogin`；兜底提示按 `NeedLogin` 分流，其余如实说「没重新取到直链：<原因>」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项；部署 md5 `24d5ea09` 一致。

**什么没验证**：只对着那份诊断日志推的，**没有真机复现**。修好后这条任务能否真续上还取决于迅雷侧：`p.PwdId` 还在不在、分享是否失效、迅雷 API 放不放行 —— 若取链仍失败，现在会显示真实原因而不是「请登录」。`SourceKey`（`总长|网盘|fid`）那道校验若因记录里 `Size=0` 不匹配仍会丢弃续传重下，本轮没动。

**下一步**：装新包后同一条任务点「继续下载」，看提示是不是真实原因；仍失败就把「重新取直链失败的原因」那行日志发来。


---

## 2026-11-22 换链必须用任务自己的上下文（四条账号修复）

**根因**：`RefreshLinkAsync` 取的是「**正在浏览那一家**」的凭证。用户切到别的网盘、或同网盘另一个账号后再点续传，就是拿新账号的 Cookie 去撞旧任务的分享链接 —— 要么 404，要么下到别人的同名文件。同源问题还有三处。

**改了什么**
- `DownloadItem` 加 `PwdId`/`Stoken`/`PanKind`/`AccountKey`（存 `ComputeAccountTag` 指纹），三处构造点填充；`RefreshLinkAsync` 改用 item 自己的上下文（`ClientForKind`/`ProviderForKind`/`BuildShareRefForItem`/`OwnLinksForKindAsync`），`PutLink` 的 kind 也用 `item.PanKind`。指纹不一致走新增的 `CheckItemAccountMismatch` **明确拒绝换链**并说明原因；空串 / 老任务不校验（红线 14 不判死）。
- `AccountStore.FindKeyByCookie` + `_cachedCookieChangedHandler`：按指纹反查归属，查不到就不写档案（原来会把续期 Cookie 写串到另一个账号）。
- 阿里/迅雷 `_settings.CurrentAccountKey` 存档案 `acctKey` 而不是昵称 `Who`，并挪到 `SettingsStore.Save` 之后。
- `DownloadJob.CookieProvider`：引擎每次请求优先向宿主取最新 Cookie（null 才退回快照），`LiveCookieFor(kind, accountKey)` 在三个 job 创建点绑定，账号变了返回 null。`ComputeAccountTag` 的夸克/UC 分支改用 `ClientForKind(kind)`；删掉已无调用者的 `PrimaryAccountKeyOf`。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项；部署 md5 `98cb461` 一致；包 SHA-256 `684a6060…`、包内 exe 与 bin 一致。

**什么没验证**：四条全是代码级推理，**没有真机跑过** —— 切账号后续传是否真被拒、夸克会话续期后下载是否还 401、阿里/迅雷换号后旧任务表现，都没实测；`job.Cookie` 那条的严重度取决于夸克 CDN 是否校验 Cookie。

**下一步**：两个夸克账号 A 建任务 → 切 B → 点续传，看是否提示账号不一致而不是报 404；再跑一次长下载，看会话过期后能否自愈。


---

## 2026-11-19 · 内存治理第二步 + 顺序写重新启用（已构建并部署）

**改了什么**
- `DownloadSizing.MemoryBufferBytes`：从「每任务 512 MB（机械）/ 256 MB（固态）」改成**全局 128 MB 按任务切分**，机械单任务上限 64 MB、固态 32 MB、下限 16 MB。默认 3 任务时机械盘从 1.5 GB 上限降到 ~43 MB/任务。
- `ConcurrentPacketBuffer` 背压改用**真实排队字节**（原来用 `本包大小 × 队列个数`，包大小不等时虚高十几倍），并暴露 `QueuedBytes`。
- **顺序写重新启用**：`NormalizeStorageMode` 改三态（0 顺序 / 1 共写 / 2 自动），先前把 0 一律归一成 1 的一刀切作废；`DownloadScheduler.ResolveStorageMode` 在未显式指定时**按介质自动选**（机械盘→顺序写，固态→共写）；`MainWindow.Misc.cs` 原来硬编码 `FusionStorageMode = Shared`（比归一化更狠，直接让顺序写不可能生效）改为按设置三态走。
- 顺序写**不参与边下边看**（用户明确要求）：`DownloadService` 跳过 moov 优先；`TaskItem.CanPlay` 在顺序写且未完成时返回 false。
- 用户配置 `GeZiRelease\GeZi.config.xml` 的 `<StorageMode>` 由 1 改为 **2（自动）**，原文件备份在 `GeZiTestackups\GeZi.config.20261119.xml`。

**验证到哪**
- `buildcheck` 副本：0 警告 0 错误；`GeZi.SelfTest.exe` → **SELFTEST_OK**，653 条 PASS，新增 13 条 `sizing.*` 断言（三态归一、按介质选路、预算切分与下限）。
- 原地构建 → `deploy.py Release` → `GeZiRelease`：31 文件、跳过 config/state、Cookie 自检通过；exe 哈希 bin 与部署区一致（`3ab76b3c…`）；`GeZi.state.json` 未被动。

**什么没验证**
- **机械盘顺序写路径本机无法实测**（本机只有一块 SSD），只能证明「选路正确 + 编译自检通过」。
- 内存实际下降幅度未测（需要用户跑一次下载并导诊断包对比）。
- 固态上边下边看是否仍正常，未做 UI 真机验证。
- 本轮**未做**读缓冲复用与合并段池化：共写模式下 `ConcurrentStream` 的 Packet **直接引用** worker 的读缓冲，worker 复用会写出错位数据；正确做法是写完后归还池，属于独立一步。

**下一步**
- 缓冲池化（Packet 写完归还）+ 顺序写路径的读缓冲复用。
- 拿一份真实诊断包校准预算数字（128 MB 是否够）。

## 2026-11-19 · 内存治理第一步：诊断包加内存分项（只读，不改行为）

**改了什么**
- `src/GeZi.Application/Diagnostics/DiagnosticsPack.cs` 新增 `AppendMemorySection`：累计分配 / 存活托管（`AppDomain.Monitoring*`）、GC 回收次数与模式（确认 Server GC 没被重新打开）、线程池活跃数与最小保留（区分「开了 512 只跑十几路」是不是池子榨干）、WebView2 子进程数量与内存（内嵌登录的子进程不计入主进程工作集，最常被误判成主程序吃内存）。
- `tests/GeZi.SelfTest/Program.cs`：新增 4 条断言（`diag.memory_allocated` / `_gc` / `_threadpool` / `_webview2`），断言数 606 → 610。

**验证到哪**
- `GeZiTestuildcheck`：`dotnet build -c Release -t:Rebuild` → **0 警告 0 错误**；`GeZi.SelfTest.exe` → **SELFTEST_OK**，7 条 `diag.*` 全 PASS。
- 本机 `msedgewebview2` 枚举在沙盒里可能被拒，失败时也会输出一行「查询失败」，不会让断言假绿。

**什么没验证**
- 真实用户机器上的数值（需要用户导一次诊断包）；WebView2 子进程统计「可能含其他应用」这一点无法按父进程过滤（net48 的 `Process` 没有 ParentId，走 WMI 会被沙盒拦）。

**下一步**
- 第二步：全局内存预算（128 MB）+ 每 worker 复用读缓冲 + 合并段池化。改动前需要先拿到用户实测数字做基线。

## 2026-11-19 · 修 CI 红 + 警告策略上移到 props + 同步远端 README

**改了什么**
- `tests/GeZi.SelfTest/Program.cs`：`disk.c_detected` 由硬断言改成「探测不到介质类型就 SKIP，探测到才 PASS」。介质类型是宿主事实（GitHub runner 的虚拟盘返回 `Unknown`），不该判代码失败 —— 它让 main 连红两次。
- `Directory.Build.props`：`TreatWarningsAsErrors` 只在 `Configuration=Release` 生效（原来只写在 CI 命令行，本地绿、CI 红）。
- 本地 `git merge origin/main`（只带进 README 的 2 行改动）。**未推送。**
- `docs/handoff/STATE.md` 改为**本地生成、不入库**：它含提交哈希，每跑一次就变，入库只会让每次提交都带一条噪声。新 clone 没有它，跑一次 `handoff_state.py` 就有。

**验证到哪**
- `C:\Users\dove\GeZiTest\buildcheck\`（仓库的干净副本，TMP 改到区外）：
  `dotnet build ./GeZi.slnx -c Release -t:Rebuild` → **0 个警告 / 0 个错误**（警告即错误已由 props 生效，命令行没再传该开关）；`GeZi.SelfTest.exe` → **SELFTEST_OK**（退出码 0）。
- 本机 `C:` 是 SSD，走的是 `PASS disk.c_detected` 分支。

**什么没验证**
- `SKIP` 分支只在探测不到介质的宿主触发（runner / 虚拟机），**没在真实 runner 上验证**；因为未推送，远端 CI 仍显示旧的红色。
- 没有在 `review/repo` 原地构建（按既有流程在 `buildcheck` 副本验证），因此 `repo\src\GeZi\bin` 里没有新产物，`deploy.py` 暂时会部署旧 exe。

**下一步**
1. SDK 版本策略（CI 8.0.x vs 本机 10.0.401）定下来后加 `global.json`，并开 `RestorePackagesWithLockFile`。
2. 把 `GeZiTest\deploy.py` 参数化后收进 `tools/deploy.py`，仓库外只留 wrapper。

---

## 2026-11-19 · 接手整理（未改任何源码）

**改了什么**
- 新建手携包：`AGENTS.md`（入口）、`docs/handoff/REDLINES.md`（28 条红线）、`docs/handoff/MEMORY-INDEX.md`（30,000 行记忆的主题索引 + 已过期清单）、`docs/handoff/ROUNDS.md`（本文件）、`tools/handoff_state.py`（生成 `STATE.md`）。
- 调整 `.gitignore`：放行 `AGENTS.md` 与 `docs/handoff/`，其余 `docs/*` 仍忽略。
- 读了全部开发记忆（约 30,000 行：91 份专题 + 14 份日报 + 2 份 AGENTS.md + 用户级规矩），未改动记忆文件本身。

**备份**
- 标签 `backup-before-handover-20261119`（HEAD `1115389`）
- 完整 bundle：`C:\Users\dove\GeZiTest\backups\gezi-1115389-20261119.bundle`（5.7 MB，`git bundle verify` 通过）
- 还原：`git clone C:/Users/dove/GeZiTest/backups/gezi-1115389-20261119.bundle restored`，或在现有仓库 `git reset --hard backup-before-handover-20261119`

**验证到哪**
- `tools/handoff_state.py` 已在本机跑通并生成 `STATE.md`（Python 3.14，只用标准库）。
- 未编译、未跑自检、未部署 —— 本轮不含源码改动。

**什么没验证**
- `STATE.md` 的生成结果只是本机事实，未经"干净 clone"验证。
- 红线条目里来自记忆的部分（如 `S <= target <= E`、`SharedFile` 枚举保留）未逐条回读当前源码复核。

**下一步**
1. 用 git 备份保护下的方式修 CI：`disk.c_detected` 改成环境探测失败即 SKIP。
2. 把 `TreatWarningsAsErrors` 从 CI 命令行挪进 `Directory.Build.props`，让本地与 CI 同线。
3. 决定 SDK 版本策略（CI 8.0.x vs 本机 10.0.401）后加 `global.json` + 开 lock file。
4. 评估把 `GeZiTest\deploy.py` 参数化后收进 `tools/deploy.py`。

---

## 2026-11-21 直链池轮换（把取链和换链解耦）

**改了什么**
- `FusionDownloader.cs`：新增直链池 `linkPool` + `linkPoolCursor`。一次取 N 条链存池，自愈换链时切池内下一条，池空才调 `AlternateUrlsRefresher` 重新取。轮换模式下清空 `job.AlternateUrls`，同一时间只跑一条链。
- 签名错误（401/403/412）重试时清空池子，因为同批链的签名会一起失效。

**为什么**
- 日志实测：服务端给新直链的突发窗口只有 20-40 秒（13:40 那轮 40.55 MB/s 在 20 秒内掉到 4.15），换链确实能拿到新突发窗口。
- 但每次换链都重新取链，而夸克 23018 风控按取链频率触发。把两者解耦后换链照旧勤，取链次数降到 1/N。

**验证到哪一步**
- 编译 0 错误（1 个既有的 MSB3836 绑定重定向警告，与本次改动无关）。
- `GeZi.SelfTest.exe` 跑完，末行 `SELFTEST_OK`。
- 部署到 `GeZiRelease`，md5 一致（`eb18865f...`）。

**什么没验证**
- 链池轮换的实际提速效果没跑真机下载验证 —— 需要用户拿大文件实测。
- 池内链在轮换期间是否仍保持有效签名（夸克直链有时效）未验证；如果池内链过期，会走签名错误分支清空池子重取。
- 自检里没有覆盖链池轮换的用例。

**下一步**
1. 用户实测大文件，看换链次数与取链次数是否分离（日志里「切池内下一条直链」vs「重新取链」）。
2. 若池内链频繁过期，考虑给池加时间戳，过期就跳过。

---

## 2026-11-21 限速期不自伤 + 开关搬进配置

**改了什么**
- 死亡底线跟着同伴中位数收缩：`min(4 KB/s, max(512 B/s, 中位数 × 0.5))`，新增 `DownloadConfiguration.SlowDeathFloorBps`，由 `DownloadService.PreemptRound` 每轮写、`ChunkDownloader` 读。
- `RetryPolicy.IsTransportIo` 认两种新网络错误：`The read operation failed`（HttpClient 响应流被掐断）、`连接池已满`（流槽耗尽）。以前它们都顶着「写盘失败」前缀。
- `Settings.AltLinks`（默认 3）、`Settings.UseH2`（默认 true）搬进配置文件；`H2Switch` 改成「环境变量优先，否则用 `ConfiguredDefault`」。
- `_altLinksUnavailable`：确认取不到多条不同直链后，本轮不再反复打取链接口。

**为什么**
- 用户 19:57-20:00 那轮：峰值从 27.8 掉到 15.8 再到 10.84，单分片 1~4 KB/s 成片触发「低于下限 4096 B/s」。固定 4 KB/s 底线在限速期等于把「整条链路被限速」误判成「每条流都坏了」。
- `GEZI_ALT_LINKS` / `GEZI_H2` 只认环境变量，用户双击启动就是单链 + h1。实测两轮（19:43、19:57）都没跑上链池，等于方案从未被执行。

**一处判断错误（已纠正，未改代码）**
- 我曾以为 h2 的「8 条连接里 2 条空转」是负载不均的 bug。查 `H2ChunkTransport.AcquireAsync` 后确认是**刻意的填满优先**，且有实测支撑：同一文件 512 路下，7 条×73 路 = 15.14 MB/s、24 条×21 路 = 5.12 MB/s、96 条×21 路 = 13.45 MB/s。摊开等于扔掉 h2 的多路复用优势。不改。

**验证到哪一步**
- 编译 0 错误（1 个既有 MSB3836 警告）；`SELFTEST_OK`；部署 36 文件、md5 一致（`264735b...`）。
- 程序已启动（PID 17552，20:06:50），配置开关不再依赖环境变量。

**什么没验证**
- 阈值收缩在限速期的实际效果 —— 要等下一轮大文件下载的日志（看「低于下限」是否明显减少）。
- 链池能否建起来 —— 看日志是否出现「多直链：第 N 次取到 ... 新链」，或「与前序重复」。
- 新逻辑无自检用例。

**下一步**
1. 下一轮日志重点看三件事：「低于下限」次数、`多直链：` 前缀的行、峰值是否回升。
2. 若「与前序重复」反复出现，说明服务端对同一 fid 只回一条签名，池子方案要换成「隔 N 秒再取一条」或直接放弃。
3. 若仍慢，优先怀疑账号/IP 处于限速期，而不是继续改代码。

---

## 2026-11-21 h2 连接翻倍 + 自愈阈值降到 5 兆 + 末段细化

**改了什么**
- `H2ChunkTransport.InitialConnections` 8 → 16。
- `FusionDownloader` 自愈绝对阈值 9 → 5 MB/s（`AbsoluteFloorBps`），日志文案跟着动态化。
- `DownloadService.TryRefillTail` 末段最小分片 64 KB → 16 KB（仅剩余 ≤ 32 MB 时），收尾期 `MaxSpeedReconnects` 3 → 8。
- 三处都留了回退说明，`InitialConnections` 是唯一旋钮。

**为什么**
- 8 条 × 64 KB 窗口 ÷ 25 ms RTT ≈ 21 MB/s，当晚峰值 20.73 / 23.66 / 25.8 / 27.8 全贴这条线，瓶颈是 h2 连接级流控窗口总量（RFC 9113 §5.2.3）。
- 14 次换链、每次归零 3~5 秒，空转吃掉 8% 时长；4~9 MB/s 的半速期不该触发换链。
- 末段物理极限 = 剩余字节 ÷ 最小分片，5 MB / 64 KB 只够 78 路，512 路里 434 个空转。

**别人怎么做的（调研结论）**
- Quark-Yuan：客户端 UA + 8 路 Range，会员实测 14 MB/s。
- QuarkAutoDownloader：< 10 MB/s 才换 CDN 节点，**最多 2 次**。
- quarklite：直链走 CDN 不限速，靠 Gopeed 多连接；`__puus` 每 100 分钟刷新避免 403。
- quarkdownloaderpro：≥10 MB 才分片，Rust 128 线程。
- aria2 #1950：尾部由最慢链接决定，Ctrl+C 重跑立刻完成（socket 被中间设备降优先级）。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`；部署 md5 一致（`5584a50`）。

**什么没验证**
- 三条改动全部未跑真机下载。峰值是否突破 27 是 h2 流控假设的判据：突破说明瓶颈在窗口，仍卡 20~27 说明是服务端配额。
- aria2 的「同一区间多路重发」（真正的 endgame）**没做** —— 要改分片模型和进度统计，风险高且本地无法验证。当前只做了末段细化和放宽重连。

**下一步**
1. 跑一轮大文件，看峰值、换链次数（应该明显减少）、末段 99% 之后的速度。
2. 若峰值仍卡 20~27，把 `InitialConnections` 改回 8，承认 h2 天花板在服务端。
3. 若末段仍塌，再考虑多路重发。

---

## 2026-11-21 h2 连接改回 8 + 相对判据 40%→30%

**改了什么**
- `H2ChunkTransport.InitialConnections` 16 → 8（上一轮的试验作废）。
- `FusionDownloader` 自愈相对判据 `peakBps × 0.4` → `× 0.3`。
- `healFutileStreak` 的重置门槛 9 兆 → 5 兆，与 `AbsoluteFloorBps` 对齐。

**为什么（都有日志坐实）**
- 16 条无效：`连接数=16 在途分布 96/96/96/96/96/32/0×10`。512÷96=5.33，填满优先只碰前 6 条，另 10 条一次 WINDOW_UPDATE 都没发过；同轮还出现 `退役=3`。h2 的窗口总量取决于**实际承载流量的连接数**，加连接必须同时把每连接流数从 96 降到 32，而摊薄会毁掉数据密度（24×21 流 5.12 MB/s vs 7×73 流 15.14 MB/s）。
- 换链没减是因为第一次自愈走的是相对判据：峰值 16.6 时 40% 算出 6.64，比新定的 5 MB/s 绝对线还高，永远抢先触发。放到 30% 后同一峰值下是 4.98。
- healFutileStreak 用 9 会把「峰值 5~9 但有救」的轮次误判成换链无效，把确认窗口从 6 秒拉到 16/30 秒。

**一个已确立的结论**
- h2 的实际上限 ≈ 6 条真实承载流量的连接 × 64 KB 接收窗口 ÷ RTT。25 ms RTT 下约 15.7 MB/s，与实测峰值 16.6 吻合。`WinHttpHandler` 不暴露窗口参数，.NET Framework 上改不了；要动只能换 `SocketsHttpHandler`。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`；部署 md5 一致（`f3e0ccd`）；程序已启动（PID 8860，20:51）。

**什么没验证**
- 两条改动的实际效果。判据：换链次数应从 1.2 次/分钟降到 0.5 以下，速度曲线应更平。
- 用户明确否掉了「回 h1」这个选项，不要再提。

---

## 2026-11-21 磁盘介质检测做准

**改了什么**
- `DiskMedia.ProbeDrive` 补第二条路：卷问不出 seek penalty 时，用 `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` 拿 `DiskNumber`，再问 `\.\PhysicalDriveN`。
- 新增 `DiskMedia.TreatsAsHdd(path)`：只在「明确判定为 Ssd」时返回 false，`Unknown` / UNC / 空路径一律 true。
- 三个调用点改用它：`DownloadScheduler.ResolveStorageMode`、`DownloadScheduler` 的并发夹取、`FusionDownloader` 的 hdd 批次判定。
- `DetectCached`：只缓存确定结论，`Unknown` 每次重探。
- 自检加 4 条：空路径 / null / UNC 按机械盘，且 `TreatsAsHdd == (探测 != Ssd)`。
- `Advisor.DiskMediaText` 的提示语改成「已按机械盘保守处理：限制并发、走顺序写」。

**为什么**
- 原来 `ProbeDrive` 注释写着「卷查不到就试物理盘」，代码实际直接 `return Unknown`，那段是空的。
- `Unknown` 被 `kind == Hdd` 判成固态 → USB 移动硬盘、RAID、虚拟盘、网络位置全是 512 路随机写机械盘。
- 误判代价不对称：固态被当机械盘只损失一点并发；机械盘被当固态直接掉到个位数 MB/s。
- `Cache.GetOrAdd` 把 `Unknown` 也缓存，一次失败永久失效，插硬盘盒也不重探。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`，新增 4 条全过；本机 C: 仍正确判为 Ssd。
- 部署 md5 一致（`a98a7d7`）。

**什么没验证**
- 物理盘路径这条分支在**本机无法验证** —— 作者的盘卷路径就能问出结果，走不到第二条路。需要 USB 移动硬盘 / RAID 机器实测。
- 保守策略的实际影响：如果某个固态被探成 `Unknown`，现在会被限到 128 并发 + 顺序写，速度可能下降。上线后要留意有没有人反馈「固态却变慢」。

**下一步**
1. 找一块 USB 移动硬盘或 RAID 机器，确认 `Describe` 出「机械盘」而不是「未知」。
2. 若有人反馈固态变慢，把 `TreatsAsHdd` 放宽成「只有 Hdd 才 true」，或给 `Unknown` 一个中间并发值。

---

## 2026-11-21 h2 连接数按并发档位算

**核心模型（本轮确立）**
`吞吐 ≈ 连接数 × 连接窗口 ÷ RTT`，窗口实测接近默认 64 KB；`连接数 = ceil(并发 ÷ 96)`。
所以并发档位直接决定 h2 能跑多快，连接数不足就是窗口总量不足，排队永远等不出来。

**改了什么**
- `H2ChunkTransport.SetTargetStreams(int)` / `DesiredConnections()`：按并发档位算该开几条（+1 余量，夹 2..48）。`FusionDownloader` 在任务开始时传 `MaxParallelCount`。
- `AcquireAsync`：槽全满时**先扩连接再排队**。原来只有「连接全退役」才 Grow，1024 档被硬封在 768 路（8×96）。
- `TrimIdle` 下限从固定 8 改成 `DesiredConnections()`。
- `InitialConnections` 降级为兜底常量，注释记录「固定 16 条实测无效」的教训。

**各档位理论值（25 ms RTT）**

| 并发 | 连接 | 窗口上限 |
|---|---|---|
| 128 | 2~3 | 5~7 MB/s |
| 256 | 3~4 | 7.5~10 |
| 512 | 6~7 | 15~21 |
| 1024 | 11~12 | 27~38 |

**一个必须记住的物理事实**
机械盘被 `HddMaxConcurrency` 限到 128 路 → 只够喂 2 条连接 → h2 上限约 5~7 MB/s。
这不是 bug，是「限并发」和「多连接」的天然矛盾。想提速只有两条路：放开磁盘并发，
或在机械盘上接受这个上限。

**验证到哪一步**
- 编译 0 错误；`SELFTEST_OK`；部署 md5 一致（`74f0dc1`）。

**什么没验证**
- 各档位实际开几条连接 —— 要跑不同档位看日志 `[h2] 连接数=`。
- 128 路时只建 3 条会不会反而更慢（摊薄 vs 窗口总量），没实测。
- 用户明确不做 2048/3000/4096 的适配（后期会删）。

---

## 2026-11-22 终结器崩溃：写盘句柄释放 + 盘符脱敏误伤

**事故（用户 08:13 诊断包，E: 移动硬盘掉线）**
00:00:31/00:00:35 两次重试各报「卷被外部更改」「未能找到路径…的一部分」，
00:00:40 `AppDomain.UnhandledException`，栈是 `FileStream.Finalize → Dispose →
FlushWrite → WriteCore` 抛 IOException —— **终结器里抛异常无法捕获，进程直接死**。

**根因（两条叠加）**
1. `AbstractDownloadService.Clear()` 明写「不清 package」，`Service.Dispose()` 因此
   **不释放 Storage**；`FusionDownloader` 每轮重试新建 `DownloadPackage` 却从不释放 →
   三次重试留下三个没人管的写句柄，GC 终结时去刷那 1 MB 缓冲，盘已不在 → 抛出在终结器线程上。
2. `ConcurrentStream.Dispose()` 里 `_stream.Dispose()` 是**裸的**（只有 Flush 加了 try）：
   盘掉线时它抛，且抛之前没走到 `SuppressFinalize` → 终结器仍然挂着 → 下一次 GC 再抛一次。

**改了什么**
- 新增 `Framework/SafeFileStream`：开句柄后立刻 `GC.SuppressFinalize`（漏 Dispose 只丢缓冲，
  句柄由 SafeFileHandle 关掉，不再抛）；`DisposeQuietly` 吞掉释放异常。目标文件的
  6 处 `new FileStream` 全部改走它（共写 3 处、顺序写 3 处）。
- `ConcurrentStream.Dispose` / `Path` setter 改为 `DisposeQuietly`（换路径时旧句柄也放掉）。
- `FusionDownloader`：`pendingPackage` 在每轮开始前与循环结束后释放（`DisposePackageQuietly`）。
- `LogRedactor`：把裸 `e` 从参数名表移除，单字母 `e=` 改用 `(?<=[?&])e=` 只认查询串语境
  —— 原来 `E:\CUSTOM\…` 被打成 `E=\CUS***`，日志里每个盘符路径都丢一段（本轮就是被它误导的）。
- 「刷盘 30 秒强放」告警节流：第 1 次 + 每 50 次，消息带累计数（实测一轮 215 条）。

**验证到哪一步**
- `pwsh` Rebuild：0 错误（只剩仓库既有的 MSB3836 绑定重定向 warning）。
- `SELFTEST_OK`，684 项全过，含新增 `redact.drive_path_intact` / `redact.expiry_e_masked`。

**什么没验证**
- 真的拔掉一块盘再复现 —— 没有可掉的卷，终结器不再杀进程这点是**代码级保证**，不是实测。
- 修复后跑完整下载（E: 当前不存在，需要用户接回硬盘）。

**下一步**
- 用户接回外接盘跑一轮，确认「盘掉线 → 报错重试」而不是整个软件消失。

---

## 2026-11-22 落盘方式：三选改两项，隐式自动 + 点过固定

**用户要求（原话）**：「把自动选项直接删了，我想要自动就是用户只看见共写和顺序写两个，
而已经自动为它选择其中的一个」「刚开始是自动，但用户手动选择之后就不再自动」。

**改了什么**
- `Settings`：默认 1 → **2（自动）**；新增 `StorageModeExplicit`（老配置没这个元素 = false = 从没点过）
  与 `EffectiveStorageMode`（唯一该读的入口）。
- 设置页删「自动」radio，只留两项；下面一行灰字写「自动：机械盘 → 走顺序写」或「已固定为 X」；
  点选即固定并立刻 ApplySettings（原来只改内存，要点别的设置才落盘）。
- `DiskMedia`：新增 `IsUsbAttached`（查 `StorageDeviceProperty` 的 BusType，USB=7；不信 `DriveType`，
  USB 移动硬盘在 Windows 里普遍报 Fixed）与 `AutoModeForPath`（机械/未知/USB → 顺序写，内置固态 → 共写）。
- 调度器改调 `AutoModeForPath`；**并发压制仍只看寻道惩罚**，USB 不砍到 128（否则 h2 只剩 5~7 MB/s）。
- 改下载目录后弹「磁盘检测」（盘型 + 自动选了哪个 + 已固定且不一致时问要不要改）。
- 诊断包 `info.txt` 加「下载目录磁盘介质」「落盘方式」；边下边看文案改用 `job.ResolvedStorageMode`。

**验证到哪一步**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项全过（新增 4 条 storage 断言，
旧的 `storage.diskmedia_shared` 依赖宿主盘型已换掉）；部署 md5 `5860b22` 一致；
包 `artifacts/test/GeZi-v2.4.4-win-x64.zip` SHA-256 `66d2d7f3…`，包内 exe 与 bin 一致。

**什么没验证**：设置页长什么样、提示行对不对（**没打开界面看过**）；`IsUsbAttached` 的物理盘分支
没在真机跑到过（E: 不在，与 11-21 那条未验证点同源）；磁盘检测弹窗没真机点过。

**下一步**：接回外接盘 → 看设置页两项与提示行 → 改一次下载目录验弹窗。

---

## 2026-11-22 删除任务：等真停下才移除行

**用户原话**：「只有到这个任务完全被终止的时候才会在任务栏将这个任务删除，让用户知道这时候才是真正删除了」。

**根因**：`OnTaskDeleteLocal` 发完 `CancelJob()`（只是个取消信号）就 `RemoveTaskRow()`；而 `_batchRunning`
要等整批 `RunAllAsync` 返回才减 —— 中间这段点退出就弹「还有下载任务正在运行」，可列表里已经空了。

**改了什么**
- `TaskItem.DeletePending`：`StatusText` 优先返回「正在删除…」。
- 删除分两种：活任务 → 标记 + 取消 + 置 `Cancelling`，**行留着**；已终态 → 立即移除（保持原样，没有东西可等）。
- `OnJobUpdate` 收到 `Cancelled`/`Failed`/`Completed` 且 `DeletePending` → `FinishDelete`（移除行 + 后台删文件 + `SyncPending`）。
- 兜底看门狗 30 秒：等不到终态就放掉行并记日志 —— **不判失败**（红线 14：失败永不判死）。
- `RunOneAsync`：排队等并发槽改成「槽位 vs 单任务取消」赛跑；排队中被删立刻上报 `Cancelled`，
  不再等前面任务跑完才退出（并且把后来才给到的槽位还回去，不泄漏并发槽）。
- 删本地文件挪到终态之后 —— 句柄已释放，少一次「访问被拒绝」。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 687 项；部署 md5 `8f103a4` 一致；
包 `artifacts/test/GeZi-v2.4.4-win-x64.zip` SHA-256 `947deaf3…`。

**什么没验证**：整套是 UI 时序，**没有真机点过** —— 右键删除后行是否真的停留、期间退出弹窗与列表是否一致、
排队中删除是否几百毫秒内消失，都只有代码级推理。看门狗的 30 秒阈值也没按真实卡死场景标定过。

**下一步**：真机跑一个大文件 → 右键「删除并移除」→ 看行是否先变「正在删除…」再消失 → 期间点关闭确认弹窗与列表一致。

---

## 2026-11-22 顺序写片长装进窗口 + 限速期即时抑制 + 换链全断不再被拦

**用户原话**：「让顺序写模式适配所有线程、所有文件大小」「这次更改完全不会影响到共写模式」
「让顺序写模式适配咱们的机制，比如换链机制」。

**三个根因（都有日志数据）**
1. **片长装不进窗口**：13.8GB / 512 路时片长 `total/(并发×8)` = 3.21MB，512 路在飞需 1645MB，
   窗口只有 128MB → 只装得下 40 片 → 有效并发 40 路 → 预测 1.3 MB/s，与实测 1.47 MB/s 吻合。
2. **限速期重连风暴**：单流中位数 4.5KB/s 时死亡底线塌到 2279 B/s，几十路同时判慢；
   `OverallSlowGate` 要 30 秒 hold，19 秒的短任务永远等不到。
3. **换链被闸门拦掉**：换链只在限速期发生，而那时 `SuppressSlowReconnect` /
   `SpeedReconnectGovernor` 正好都关着 → 「一次性全断」实际只断了一小部分。

**改了什么**
- `DownloadSizing.SequentialWindowBytes(parallel)`：窗口公式从 `FusionDownloader` 抽成纯函数，
  规划层与落盘层共用；`ChunkSplitter.Split` 新增 `seqMaxSegBytes`，仅在 `zoomHead=true` 时把
  片长夹到「窗口 ÷ 并发」（128KB 硬底线优先）；`AdaptiveChunkPlanner` 负责算这个上限。
- `SlowWatchdog.InstantThrottle(median, samples, endgameInflight)`：中位数 < 6KB/s 且
  `samples > 收尾门槛×2` 时立刻抑制慢重连（不再等 30 秒 hold）。
- `Chunk.RequestForcedReconnect/TakeForcedReconnect`：换链走强制标记，绕开限速两道闸，
  重连预算仍由 `ResetSpeedReconnects` 重置；`PreemptRound` 的掉队连接仍受约束。
- 顺序写换链时记一行「已刷盘 / 窗口内待写」。

**验证（实测）**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` 772 → **782** 项
（`split.seq_fits_window` 4 档大小 × 6 档并发、`watch.instant_throttle_*` 4 条、
`forced_reconnect.*` 5 条；`split.shared_unchanged` 等共写断言继续通过）；
部署 md5 `d68fa49a` 一致。

**什么没验证**：真机吞吐 —— 顺序写大文件能否从 1.4 MB/s 回到十几兆、前缀是否几秒内开始推进、
限速期重连次数是否真的下降、换链后是否真的全断重连，**都没跑过**。
13.8GB 片长降到 256KB 后片数 ~5.4 万，`.qmeta` 体积与请求数对 CDN 的实际影响未测。
机械盘仍无法实测（本机只有一块 PCIe SSD）。

---

## 2026-11-22 顺序写换内核：分片独立落盘 + 流式按序合并；共写撤回三处拖慢

**用户原话**：「你还是影响了共写模式」「顺序写照样不行」「删除还慢」「如果实在解决不了你直接给我换成
直接下载分片然后最后再合并」「修复我好用的共写模式」。

**这轮实测（用户 18:01 那轮，共写、512 路、2.3 MB/s）暴露的三处负收益，全部撤销**
1. 即时限速抑制（本轮上午加的）：中位数贴 6KB/s 来回抖，18:01:54 开 → 18:02:02 关 → 18:02:06 开
   → 18:02:22 关，开着时把唯一的自救手段（换连接）关掉。整段删除（含 SlowWatchdog.InstantThrottle
   与 4 条自检）。
2. 换链强制断流：18:02:10 断掉 4088 片，而「池内 1 条」且「同主机」→ 换了签名没换出口，纯亏。
   改为只对顺序写生效。
3. 同主机 1500ms 退避：日志里「慢连接换连接（1500ms 退避）」成片（同类 163 / 350 条合并），
   512 路每 10 秒换一轮 = 15% 并发在空等。回到零退避。

**顺序写换内核**：新 `FragmentMergeStorage`
- 每片写自己的临时文件 `<目标>.geziparts/NNNN.part`（纯顺序追加，片内乱序按偏移定位）；
- 后台单线程按片序流式合并：整片到齐 → 读回 → 追加 → 推进前缀 → 删临时片；
- `Length` 仍是「已合并连续前缀」；无重排窗口、无全队背压、无队头阻塞；
- 换链不必全断分片；删除秒级；续传只信已合并前缀（与旧语义一致）。
- 开关 `DownloadConfiguration.SequentialFragmentMerge`（默认 true），可一键退回旧实现；
  总长未知的下载自动退回旧实现；删除任务时清 `.geziparts`。

**验证（实测）**：Rebuild 0 错误；`SELFTEST_OK` 778 → **785** 条，新增 `fragment.*` 7 条
（乱序写入逐字节正确、前缀只推进到连续、重复覆盖不算数重、完成后清临时目录、续传信任前缀并对齐片边界）；
部署 md5 `fb4288ef` 一致。共写路径零改动。

**什么没验证**：顺序写**没有真机跑过**（引擎级端到端也未做，只有落盘层单测）；SSD 上 2× I/O 的实际
代价、机械盘上 512 个临时文件的写合并效果、`.geziparts` 在杀进程后的清理，都只有代码级推理。
共写撤回后能否回到「用户觉得好用」的速度，也需要真机复测。

**下一步**：用户把落盘方式切成「顺序写」跑同一个文件 → 看 `.geziparts` 出现/消失、进度是否连续推进、
速度与共写对比；共写保持原设置再跑一轮，确认「即时限速」「1500ms 退避」这两条日志不再出现。

---

## 2026-11-22 分片落盘的两个致命 bug：跨片边界写入 / 续传清空临时片

**用户原话**：「用顺序写为什么下的时候又重新下了一遍，而且速度为什么这么慢」。

**现场证据（用户 18:29 那轮，122,985,358 字节、1217 个分片、片长 130,975）**
- 进度 98.5% 时 `换链全断：已刷盘 0.0 MB，窗口内待写 81.1 MB` → **目标文件一个字节都没长**；
- 收尾 `长度核对：应有 122985358，实际 -1`（文件根本不存在）→ 重试 → 进度掉回 10.1%。

**根因 1：跨临时片边界的写入没拆**
临时片长（1~16MB）与引擎分片长（几十 KB~十几 MB）无对齐关系。原来只按起点算一次片号就写整段，
越界部分写到片文件末尾之外 → 该片覆盖区间变成 `[off, 越界)`，永远不等于 `[0, 片长-1]`
→ **合并一次都不启动**。改：按片边界切段逐段写。
复现测试 `fragment_real`（真实参数 + 939 片乱序）：修前已合并 0、修后全对。

**根因 2：续传时无条件清空 `.geziparts`**
引擎记着「这片下到 900KB」，磁盘上那 900KB 却被删了 → 写入成空洞 + 几 GB 白下的数据作废。
改：续传时**认领完整的临时片**（文件长度够一整片），只删写了一半的；算出 `TrustedPrefix`
（已合并前缀 + 其后连续完整片），`DownloadService.ClampResumeToStoragePrefix` 把分片位置夹进
这个边界并记一行「续传位置回退 X MB」。

**顺带修的内存问题**：每个临时片原来 1MB 写缓冲，同时打开上百个片就是几百 MB 常驻
（512 路 + 大文件时），改 64KB。

**验证（实测）**：Rebuild 0 错误；`SELFTEST_OK` 785 → **787** 条（新增 `fragment_real.*`）；
部署 md5 `cb44cf09` 一致；共写断言 `split.shared_unchanged` / `eff.shared_uses_counter` /
`mode.shared_*` 继续通过，共写路径本轮零改动。

**什么没验证**：真机没跑过（这轮只有回放测试）；速度能到多少未知；机械盘未测。

---

## 2026-11-22 合并阶段可见化 + 磁盘按 2 倍提示

**用户要求**：「最后合并的时候显示合并中并显示合并进度」「要有下载前硬盘提示」「需要的空间是当前文件的
两倍」「先确认没踩之前踩过的坑」。

**改了什么**
- 收尾插入 `WaitFragmentMergeAsync`：网络下完后等合并追平，全程 `RaisePhaseProgress("正在合并分片：x%（A / B）")`，
  每 300 ms 一帧、日志每 10 秒一行，上限 30 分钟。原来 `FlushAsync(force:true)` 在分片实现里只等 2 秒 ——
  大文件根本追不平，校验必失败（这也是「下完又重来」的一条路径）。
- `DownloadSizing.RequiredDiskBytes(fileBytes, sequential)`：顺序写按 2 倍、共写按 1 倍。
  界面层 `EnsureDiskSpaceForJobs` 用它弹提示（文案写清「临时分片 + 目标文件并存，每合并完一片就释放一片」）；
  引擎 `CheckSizes` 仍按 1 倍做硬检查（2 倍是峰值，硬拦会让「空间够放下最终文件」的任务也下不了）。
- 设置页顺序写说明补上「峰值占 2 倍磁盘」。

**旧坑核验（逐条对照红线/记忆）**
1. 不预分配：目标文件只由合并追加，长度 = 已合并前缀 ✓
2. 进度不用内存计数冒充磁盘事实：`Length` 读已合并偏移，完成/校验读它 ✓（红线 13）
3. 失败永不判死：合并超时只记日志后照常校验，不判任务失败 ✓（红线 14）
4. `StorageMode.Sequential=0` 与 `SequentialFileStorage` 保留、可回退 ✓（红线 4）
5. 句柄带 `FileShare.Delete`，删除不被自己占住 ✓
6. 删除任务时清 `.geziparts` ✓
7. 没做「整段头区细化」（21.3 那条 22.6s→48.3s 的坑）✓
8. 没按介质分档改 `TailRefillMinBytes`（红线 1）✓

**验证（实测）**：Rebuild 0 错误；`SELFTEST_OK` 787 → **788** 条（新增 `sizing.disk_need_by_mode`）；
部署 md5 `58ff90fa` 一致。共写路径本轮零改动。

**什么没验证**：真机没跑过；合并耗时、暂停/取消发生在合并阶段的表现、机械盘合并速度都只有推算。

---

## 2026-11-22 全量自检：共写回归核验、顺序写边界、结尾 99%

**用户要求**：「检查所有功能是否完好，尤其共写没被修坏」「顺序写」「结尾是否会卡 99%，两个模式都要看」。

**共写回归（逐条核验改动面）**
- `RequestReconnectUnfinished`：`forced` 只在 `StorageMode.Sequential` 时为 true，共写仍走 `RequestExternalReconnect`。
- `ChunkDownloader`：多一次 `TakeForcedReconnect()`（读并清除，共写永远为 false），条件退化成原逻辑。
- `SlowReconnectDelayMs = 0`：退回 e9ff843 之前的零退避（实测 512 路每 10 秒一轮换连接 + 1.5 秒空等 = 15% 并发浪费）。
- 即时限速抑制已整段删除；`ChunkSplitter.Split` 新参数共写不传；`AdaptiveChunkPlanner` 的片长约束只在 `zoomHead && !SequentialFragmentMerge`。
- 自检里共写相关 15 条（`split.shared_unchanged`、`eff.shared_uses_counter`、`mode.shared_*`、`shared.hdd_*`、`seqmoov.shared_keeps_moov` 等）全绿。

**顺序写装配矩阵**：共写/内存流/顺序写(新)/顺序写(回退)/总长未知(回退) 五种路径各自成立；
小文件（300 KB，一个临时片）与真实形态（122,985,358 字节 / 片长 130,975 / 939 片乱序）都有测试。

**结尾 99%**
- 共写：进度 = 已接收/总长；收尾期 `MaxSpeedReconnects` 3→8、允许单样本抢占；完成帧钉 100%。
- 顺序写：网络下完即 100%，随后阶段依次「正在合并分片：x%」→「正在写入磁盘…」→「正在校验文件完整性…」→ 完成钉 100%，不会停在 99%。
- 新增：合并 60 秒无进展打一条告警（带未合并字节数），30 分钟上限放行去校验。

**验证**：Rebuild 0 错误；`SELFTEST_OK` **790** 条；部署 md5 `0ee59e1b` 一致。

**什么没验证**：共写与顺序写都**没有真机端到端跑过**（自检是存储层与纯函数级）；合并耗时、暂停/取消落在合并阶段的表现、机械盘合并速度都只有推算。

---

## 2026-11-22 顺序写下架（代码保留，随时可恢复）

**用户原话**：「那直接给顺序写删除吧，当然你在本地先备份一下，没准后面又会重新再启用。你注意删除了顺序写之后
是否有很多弹窗很多内容需要修改甚至删除」。

**备份**：tag `backup-20261122-before-removing-sequential` +
`C:/Users/dove/GeZiTest/backup-20261122-before-removing-sequential.bundle`。

**为什么下架**（前面几轮的实测结论）：顺序写两种实现都打不过共写 —— 分片落盘在机械盘上是上百个文件的
随机写（100 IOPS × 64KB ≈ 6 MB/s），旧的窗口内核对固态会卡队头；而共写的「预分配 + 写合并批」
本来就是机械盘路径。

**删了什么（用户可见）**
1. 设置页「落盘方式」整行：顺序写 / 共写两个 radio + 下面那行介质提示 + 事件处理，全删。
2. 换下载目录的「磁盘检测」弹窗：不再提落盘方式、不再问「要不要改成另一个」，只报介质。
3. 下载前磁盘检查：去掉「顺序写按 2 倍」的分支与文案，回到 1 倍。
4. 引擎描述串：「多连接并发 + 顺序写入单文件」→「多连接并发写入」。
5. 风控参谋文案、诊断包里的落盘说明同步改口径。
6. 调度器 `ResolveStorageMode` 恒走 `DiskMedia.StorageModeForPath()`（当前恒 Shared），日志只打「共写」。

**保留了什么（为将来恢复）**
- `StorageMode` 枚举、`Settings.StorageMode` / `StorageModeExplicit` / `EffectiveStorageMode`（老配置反序列化兼容，
  不再参与决策）。
- `SequentialFileStorage`、`FragmentMergeStorage`、`DownloadSizing.SequentialWindowBytes`、
  `DownloadConfiguration.SequentialFragmentMerge` / `SequentialWindowBytes` / `MoovFirstOnSequential`。
- `DiskMedia.AutoModeForPath`（按介质判定的完整规则）与它的自检断言。
- `MainWindow.Browse` 里的顺序写播放提示分支、`TaskItem.CanPlay` 的顺序写判断（均不可达，但保留）。

**恢复方法**：把 `DiskMedia.StorageModeForPath` 改回 `return AutoModeForPath(path);`，把设置页 radio 加回来，
`ResolveStorageMode` 里恢复 `FusionStorageMode` 分支，`IsSequentialStorageFor` 恢复按 `ResolvedStorageMode` 判定。

**验证**：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK` **790** 条（顺序写/分片落盘的单测全部保留并通过）；
部署 md5 `de724135` 一致。

**什么没验证**：界面上「落盘方式」那一行删掉后设置页排版是否还正常（没打开界面看）；老配置（存着 0/顺序写）
升级后是否一切如常（只做了代码级确认：值原样保留、不参与决策、不弹窗）。

---

## 2026-11-22 版本号 4.4.5 与发布包

**用户原话**：「先将这个版本打包吧别又像上次一样少打包东西，版本号提升至 4.4.5」。

- 五个程序集统一 `<Version>4.4.5</Version>`；关于页兜底串、Settings 注释示例、README 里的包名同步。
- 打包产物：`artifacts/test/GeZi-v4.4.5-win-x64.zip`，zip SHA-256 `bfa39af4…`，24 个文件、解压 12.5 MB，顶层 `GeZi/`。
- 完整性核对（这次逐项做了）：
  1. 与上一版 v2.4.4 的包**文件集合完全一致**，无缺失、无新增；
  2. `SHA256SUMS` 22 条逐条复算通过；
  3. 包内 `GeZi-download.exe` 与 bin 输出的 SHA-256 一致；
  4. `exe.config` 四条 bindingRedirect 目标 + WinHttpHandler 全在包里；
  5. bin 里没进包的逐项确认是「不该进」：用户配置/状态/日志、pdb（SourceLink 泄露路径）、
     测试工具 exe、`runtimes/`（WebView2 运行时按设计不打）、本地数据目录。
- 部署目录 md5 `f90e040d` 与 bin 一致；自检 790 条全绿。

**什么没验证**：包在干净机器上解压运行（本机只有开发环境），以及 4.4.5 版本号在关于页/更新检查里的显示。

---

## 2026-12-03 4.4.5 第一批修复（P0/P1/P3，本地提交未推送）

**用户授权**：「把所有的任务都做完」，每批先备份、编译 0 错误、自检全绿、部署、打包核对，只本地提交不推送。

- 备份：本地 tag `backup-before-t68-20261203` + `backup\gezi-before-t68-20261203.bundle`（6.5 MB）。
- 数据安全：续传位图与数据文件对齐（`ResumeGuard.DataFileMatchesResume`，删文件后不再"瞬间完成"）；
  同路径两条任务不再互相删文件（`HasOtherLiveTaskForDest`）；刷盘超时且写线程已失败时抛真实 I/O 错误。
- 体验：去重跳过改用 `JobState.Skipped`（不计失败、不亮重试、页签「失败/跳过」）；
  开跑前按链龄预换（`UrlIssuedUtc` + `NeedsLinkRefresh`，>75% TTL 先换链）；
  续传安全余量改为「一个写合并批按在飞分片分摊」（下限 64 KB、4 KB 对齐）；
  空间判定扣已落盘；目录降级可切回；小窗/日志总速度排除收尾阶段。
- 发布一致性：`app.manifest` 4.4.5.0、使用手册 v4.4.5、`package_release.py` 增加产物 mtime ≥ 源码 mtime 门禁与同名包告警。
- 提交：`dcb15f5`（第一批）、`8fba3ee`（P3-11/P3-12）。
- 验证：Rebuild 0 错误（仅既有 MSB3836）；`SELFTEST_OK`；部署区 exe md5 与 bin 一致；
  `artifacts61203\GeZi-v4.4.5-win-x64.zip` 内 `GeZi/GeZi-download.exe` 的 SHA-256 与 bin 一致，
  zip 条目 mtime = 构建时间（不是旧包）。

**什么没验证**：真机杀进程后续传（P3-11 只做纯函数断言）；同路径双任务删除的实际界面表现；
停滞换链的真机断网复现；链龄预换在真实排队下的取链次数。

