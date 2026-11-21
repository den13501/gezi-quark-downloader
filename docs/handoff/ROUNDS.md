# 轮次日志 —— 每轮一段，最新在最上面

> 规矩：一次改动一段，≤15 行，必须写「什么没验证」。`STATE.md` 是机器生成的快照，本文件是人写的流水账。
> 写之前先 `python tools/handoff_state.py` 刷新快照。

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
