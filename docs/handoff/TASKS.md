# 待办任务清单（4.4.5 之后）

> 生成时间：2026-11-27　|　基线：`c7acf0a`（本地 main，领先远端 77 个提交）　|　版本：4.4.5
>
> 来源：GitHub 四个开放 PR 的逐条核对 + 本地记忆/交接文件的缺口盘点。
> 勾选框表示**尚未执行**，做完一项改 `[x]` 并在这里记一笔。

---

## 先看这里

- **68 条任务的逐条状态在 [`LEDGER.md`](LEDGER.md)**（2026-12-04 核对，剩 49 条待办）。
- 本文件只保留发布相关的 15 项正式清单；两边冲突时以 `LEDGER.md` 的代码核对为准。

## 现状速览

| 项 | 状态 |
|---|---|
| 版本 / 包 | 4.4.5，`artifacts/test/GeZi-v4.4.5-win-x64.zip`（SHA-256 `bfa39af4…`） |
| 落盘方式 | 顺序写已下架（代码保留可恢复），产品恒共写 |
| 已有机制 | 停滞看门狗 6 分钟、换链 5 分钟冷却、h2 传输、磁盘空间预检、合并/校验阶段文案 |
| 远端 | origin/main 落后 77 个提交；`#25 #15 #12 #11` 四个 PR 全部 CONFLICTING |
| 记忆库 | 停在 11-15（#85）；11-16 之后的记录只在 `ROUNDS.md` |

---

## P0 数据安全（PR #25 里真实存在、当前代码没有）

### [x] P0-1 位图在、数据文件没了 → 作废位图重下
- **现象**：用户删掉目标文件或清理磁盘后点续传，分片全部"已完成"→ 下载瞬间结束 → 长度核对失败。用户以为文件坏了，实际是位图与磁盘脱节。
- **位置**：`src/GeZi.DownloadEngine/Framework/DownloadService.cs` → `LoadResumeAsync` 之后。
- **改法**：新增 `DataFileMatchesResume(ResumeState)`，检查目标文件长度 ≥ 已完成分片的最大 `End`；不满足则 `ClearResumeAsync()` 并返回 null（整份重下），日志写一句「续传位图还在，但本地数据文件不存在或不完整 → 作废位图」。
- **验证**：自检加一条纯函数断言（给定位图与文件长度，判断可信/不可信）；真机：下到 30% → 删目标文件 → 继续 → 应从 0 开始且不报错。
- **量级**：S（约 30 行）。**风险**：低（只影响续传入口）。

### [x] P0-2 同路径两条任务互相删文件
- **现象**：同一 `Dest` 上存在两条任务时，「删除并移除」按路径删文件，把另一条正在下载的数据一起删掉；残留位图随后产出全零文件（历史事故：14:48 连删 8 个 `K115.partXX.rar`）。
- **位置**：`src/GeZi/MainWindow.Tasks.cs` → `OnTaskDeleteLocal`；辅助方法 `HasOtherLiveTaskForDest(dest, self)` 建议放 `MainWindow.Pending.cs`（要在 UI 线程读 `_tasks`）。
- **改法**：删除前先判断是否有别的活任务（Downloading/Queued/Paused/Cancelling）用同一 `Dest`；有则只 `RemoveTaskRow`，磁盘与续传信息一律不动，并记一行日志。
- **验证**：人为构造两条同 `Dest` 任务 → 删其中一条 → 另一条继续下载不中断、文件仍在。
- **量级**：S（约 40 行）。**风险**：低。

### [x] P0-3 失败但还能续的任务不能丢入口
- **现象**：`SyncPending` 把 `Failed` 一律当终态，于是「停滞看门狗判失败但位图与文件都在」的任务重启后连"继续"入口都没有，只能从网盘重加。
- **位置**：`src/GeZi/MainWindow.Pending.cs` → `SyncPending` 的 `terminalDests` 收集段；签名里需要带上"有失败可续"的变化，否则早退会吞掉刷新。
- **改法**：`Failed` 时看 `.geziresume` 是否存在：存在 → 保留未完成记录；不存在 → 按原样当终态。
- **验证**：制造一次失败（断网/停链）→ 关程序 → 重开 → 「未完成」里仍有它，点继续能接着下。
- **量级**：S（约 30 行）。**风险**：低（注意别把真正失败的记录永久留在列表里）。

---

## P1 体验（同样来自 PR #25 的有效部分）

### [x] P1-4 停滞先换链，再判失败
- **现状**：6 分钟无字节 → 直接判失败（`StallAbortSeconds = 360`）。
- **位置**：`DownloadService.CheckStall` 抛出的异常类型；`FusionDownloader` 的换链重试环。
- **改法**：新增 `LinkStalledException`（PR #25 里有现成实现），Fusion 捕获后走一次「换链 + 重新开跑」，仍无进展才按失败上报；失败原因文案区分「直链过期」与「服务端持续拒绝」。
- **验证**：真机造一次停滞（暂停网盘链接/断网 6 分钟）→ 日志应出现换链重试，而不是直接失败。
- **量级**：M（约 120 行）。**风险**：中（动重试环，`MaxFutileHeals`、5 分钟冷却等闸门要一起考虑）。

### [x] P1-5 开跑前按链龄预换
- **现象**：批量取链 + 低并发排队时，后面的任务开跑时直链已过期，只能等它 401/403 再自愈。
- **位置**：`src/GeZi.DownloadEngine/Models/DownloadJob.cs`（加 `UrlIssuedUtc`）、`MainWindow.Download.cs` 两处 `new DownloadJob`、`DownloadScheduler` 开跑前检查。
- **改法**：开跑前若 `now - UrlIssuedUtc > LinkLifetime.ServerSeconds × 0.75`，先换一张链再启动。
- **验证**：把并发压到 1、排 3 个任务，看第 2/3 个是否在开跑前就换了链（日志里应有「链龄超限，先换链」）。
- **量级**：M（约 80 行）。**风险**：中（多一次取链调用，注意配额）。

### [x] P1-6 总速度排除收尾阶段（PR #11 的两行）
- **位置**：`src/GeZi/MiniWindow.xaml.cs:~111`、`src/GeZi/MainWindow.Tasks.cs:72 LogAggregateProgress`。
- **改法**：`active.Where(t => string.IsNullOrEmpty(t.Phase)).Sum(t => t.Speed)`。
- **验证**：收尾阶段（合并/校验）小窗与日志的总速度归 0，单任务速度不受影响。
- **量级**：S（2 行）。**风险**：无。

---

## P2 发布一致性（升 4.4.5 时漏掉的）

### [x] P2-7 `app.manifest` 版本仍是 2.4.4.0
- 位置：`src/GeZi/app.manifest:3` → 改 `version="4.4.5.0"`。
- 影响：Windows 兼容性判定与安装识别用的清单版本，与程序集版本不一致。

### [x] P2-8 使用手册版本行仍是 v2.4.4
- 位置：`使用手册.md:3` → 改 `版本：v4.4.5`。

### [x] P2-9 tag、交接状态、记忆
- [x] 打本地 tag `v4.4.5`（**不推送**）。
- [x] 重新生成 `docs/handoff/STATE.md`（`python tools/handoff_state.py`）。
- [x] 记忆库补一篇：顺序写下架 + 4.4.5 发布 + 本轮 P0 修复（编号 86 → `记忆/86-4.4.5第一批修复-2026-12-03.md`）。

### [ ] P2-10 发布到 GitHub（**需你单独授权**）
- 推 77 个本地提交 → 建 release `v4.4.5` → 上传 `GeZi-v4.4.5-win-x64.zip`。
- 按红线，本地提交不自动推送；发布前需确认检查更新链路能读到新 release。

---

## P3 架构风险

### [x] P3-11 共写崩溃后的续传余量不足（PR #12 的真正遗产）
- **问题**：`.geziresume` 记的是「已交给写队列」的字节，崩溃时队列里最多几十 MB 没落盘；`ApplyResume` 只回退 64 KB 再对齐 4 KB。余量小于写合并批（16~64 MB）时，崩溃恢复可能留空洞，而快速校验（分片覆盖 + 长度）看不出来。
- **位置**：`DownloadService.ApplyResume`（安全余量）、`SharedFileStorage`（写合并批大小）。
- **改法（二选一）**：
  - A. 安全余量取 `max(64KB, 当前写合并批字节数)`；
  - B. 崩溃恢复（检测到上次非正常结束）时强制走严格校验（哈希）。
- **验证**：下载到 50% 用任务管理器杀掉进程 → 重启续传 → 严格校验必须通过；用 A 方案时重下量应 ≤ 一个写合并批。
- **量级**：M（约 60 行）。**风险**：中（影响续传重下量，需真机验）。

### [x] P3-12 下架后代码的误导性说明
- `DiskMedia.AutoModeForPath` 产品已不调用，但 `storage.auto_*` 断言仍按「HDD→顺序写」在跑；`FragmentMergeStorage` 的 11 条断言同理。
- 改法：断言全部保留（将来恢复时的护栏），在两处入口加一行「产品当前不调用」注释，并在 `DiskMedia.StorageModeForPath` 的注释里写明恢复步骤（已有）。
- 量级：S。**风险**：无。

---

## P4 已知未完成（记忆与历史轮次遗留）

### [ ] P4-13 网盘容量不足的下载前提示
- 现状：只有取链失败后自动降级到免转存（日志「网盘容量不足，已自动改用免转存路径」），用户事前不知道。
- 位置：`QuarkClient.GetCapacityAsync()` 现成；入口在 `MainWindow.Download.cs` 开始取链之前。
- 建议：容量不足时给一次说明性提示（可继续，走免转存），不要阻断。

### [x] P4-14 刷新图标未验收
- `IconRefreshStroke`（Lucide refresh-cw）颜色用 `TextPrimaryBrush` 偏深、图形过重；建议 `TextSecondaryBrush` 或换 `rotate-cw`。

### [ ] P4-15 PR / issue 收尾
- [ ] #25：提炼 P0-1/2/3 + P1-4/5 后关闭（当前整 PR 无法合并）。
- [ ] #11：关闭（两行改动已在 P1-6 覆盖）。
- [ ] #12：关闭（目标 `src/GeZi.Core/Download/SegmentedDownloader.cs` 已不存在；根因转为 P3-11）。
- [ ] #15：关闭（用户明确不需要）。
- [ ] issue #34 真机复测后关闭、#14 核对后关闭。

---

## 明确不做

- **#15 二维码中转链接解析**：用户明确「完全不需要」。
- **恢复顺序写**：11-22 刚下架，代码保留即可，不重新启用。
- **机械盘专项优化**：结论是机械盘的正解就是共写 + 写合并批，不再单养一条批量路径。

---

## 建议执行顺序

1. **一轮**：P0-1、P0-2、P0-3 + P2-7、P2-8、P2-9（全是小改动，能被自检与打包核对兜住）。
2. **一轮**：P1-6 + P3-12（顺手清理，无风险）。
3. **一轮**：P1-4 或 P1-5（动重试环/取链配额，单独一轮，真机验）。
4. **一轮**：P3-11（需要真机杀进程验证）。
5. 其余按需。

每轮固定动作：先备份（tag + bundle）→ 编译 0 错误 → 自检全绿 → 部署 → 只本地提交。

---

## 2026-12-03 落地记录（本地提交，未推送）

| 项 | 做法 | 验证 |
|---|---|---|
| P0-1 | `ResumeGuard.DataFileMatchesResume`：位图要求 N 字节而目标文件不存在/更短 → 作废位图整份重下 | 自检 4 条（文件在 / 被截短 / 被删 / 无进度） |
| P0-2 | `HasOtherLiveTaskForDest`：同路径还有活任务时只摘行，磁盘与 `.geziresume` 全保留 | 未真机双任务复现 |
| P0-3 | `SyncPending` 持久化 Failed、`terminalDests` 只排 Completed/Cancelled（2026-11-14 起已具备） | 读码确认 |
| P1-4 | `LinkStalledException` + Fusion 停滞单独一次换链配额（代码已具备） | 读码确认，未真机断网复现 |
| P1-5 | `DownloadJob.UrlIssuedUtc` + `FusionDownloader.NeedsLinkRefresh`（>75% TTL 开跑前换链） | 自检 6 条边界 |
| P1-6 | 小窗与日志总速度排除 `Phase` 非空的收尾任务 | 读码确认 |
| P2-7/P2-8 | `app.manifest` → 4.4.5.0；使用手册 → v4.4.5 | 编译产物版本信息 |
| P3-11 | `ResumeGuard.ResumeSafetyMargin`：余量 = 一个写合并批按在飞分片分摊，下限 64KB、4KB 对齐（方案 A，未做 B 开关） | 自检 4 条；未真机杀进程复现 |
| P3-12 | `FragmentMergeStorage` 类注释写明「产品当前不调用」，恢复方法指向 `StorageModeForPath` | 注释即验证 |
| P2-9 | 本地 tag `v4.4.5`、`STATE.md` 重新生成、记忆库第 86 篇 | 均已生成 |
| P4-14 | 「重试下载」图标 `TextPrimaryBrush/1.7` → `TextSecondaryBrush/1.5` | 未截图验收（需在沙盒外跑界面） |
