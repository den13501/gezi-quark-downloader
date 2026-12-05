# MainWindow 拆分：冻结边界 + 抽取顺序

**分析对象**：`C:\Users\dove\Desktop\测试\review\repo`，`main` @ **`baf2c15`**（2026-12-05 05:54 UTC 实测）
**方式**：只读。未改仓库文件、未 build、未做任何 git 写操作。本文所有 `file:line` 均按 `baf2c15` 核对。
**结论先行**：这个类拆不动，不是因为文件长，而是因为 **167 个字段里有 79 个（47%）会被声明文件之外的文件写**。所以方案不是"按方法搬文件"，而是"**先把状态的所有权收口成 6 个有名字的类，方法留在 MainWindow 当 UI 适配层**"。本轮只做 Step 0–6；Step 7/8（目录导航、日志）风险最高，单独一轮。

---

## 0. 先纠正三个前提

| 项 | 你给的 / 台账旧说法 | 实测（`baf2c15`） | 证据 |
|---|---|---|---|
| `MainWindow.xaml.cs` 行数 | 1905 | **2062** | `wc -l src/GeZi/MainWindow.xaml.cs` |
| partial 数 | 12 | **23 个 partial + 1 个主文件 = 24 个文件** | `ls src/GeZi/MainWindow*.cs \| wc -l` |
| MainWindow 总量 | 约 2 万行 | **24,874 行 / 167 字段 / 33 常量 / 497 方法（85 个 async）** | §1.1 口径 |
| XAML 绑定面 | — | **75 个事件处理器 / 137 个 `x:Name`** | 正则统计，见 §6.6 |

两点必须知道：

1. `docs/handoff/PLAN-DETAIL.md:338` 自己已经把 1905/12 改成 2041/22，但**又过期了**：`baf2c15` 是 2062 行 / 23 个 partial。台账里的 494 方法也是 S2–S4b 之前的数。
2. 我做分析期间，这个目录的 HEAD 从 `69ddf37` 连续前进到 `baf2c15`（4 个提交：S2 抽 `LinkFetchPipeline`、S3 抽 `LinkFetchGateway`、S4a 换链统一、S4b 续传入队）。**说明另有一条线正在改同一个类**。执行本方案前必须重跑 §6.1 的快照，不能拿本文行号直接开工。

---

## 1. 现状统计

### 1.1 口径（可复现）

| 指标 | 口径 | 命令 / 工具 |
|---|---|---|
| 行数 | `wc -l`，含注释与空行 | `wc -l src/GeZi/MainWindow*.cs` |
| 代码行 | 去掉纯空行后的行数 | 脚本 `code_lines` |
| 字段 / 方法 / 常量 | 类体缩进 ≤8 的成员；多声明符（`private double _a, _b;`）按名字拆开；`const` 单列；属性、嵌套类型单列；嵌套类型内部成员不计 | `~/.capy/work/mwscan.py` |
| 跨文件字段引用 | **剥掉注释和字符串后**，按标识符边界 `(?<![\w.])_x\b` 计数；`this._x` 不算（本类访问） | 同上 |
| 字段"写" | `_x =` / 复合赋值 / `++`/`--` / `out`/`ref`；**就地改**另算：`_x.Prop =`、`_x.Add/Remove/Clear/...`、`_x[k] =` | 同上 |
| 方法跨文件调用 | 其它文件里 `Name(` 的出现次数（重载按名字合并） | 同上 |
| XAML | 事件属性正则 + `x:Name` 计数 | §6.6 |

> ⚠️ 口径差异：裸 `grep -o "_settings"` 是 **431** 次（含注释与 `<see cref>`），剥注释后 **393** 次。台账写的"394 处引用"是含注释的口径；本文一律用**代码口径**。改前改后对比只要口径一致就有意义。

### 1.2 每个文件（24 个）

| 文件 | 行 | 代码行 | 字段 | 方法 | 引用外部字段（个/次） | 调用外部方法（个/次） |
|---|---:|---:|---:|---:|---:|---:|
| `MainWindow.Download.cs` | 2919 | 1764 | 4 | 55 | 32/106 | 45/152 |
| `MainWindow.Pending.cs` | 2754 | 1621 | 1 | 40 | 14/65 | 31/94 |
| `MainWindow.Tasks.cs` | 2741 | 1669 | 10 | 60 | 25/118 | 29/72 |
| `MainWindow.Account.cs` | 2585 | 1691 | 2 | 41 | 15/217 | 21/92 |
| `MainWindow.Browse.cs` | 2216 | 1319 | 5 | 56 | 38/168 | 36/122 |
| `MainWindow.xaml.cs` | 2062 | 733 | **88** | **9** | 1/1 | 31/51 |
| `MainWindow.Log.cs` | 1344 | 771 | 8 | 36 | 17/64 | 3/7 |
| `MainWindow.Settings.cs` | 1047 | 688 | 4 | 20 | 15/105 | 23/54 |
| `MainWindow.History.cs` | 1045 | 735 | 5 | 21 | 3/14 | 7/25 |
| `MainWindow.QrLogin.cs` | 929 | 613 | 1 | 26 | 13/33 | 14/37 |
| `MainWindow.Misc.cs` | 897 | 572 | 0 | 27 | 12/38 | 15/29 |
| `MainWindow.Favorites.cs` | 867 | 614 | 5 | 19 | 9/20 | 10/21 |
| `MainWindow.Island.cs` | 475 | 308 | 14 | 17 | **0/0** | 1/1 |
| `MainWindow.ExportCookie.cs` | 444 | 337 | 0 | 6 | 1/4 | 1/5 |
| `MainWindow.Tray.cs` | 402 | 292 | 0 | 15 | 11/65 | 5/7 |
| `MainWindow.Clipboard.cs` | 344 | 203 | 0 | 8 | 6/17 | 3/9 |
| `MainWindow.Theme.cs` | 287 | 182 | 0 | 6 | 5/8 | 4/5 |
| `MainWindow.AliyunRenew.cs` | 285 | 159 | 7 | 3 | 4/15 | 5/12 |
| `MainWindow.Cleanup.cs` | 285 | 182 | 5 | 9 | 4/7 | 2/9 |
| `MainWindow.XunleiRenew.cs` | 245 | 156 | 5 | 2 | 5/28 | 6/12 |
| `MainWindow.Advisor.cs` | 230 | 159 | 0 | 6 | 1/1 | 0/0 |
| `MainWindow.SettingsGuard.cs` | 223 | 118 | 0 | 11 | 3/13 | 7/11 |
| `MainWindow.Policy.cs` | 125 | 69 | 2 | 2 | 1/1 | 1/2 |
| `MainWindow.Parse.cs` | 123 | 69 | 0 | 2 | 0/0 | 8/12 |

**读法（三条，都影响方案）**：

1. **`xaml.cs` 是状态仓库，不是逻辑中心**：88 个字段、9 个方法，733 行代码 + 1329 行注释。按方法拆 partial 拆了 23 次，状态一次没动 —— 这就是"拆不动"的直接原因。
2. **Download / Pending / Tasks / Account / Browse 五个文件** 占 13,215 行（53%）、249 个方法（50%），互相引用也最密（`Account` 引用外部字段 217 次，`Browse` 168 次）。这五块不能先动。
3. **`Island.cs` 是唯一"零外部字段引用"的 partial**：14 个字段全在自己的文件里读写。它不是最该拆的，但它证明了"一个簇只碰自己的字段"是能做到的。

### 1.3 共享可变状态（拆不动的根因）

| 字段 | 声明 | 代码引用 / 文件数 | 写入 / 写入文件数 | 写点分布（代码行） |
|---|---|---|---:|---|
| `_settings` | `MainWindow.xaml.cs:614` | **393 / 20** | **99 / 10** | Account 46、Settings 25、xaml 6、Xunlei 6、Download 4、Aliyun 4、Tray 4、Misc 1、Clipboard 1、Theme 1 |
| `_panNick` | `MainWindow.Tasks.cs:2155` | 12 / 4 | 10 / 4 | Tasks 6（含声明）、Account 2、Aliyun 1、Xunlei 1 |
| `_quarkCache` | `MainWindow.xaml.cs:180` | 15 / 5 | 7 / 4 | Account 4、Pending 1、Tasks 1、xaml 1 |
| `_pendingLightSig` | `MainWindow.xaml.cs:1722` | 6 / 4 | 5 / 4 | Download:1737、Pending:174/965、Tasks:687、xaml:1722 |
| `_files` | `MainWindow.xaml.cs:65` | 31 / 7 | 8 / 3 | Browse 5、Download 1、xaml 2 |
| `_curFid` | `MainWindow.xaml.cs:612` | 22 / 4 | 9 / 3 | Browse 7、Favorites 1、xaml 1 |
| `_activeKind` | `MainWindow.xaml.cs:296` | 61 / **11** | 6 / 2 | Account 4、xaml 2 |
| `_client` | `MainWindow.xaml.cs:162` | 60 / 7 | 13 / **1** | 全部在 Account.cs |
| `_panKind` | `MainWindow.xaml.cs:271` | 23 / 6 | 3 / 2 | Browse 2、xaml 1（初始化） |
| `_pwdId` / `_stoken` | `xaml.cs:251/253` | 17/16，各 5–6 文件 | 3 / **1** | 全部在 Browse.cs |
| `_panProvider` | `MainWindow.xaml.cs:275` | 13 / 4 | 3 / 2 | Browse 2、Misc 1 |

分布（167 个字段）：

- **79 个（47%）有"别的文件写"的写点**；只有 88 个是单文件自闭环。
- 41 个字段在 ≥2 个文件有写点；其中 1 个 10 文件（`_settings`）、3 个 4 文件、13 个 3 文件、24 个 2 文件。
- 7 个字段从不被写（只读配置/常量式字段）。

**这张表直接决定顺序**：`_client` / `_pwdId` / `_stoken` / `_panKind` 已经是"天然单写者"，可以安全搬家；`_settings` / `_pendingLightSig` / `_files` 是多写者，必须最后动或不动。

### 1.4 编译器看不见的耦合（5 个真实例子）

| # | 现象 | 证据 | 为什么编译器不报 |
|---|---|---|---|
| 1 | `_pendingLightSig` 声明在 xaml.cs，却被 3 个其它文件写 | 声明 `xaml.cs:1722`；写 `Download.cs:1737`、`Pending.cs:174`、`Pending.cs:965`、`Tasks.cs:687`；读 `Pending.cs:172` | 同一个 partial 类，private 字段对 23 个文件全可见 |
| 2 | "当前网盘"有两个：分享的 `_panKind`、账号的 `_activeKind` | `xaml.cs:271-296`，注释 `:280-296` 明确写"与 `_panKind` 是两件事" | 两个字段都叫"当前"，靠注释约束 |
| 3 | 分享客户端是**借**账号客户端的 | `ShareClient` 属性 `xaml.cs:206-209`：`return _shareClient ?? _client;` | 组合逻辑写在属性里，任何一边单独搬都会断 |
| 4 | `_files` 是绑定到 UI 的**同一个实例** | 绑定 `xaml.cs:754 FileList.ItemsSource = _files;`；解绑/重绑 `Browse.cs:205-211`；`ApplyNav` 同步 `_curDir` `Browse.cs:237-247` | 实例身份不是类型系统能表达的 |
| 5 | `_settings` 是**就地改**，没有通知、没有 setter | 99 处写入 / 10 文件；`SettingsStore.Save(_settings)` 27 处 | `AppSettings` 是可变 POCO |

### 1.5 UI / 线程 / 日志的耦合面

| 面 | 数量 | 证据 |
|---|---:|---|
| XAML 事件处理器 | **75 个**，分布在 17 个 partial | §6.6；如 `MainWindow.xaml:600 Click="OnParseClick"` |
| `x:Name` 控件 | **137 个** | §6.6 |
| `async void` | 24 处，几乎全是 handler / 定时器 | 如 `Browse.cs:120 OnModeChanged` |
| `Dispatcher.BeginInvoke` | Tasks 7、xaml 3、Account 2、Pending 2、Aliyun/Xunlei/Browse/Favorites/History/Log/Theme 各 1–2 | `Tasks.cs:725`、`Pending.cs:1037` |
| `ConfigureAwait(false)` | Pending 16、Download 7、Favorites 4、History 4、Xunlei 4 | `Pending.cs:1464` |
| `CheckAccess()` | 6 处 | `Pending.cs:1037`、`Pending.cs:2250`、`Log.cs:1133` 等 |
| 日志出口 | `EnqueueLog` 1 个定义 + 6 个调用点；`Log` 259 次、`LogDetail` 153 次 | `Download.cs:101`、`Log.cs:119/208`、`xaml.cs:857` |
| 静态日志 sink | 7 个 + `DiagProbe.Sink` | `xaml.cs:752`、`xaml.cs:935-967` |

---

## 2. 上下文簇

统计口径：一个方法"属于某簇"= 方法体里出现该簇任一字段；"独占"= 只出现该簇字段（不碰其它簇）。**独占方法数决定"能不能按方法搬"，字段数决定"能不能按状态搬"。**

### 2.1 分享会话（`ShareSession`）

| 项 | 内容 |
|---|---|
| 规模 | 11 字段 / 120 处代码引用 / 9 个文件 |
| 字段 | `_shareClient@xaml:202`、`_pwdId@251`、`_stoken@253`、`_shareUrl@264`、`_panKind@271`、`_panProvider@275`、`_panShareRef@279`、`_startFid@606`、`_passcode@610`、`_transitFolderFid@Browse:1546`、`_transitFolderOwner@Browse:1549` |
| 写点 | **只有 Browse.cs**（`_panKind` 355/550、`_panShareRef` 356/551、`_pwdId` 223/387/572、`_stoken` 224/433/577、`_shareUrl` 394/576、`_startFid` 225/447/597、`_passcode` 397/564、`_shareClient` 411/420、`_panProvider` 360/549）+ 初始化；`Misc.cs:114` 退出时 `_panProvider?.Dispose()` |
| 独占方法 | 6 个 / 303 行：`BuildJobs@Download:1819`、`OnFavoriteLinkClick@Favorites:572`、`CollectFilesAsync@Download:1910`、`ExportLinksFromDialog@Download:883`、`FetchOtherPanDirPageAsync@Download:359`、`DirSizeKey@Browse:881` |
| 其余 25 个方法 | 同时碰导航/任务/账号字段（例如 `OnParseClick` 也碰 `_files`、`_dirCache`）→ **不能按方法搬** |
| 被谁读 | Download、Browse、QrLogin、Settings、Favorites、Account、History、Misc、Pending |
| 不变量 | ① 解析前 `_panProvider.Dispose()` 后置 null（`Browse.cs:357-360`）；② `_shareClient` 重建前 Dispose（`:408-420`）；③ **解析路径绝不能动 `_client`**（注释 `Browse.cs:337-345`，这是"登录着 UC 解析夸克分享会被顶掉"的旧 bug）；④ `_pwdId/_stoken` 由 `ApplyNav` 从快照恢复（`Browse.cs:223-224`、`596-597`） |

### 2.2 登录账号（`PanAccount`）

| 项 | 内容 |
|---|---|
| 规模 | 14 字段 / 238 处代码引用 / 12 个文件 |
| 字段 | `_client@xaml:162`、`_quarkCache@180`、`_providerCache@185`、`_startupLoginTask@249`、`_activeKind@296`、`_ownProvider@332`、`_loginExpired@1502`、`_panLive@Tasks:2152`、`_panNick@Tasks:2155`、`_panUsed@2166`、`_panTotal@2168`、`_panLiveValidating@2170`、`_panLiveDone@2172`、`_lastCookiePersistUtc@Account:1713` |
| 写点 | Account.cs（`_client` 13 处、`_ownProvider` 5、`_activeKind` 4、`_loginExpired` 4、`_lastCookiePersistUtc` 2）、Tasks.cs（`_panLive*`、`_panNick`）、xaml 初始化 |
| 独占方法 | 28 个 / 630 行（`ParkCurrentPan@Account:1567`、`ActivateCachedPanAsync@1605`、`DropCachedPan@1530`、`InvalidateAccountCaches@183`、`ClientForKind@Download:2402`、`ProviderForKind@2415`、`AccountTagFor@Pending:392`、`PanIsLive@Tasks:2184`、`InvalidatePanLive@2585` 等） |
| 留在 MainWindow 的 | `ApplyLoginAsync@Account:1839-1970`（132 行）、`ApplyProviderLoginAsync@2027-2467`（441 行）——登录编排 + UI + 四家协议分支，**本方案不搬** |
| 不变量 | ① `ParkCurrentPan` 先用**旧** `_activeKind` 决定缓存键，再改 `_activeKind`（`Account.cs:1867-1876`）；② 身份四项 `<c>ActivePanKind/Who/AvatarUrl/CurrentAccountKey</c>` 只由登录动作写（`Account.cs:1897`、`2353`），`RememberBrowsePan` 只写 `LastBrowsePanKind`（`Tasks.cs:1656` 注释）；③ 换账号必须 `InvalidateAccountCaches()`（`Account.cs:1885`），它会清 `_driveNav` 但**刻意不清** `_shareNav`（`Account.cs:169-201`） |

### 2.3 目录导航（`BrowseState`）

| 项 | 内容 |
|---|---|
| 规模 | 23 字段 / 207 处代码引用 / 9 个文件 / **7 个文件有写点** |
| 字段 | 导航游标：`_files@65`、`_pathList@89`、`_fidStack@91`、`_curFid@612`、`_startFid`（在分享簇）、`_curDir@1584`；快照：`_shareNav@133`、`_driveNav@135`；视图：`_filesView@139`、`_fileFilter@141`、`_loadingDir@148`、`_emptyStatePending@2059`、`_syncingNav@2055`；缓存：`_dirCache@1579`、`_dirSizeCache@Browse:877`、`_dirCacheAccountTag@Browse:936`、`_dirLoadToken@1588`、`_dirLoadingMore@1592`、`_dirSizeQueue@1596`、`_dirSizeRunning@1600`、`_dirSizeBudget@1604`、`_dirSizeCts@1608`、`_dirSizeGen@1612`、`_dirSizeCtx@1642` |
| 写点 | Browse（主）、Favorites（`_curFid/_pathList/_fidStack`）、Account（`_dirCacheAccountTag`、`_driveNav`）、Download（`_files.Add`、`_curDir`）、Settings（`_curDir/_dirLoadingMore`）、Tasks（`_fileFilter/_emptyStatePending`）、QrLogin（`_dirSize*`） |
| 独占方法 | 21 个 / 564 行（`LoadDirAsync@807`、`DrainDirSizeQueueAsync@939`、`OnModeChanged@120`、`UpdatePathText@1342`、`OnBreadcrumbClick@1410`、`QueueDirSizeScan@QrLogin:643`、`OnUp@1014`、`BuildCrumbs@1313`、`ResetNav@253` 等） |
| 不变量 | ① `_files` 必须是**同一个 ObservableCollection 实例**（绑定 `xaml.cs:754`）；② `ApplyNav` 的"解绑 ItemsSource → 一次性填满 → 重绑"不能搬走（`Browse.cs:205-211`，这是"大目录切回来卡住"的修复）；③ 快照还原后必须同步 `_curDir`，否则滚动会把分享文件追加进我的网盘（`Browse.cs:237-247` 的长注释）；④ `_driveNav` 换账号清空、`_shareNav` 不清（`Account.cs:169-201`） |

### 2.4 策略快照（`PolicySnapshot`）

| 项 | 内容 |
|---|---|
| 规模 | 2 字段 / 125 行 / 1 个外部引用 |
| 字段 | `_policy@Policy.cs:38`、`_policyRevision@40` |
| 方法 | `UiPolicy@49`、`RebuildPolicy@70`、`CapturePolicy@95` |
| 外部依赖 | `RebuildPolicy` 4 个调用点：`Settings.cs:709/799/1028`、`xaml.cs:1041`；`UiPolicy` 12 处引用 |
| 不变量 | 只允许 UI 线程写；读走 `Volatile.Read`；四个捕获点缺一个就"改了不生效"（`Policy.cs:55-70` 的注释列了四处） |

### 2.5 转存清理（`StoredCleanupService`）

| 项 | 内容 |
|---|---|
| 规模 | 5 字段 / 285 行 / 9 方法 / 4 个外部入口 |
| 字段 | `_storedJournal@Cleanup:43`、`_storedJournalLoaded@46`、`_storedJournalLoadFailed@49`、`_storedSweepStarted@50`、`_itemByDest@59` |
| 方法 | `TrackItemForDest@63`、`StoredJournalPath@69`、`StoredRecord@84`、`LoadStoredJournal@89`、`SaveStoredJournal@113`、`NoteStored@141`、`ResolveProviderForCleanup@153`、`CleanupStoredForDestAsync@169`、`CleanupStoredForItemAsync@182`、`SweepStaleStoredAsync@235` |
| 外部依赖 | `_ownProvider/_providerCache/CreateProviderFor/IsLoggedInAny`（查客户端）、`_settings.AutoClean`、`LogDetail` |
| 不变量 | **记账先清、再判 AutoClean**：`item.StoredIds.Clear()` + `SaveStoredJournal()` 必须在 `if (!AutoClean)` 之前（`Cleanup.cs:186-211` 的注释解释过：关掉开关也不能让 `StoredIds` 一直挂着） |

### 2.6 设置（`SettingsAccess`）

| 项 | 内容 |
|---|---|
| 规模 | 1 字段 / 393 引用 / 20 文件 / 99 处写 |
| 字段 | `_settings@xaml:614` |
| 写入分布 | Account 46、Settings 25、xaml 6、Xunlei 6、Download 4、Aliyun 4、Tray 4、Misc 1、Clipboard 1、Theme 1 |
| 持久化 | `SettingsStore.Save(_settings)` **27 处**，散在 8 个文件 |
| 相关但**不属于**本簇 | `_applyingSettings@155`（UI 赋值守卫，Settings/SettingsGuard 用）——留在 MainWindow |

### 2.7 日志（`LogPipeline`，**本轮不拆**）

| 项 | 内容 |
|---|---|
| 字段 | `_logQueue@1344`、`_logAll@1372`、`_logVerbose@1376`、`_logViewDirty@1394`、`_logFlushTimer@1398`、`_logPurgeTimer@1401`、`_logQueueOverflowNotified@1342`、`_logRenderedCount@1473`；去重/限流在 `Log.cs:75-81`、`339-341` |
| 入口 | `Log@Log.cs:119`、`LogDetail@208`、`App.LogSink@xaml:857`、`DiagProbe.Sink@xaml:752`、7 个静态 sink `xaml:935-967` |
| 为什么不拆 | 去重、限流、UI 刷新、落盘四件事耦合；没有日志黄金样本，搬了无法证明行为不变（`PLAN-DETAIL.md` 也建议不要先做 presenter） |

### 2.8 边界簇（本轮不动，但要知道它们的归属）

| 簇 | 字段 | 结论 |
|---|---|---|
| 灵动岛 | `Island.cs` 14 字段 | 唯一零外部字段引用；但 17 个方法里 12 个直接操作 `Island/IslandShift` 控件与 `DispatcherTimer` → 要搬必须带 UI 宿主接口，收益 < 风险，**保持 partial** |
| 剪贴板 | `_clipboardHookHwnd@691`、`_hooksOnHwnd@698`、`_clipboardLastPwdId@708` | 与 Win32 钩子 + `FillAndParse` 回调耦合；可搬，但不是本轮 |
| 托盘/小窗 | `_tray@96`、`_mini@99`、`_miniLeft/_miniTop@102`、`_exiting@105`、`_trayHintShown@108` | 纯 UI 生命周期，**不搬** |
| 待办签名 | `_pendingSig@1703`、`_pendingLightSig@1722`、`_pendingSuppress@1740`、`_pendingSkipped@1743`、`_pendingSkipLimit@1746` | 4 个文件写；先冻结，Step 7 之后再谈 |
| 任务列表 | `_tasks@72`、`_taskView@87`、`_taskFilter@85`、`_suppressTaskSync@76`、`_taskByJob@1759`、`_pauseAllSig@1822`、`_batchRunningCount@2012` | 与 `ObservableCollection` 绑定 + 4 个分类共用同一集合（`xaml.cs:78-84` 注释）→ **不搬** |

---

## 3. 冻结边界（改任何一步都不能碰）

| # | 冻结内容 | 证据 | 允许的接触方式 |
|---|---|---|---|
| **F1** | 75 个 XAML 事件处理器必须留在 MainWindow；新类不得引用任何 `x:Name` 控件 | `MainWindow.xaml:600` 等；137 个 `x:Name` | handler 里调新类的方法；新类通过参数/返回值拿数据 |
| **F2** | UI 线程亲和：新状态类的公开方法只在 UI 线程调用；**不引入锁、不引入 `Task.Run`、不把 `ConfigureAwait(false)` 带进新类** | 24 个 `async void`；`Pending.cs:1464` 的 16 处 `ConfigureAwait(false)`；`Tasks.cs:725` 的 `BeginInvoke` | 构造时记 `Thread.CurrentThread.ManagedThreadId`，Debug 下断言（Release 不生效） |
| **F3** | 日志唯一出口 `EnqueueLog`；新类只收注入的 `Action<string>`（`LogDetail`），不得碰 `_logQueue` / `LogStore` / `App.LogSink` | `Download.cs:101`；6 个调用点；`xaml.cs:752/857/935-967` | 构造函数注入委托 |
| **F4** | 客户端/Provider 生命周期分两套：账号侧（`_client/_ownProvider/_quarkCache/_providerCache`）与分享侧（`_shareClient/_panProvider`）各自唯一所有者；**禁止跨簇 Dispose**；`ShareClient` 的"借"只在 MainWindow 合成 | `xaml.cs:206-209`；`Browse.cs:337-345/357-360/408-420`；`Account.cs:1567-1594` | 合成属性留在 MainWindow |
| **F5** | `_files` 必须是同一 `ObservableCollection` 实例；`FileList.ItemsSource` 的解绑/重绑留在 MainWindow | `xaml.cs:754`；`Browse.cs:205-211` | 新类只做 `Clear/Add`，不 new 集合 |
| **F6** | 导航快照语义：`_driveNav` 换账号清空、`_shareNav` **刻意不清**；`ApplyNav` 必须同步 `_curDir` | `Account.cs:169-201`；`Browse.cs:237-247` | 只通过 `CaptureNav/ApplyNav/ResetNav` 改 |
| **F7** | 解析闸门 `_parseInFlight` 必须在任何副作用之前（否则第二次解析会 Dispose 第一次正在用的客户端） | `Browse.cs:277-302` | 原样保留在 `OnParseClick` 第一行 |
| **F8** | 策略四个捕获点必须全部继续调 `RebuildPolicy` | `Policy.cs:55-70`；`Settings.cs:709/799/1028`；`xaml.cs:1041` | 搬走后保留同名转发 |
| **F9** | 设置的 27 处 `SettingsStore.Save(_settings)` 原样保留；搬家步骤里不改保存时机 | grep 结果 27 处 | Step 6 只换"谁持有对象"，不换"何时保存" |
| **F10** | `_pendingLightSig/_pendingSuppress` 的跨文件写是契约（轻量指纹 + 抑制落盘） | `xaml.cs:1722-1746`；`Download.cs:1659-1737`；`Pending.cs:172-182/965`；`Tasks.cs:687` | Step 7 之前一行不动 |
| **F11** | 身份写入只发生在登录动作：`ActivePanKind/Who/AvatarUrl/CurrentAccountKey`；`LastBrowsePanKind` 只由"记住最后浏览"写 | `Account.cs:1897/2353`；`Tasks.cs:1656` | PanAccount 只提供属性，不封装"登录成功" |

---

## 4. 抽取顺序

### 总览

| Step | 新类 | 搬走 | 字段 | 引用点 | 写点文件 | 建议 |
|---|---|---|---:|---:|---:|---|
| 0 | 审计脚本 + 基线 | — | 0 | 0 | — | 先做 |
| 1 | `PendingSourceRules`（Core） | 两份重复判据合一 | 0 | 0（签名不变） | — | 先做 |
| 2 | `DownloadPolicyProvider` | 策略快照 | 2 | 0（保留 `UiPolicy/RebuildPolicy`） | 1 | 试点 |
| 3 | `StoredCleanupService` | 转存清理全部 | 5 | 0（保留 4 个入口） | 1 | 做 |
| 4 | `ShareSession` | 分享凭证/客户端 | 11 | ~120 | 1（Browse） | **最大收益** |
| 5 | `PanAccount` | 账号/客户端缓存 | 14 | ~238 | 3（Account/Tasks/xaml） | 做，分 3 提交 |
| 6 | `SettingsAccess` | `_settings` 所有权 | 1 | 0（属性转发） | 10 | **最后的状态收口** |
| 7 | `BrowseState` | 目录导航 | 23 | ~207 | 7 | **下一轮**（UI 绑定最重） |
| 8 | `LogPipeline` | 日志 | ~15 | — | — | **不做**（除非有黄金样本） |

**为什么不是先搬最大的**：`Download/Tasks/Pending/Account/Browse` 的方法互相咬合——分享簇 31 个方法里只有 6 个"只碰分享字段"，其余 25 个同时碰导航/任务字段。按方法搬必然把别的簇一起拖进来，制造第二套状态。**本方案的每一大步都只搬"字段 + 它的读写属性"，方法体留在原地。**

---

### Step 0：冻结基线（不改源码）

| 项 | 内容 |
|---|---|
| 产出 | `mw_boundary_audit.py`（分析时临时脚本，未入库）（只读、stdlib）+ `docs/handoff/MAINWINDOW-BASELINE.md`（一次快照） |
| 脚本输出 | 每文件行/字段/方法；每个字段的「读文件集合 / 写点集合」；75 个 handler；`Dispatcher/BeginInvoke/ConfigureAwait(false)/lock` 计数；JSON |
| 提交 | `chore(audit): 冻结 MainWindow 拆分基线` |
| 验收 | 在 `baf2c15` 上跑一次，把 JSON 存档；之后每一步前后各跑一次，`diff` 只允许出现预期的字段归属变化 |
| 为什么 | 没有这个，"行为不变"只能靠嘴说。脚本是后续每一步的唯一客观证据 |

> 如果不想往仓库加脚本：把脚本放 `~/.capy/work/`，只提交 `docs/handoff/MAINWINDOW-BASELINE.md` 的快照数字。二者选一，但必须有快照。

---

### Step 1：两份重复的"来源判据"合一（`PendingSourceRules`）

| 项 | 内容 |
|---|---|
| 为什么第一 | 0 字段、0 状态、0 调用点变化；但它消除一个"两份实现必须一致"的隐患 |
| 现状 | `MainWindow.Pending.cs:1531-1543 ResolvePendingSource(PendingInfo)` 与 `HistoryStore.cs:840-861 PendingTask.ResolveSource()` 是同一套四分支；`Pending.cs:1527` 的注释自己写着"两边必须用同一套规则" |
| 新文件 | `GeZi.Core/Support/PendingSourceRules.cs`（待建）：`public static PendingSource From(bool fromShare, int panKind, string savedFid)`，内部用 `LinkRoutePolicy.IsProviderKind(int)`（`Core/Support/LinkRoutePolicy.cs:87`） |
| 改动 | ① `HistoryStore.ResolveSource()` 保留 `Source > 0` 快速路径，其余 3 分支改调 `From(...)`；② `MainWindow.ResolvePendingSource` 整体改调 `From(pi.FromShare, pi.PanKind, pi.SavedFid)` |
| 字段 | 无 |
| 调用点 | 0（两个方法签名不变） |
| 提交 | 1 个：`refactor(pending): 来源判据收敛到 PendingSourceRules` |
| 编译门 | 0 warning 0 error；自检加 4 条断言（自有/Provider/已转存/免转存） |
| 行为门 | 旧续传记录 4 类各一条，续传列表"可续传/需重新解析"与改前一致 |
| 回滚 | `git revert` 单提交 |

**改错会怎样**：`ShareProvider` 与 `ShareNoSave` 判反 → 续传时拿游客任务去要 stoken，用户看到"续传凭空失败"；或把可续传的判成不可续传。**只读预验证**：把两个函数的分支表并排列出来，逐行对；确认 `HistoryStore` 的 `Source>0` 短路没被搬进规则。

---

### Step 2：策略快照（`DownloadPolicyProvider`）—— 试点

| 项 | 内容 |
|---|---|
| 为什么第二 | 2 个字段、1 个外部引用、0 个调用点变化；用它验证"状态类 + 转发属性"这套模式 |
| 新文件 | `GeZi/DownloadPolicyProvider.cs`（待建）（必须在 `GeZi` 项目：`AppSettings` 在 `src/GeZi/Settings.cs:30`） |
| 搬走字段 | `_policy@Policy.cs:38`、`_policyRevision@Policy.cs:40` → 类内 `private` |
| 搬走方法 | `CapturePolicy@Policy.cs:95-122` 整体；`RebuildPolicy@70-92` 的"递增 revision + Capture + Volatile.Write"三行 |
| 留在 MainWindow | `UiPolicy@49`、`RebuildPolicy@70` 两行转发；try/catch 与 `LogDetail("策略 v…")` 原样保留 |
| 持有者 | `private readonly DownloadPolicyProvider _policyProvider = new DownloadPolicyProvider();`（字段初始化器，无依赖） |
| 调用点 | **0**：`UiPolicy` 12 处、`RebuildPolicy` 4 处全部不动 |
| 提交 | 1 个：`refactor(policy): 策略快照收口到 DownloadPolicyProvider` |
| 编译门 | 0 warning 0 error；自检若有策略断言全过 |
| 行为门 | 改"最大总速度"→ 详细日志出现"策略 vN"且并发/限速数字变化；四个捕获点逐个触发一次 |
| 回滚 | 单提交 |

**改错会怎样**：`UiPolicy` 不再在 null 时重建 → 后台拿到 0 并发 → 下载"卡在 0 线程"；`Volatile` 写丢 → 后台读到旧策略，"限速改了不生效"。**只读预验证**：`grep -n "RebuildPolicy()" src/GeZi` 必须是 4 个调用 + 1 个定义；`grep -n "Volatile.Read\|Volatile.Write" src/GeZi` 搬后只应出现在新类。

---

### Step 3：转存清理（`StoredCleanupService`）

| 项 | 内容 |
|---|---|
| 为什么第三 | 5 个字段、4 个外部入口、285 行；是"叶子服务"，不参与 UI 编排 |
| 新文件 | `GeZi/StoredCleanupService.cs`（待建）（含 `IStoredCleanupHost`） |
| 搬走字段 | `_storedJournal@43`、`_storedJournalLoaded@46`、`_storedJournalLoadFailed@49`、`_storedSweepStarted@50`、`_itemByDest@59` |
| 搬走方法 | `TrackItemForDest@63-67`、`StoredJournalPath@69-82`、`StoredRecord@84-87`、`LoadStoredJournal@89-111`、`SaveStoredJournal@113-135`、`NoteStored@141-150`、`ResolveProviderForCleanup@153-163`、`CleanupStoredForDestAsync@169-176`、`CleanupStoredForItemAsync@182-229`、`SweepStaleStoredAsync@235-282` |
| 宿主接口 | `IPanProvider ResolveProvider(PanKind)`、`bool IsLoggedInAny { get; }`、`bool AutoClean { get; }`、`void LogDetail(string)`；MainWindow **显式实现**（不扩大公开面） |
| 持有者 | `private readonly StoredCleanupService _cleanupService;` 在构造函数里 `new StoredCleanupService(this)`（必须晚于 `_settings` 初始化） |
| 调用点 | **0**：保留 `NoteStored/TrackItemForDest/CleanupStoredForDestAsync/SweepStaleStoredAsync` 四个同名转发 |
| 提交 | 1 个：`refactor(cleanup): 转存清理收口到 StoredCleanupService` |
| 编译门 | 0 warning 0 error |
| 行为门 | 下载一个阿里/迅雷分享文件 → 完成后 `GeZi.cleanup.txt` 记录先减后删；关掉"自动清理"→ 记录清空但云端文件保留（`Cleanup.cs:194-211` 的行为） |
| 回滚 | 单提交 |

**改错会怎样**：
- `typeof(MainWindow).Assembly.Location` 改成别的程序集/入口程序集 → 手记文件路径变化 → 崩溃恢复记录成孤儿（云端留垃圾，用户看不见但配额被占）。
- `_itemByDest` 丢了 `OrdinalIgnoreCase` → Windows 路径大小写不同就查不到 → 转存副本不删。
- 把 `if (!AutoClean)` 提到记账清理之前 → `StoredIds` 永远挂着，下次终态重复处理。

**只读预验证**：查 `StoredJournalPath` 只有 1 处；把 `CleanupStoredForItemAsync` 的语句顺序打印出来逐行标号（Clear → Save → AutoClean → provider → Cleanup）。**编译后验证**：同一台机器上，改前/改后各跑一次"解析→下载→完成"，`GeZi.cleanup.txt` 内容一致。

---

### Step 4：分享会话（`ShareSession`）—— 最大收益

| 项 | 内容 |
|---|---|
| 为什么第四 | 11 个字段、120 处引用，但**写点只在 Browse.cs**（+初始化）；这是全仓唯一"大簇且天然单写者" |
| 新文件 | `GeZi/ShareSession.cs`（待建） |
| 搬走字段 | 见 §2.1；`_panKind/_panProvider/_panShareRef/_shareClient/_pwdId/_stoken/_shareUrl/_startFid/_passcode/_transitFolderFid/_transitFolderOwner` |
| 搬走方法 | **本轮不搬方法**（31 个方法里只有 6 个独占；其余同时碰导航字段）。只把"解析前的 Dispose 序列"留成 Browse 里的原样代码，逐行改成 `_share.X = …` |
| 留在 MainWindow | `ShareClient@xaml:206-209`、`TransitClient@226-246` 两个**合成属性**（它们要读账号侧 `_client`/`_activeKind`）；这是唯一的跨簇合成点 |
| 持有者 | `private readonly ShareSession _share = new ShareSession();` |
| 调用点 | 4a：0（加转发属性）；4b：~120 处机械替换 `_x` → `_share.X`，删除转发属性 |
| 提交 | 2 个：`refactor(share): 建 ShareSession 壳（零调用点变化）` + `refactor(share): 分享状态改走 ShareSession` |
| 编译门 | 0 warning 0 error；4b 后 `grep -n "_panKind\|_pwdId\|_stoken" src/GeZi` 只应命中 `ShareSession.cs` 和转发点 |
| 行为门 | ① 解析夸克分享 → 下载；② 解析 UC 分享 → 下载；③ 登录阿里账号后解析夸克分享 → **账号不被顶掉**（F4 的核心场景）；④ 解析另一个分享 → 旧 `_panProvider/_shareClient` 被 Dispose、无 `ObjectDisposedException` |
| 回滚 | 4b 单提交 revert；4a 可保留 |

**改错会怎样**：
- 把 `ShareClient` 的 "`?? _client`" 搬进 `ShareSession` → 分享类必须持有账号类引用 → 两个类互指，正是你担心的结构。**禁止**。
- 调换 `_panProvider.Dispose()` 与 `_panKind = parseKind` 的顺序 → 极端情况下旧 provider 用新 kind 释放。
- `ApplyNav` 绕过 `ShareSession` 直接写 `_pwdId/_stoken` → 两个写者（Browse + 导航）。

**只读预验证**：`grep -n "_client\|_activeKind\|MainWindow" GeZi/ShareSession.cs` 必须为空；`grep -n "Dispose()" src/GeZi/MainWindow.Browse.cs` 的 4 处顺序与改前逐行一致。

---

### Step 5：登录账号（`PanAccount`）

| 项 | 内容 |
|---|---|
| 为什么第五 | 14 字段 / 238 引用，但写点集中在 Account.cs（`_client` 13 处全在一处），Tasks 只写显示态（`_panLive*`） |
| 新文件 | `GeZi/PanAccount.cs`（待建） |
| 搬走字段 | 见 §2.2 的 14 个 |
| 搬走方法（生命周期，约 630 行里的 250 行） | `OwnProviderToken@Account:142-162`、`InvalidateAccountCaches@183-201`、`DropCachedPan@1530-1552`、`ParkCurrentPan@1567-1594`、`ActivateCachedPanAsync@1605-1676`、`ClientForKind@Download:2402-2410`、`ProviderForKind@2415-2423`、`AccountTagFor@Pending:392-408`、`PanIsLive@Tasks:2184-2190`、`InvalidatePanLive@2585-2603`、`PanUsedOf/PanTotalOf/PanLiveNick@Tasks:2210-2251` |
| **不搬** | `ApplyLoginAsync@Account:1839-1970`、`ApplyProviderLoginAsync@2027-2467`（UI + 四家协议 + 弹窗）；`_panSwitchSeq/_panSwitchGate/_panThumbAnimate`（UI 切换闸门，`Tasks.cs:1598-1650`） |
| 持有者 | `private readonly PanAccount _panAccount = new PanAccount();` |
| 调用点 | 5a：0（壳 + 转发属性）；5b/5c：~238 处机械替换，按子簇删转发（先 `_client/_ownProvider/_quarkCache/_providerCache/_activeKind`，再 `_panLive*/_panNick/_panUsed/_panTotal`） |
| 提交 | 3 个：壳 / 客户端与缓存 / 容量显示态 |
| 编译门 | 0 warning 0 error；`grep -n "_quarkCache\[" src/GeZi` 只应命中 `PanAccount.cs` |
| 行为门 | ① 四家逐个登录 → 切走 → 切回（缓存命中，不重新登录、无 5–6 秒等待）；② 登出 → 再登录；③ 阿里/迅雷登录后切夸克（`_ownProvider` 必须进缓存而非 Dispose）；④ 启动自动登录 + 昵称/头像 |
| 回滚 | 5c → 5b → 5a 逐级 revert，每级都编译 |

**改错会怎样**：
- `ParkCurrentPan` 在 `_activeKind` 改完之后才取缓存键 → 客户端被存到**新**账号名下 → 下一次切回旧账号时拿到别人的客户端（**跨账号复用，最严重**）。
- 把 `_ownProvider` 跟着 `_client` 一起 Dispose → 阿里/迅雷切回要重新登录，用户点两下卡两次。
- 让 `RememberBrowsePan` 写 `ActivePanKind` → 重启后"登录身份"被浏览动作改掉（`Tasks.cs:1656` 明确禁止）。

**只读预验证**：把 `ApplyLoginAsync` 里 `ParkCurrentPan(kind) → _client=client → _ownProvider=null → _activeKind=kind → _quarkCache[kind]=client → InvalidateAccountCaches()` 的调用序列打印出来（`Account.cs:1867-1885`），改后必须同序；`grep -n "ActivePanKind =" src/GeZi` 只允许出现在登录路径。

---

### Step 6：设置收口（`SettingsAccess`）—— 最后的状态搬家

| 项 | 内容 |
|---|---|
| 为什么最后 | 393 处引用 / 20 文件 / 99 处写；它是所有簇的公共依赖，先动会让所有验证失去基线 |
| 新文件 | `GeZi/SettingsAccess.cs`（待建） |
| 搬走字段 | **只有 `_settings@xaml:614`** |
| 留在 MainWindow | `_applyingSettings@155`（UI 赋值守卫，属于界面层） |
| 持有者 | `private readonly SettingsAccess _settingsAccess = new SettingsAccess();` |
| MainWindow 保留 | `private AppSettings _settings { get => _settingsAccess.Current; set => _settingsAccess.Current = value; }` —— **纯转发，无后备字段** |
| 调用点 | **0**：393 处读写、27 处 `SettingsStore.Save(_settings)` 全部不动 |
| 提交 | 1 个：`refactor(settings): _settings 所有权收口到 SettingsAccess` |
| 编译门 | 0 warning 0 error；启动不 NRE |
| 行为门 | 启动读设置正确；改任一设置项 → 重启仍在；四家 Cookie 各归各字段 |
| 回滚 | 单提交 |

**明确不做**（写进提交说明）：不合并 99 处 `_settings.X =`，不改 27 处 `Save` 的时机，不引入"设置变更通知"。那些是 6b，需要单独一轮 + 设置项清单。

**改错会怎样**：属性 setter 漏写 → 构造函数里 `_settings = SettingsStore.Load()` 赋给临时变量 → 启动后 `_settings` 为 null → 20 个文件全 NRE（程序起不来）。**只读预验证**：`grep -n "private AppSettings _settings;"` 必须为 0；`grep -n "ref _settings\|out _settings"` 必须为 0；`grep -n "_settings ="` 只命中属性 setter 和构造函数。

---

### Step 7：目录导航（`BrowseState`）—— 下一轮，本轮不做

| 项 | 内容 |
|---|---|
| 规模 | 23 字段 / 207 引用 / **7 个写点文件** |
| 为什么不在本轮 | 唯一一个"字段和 UI 绑定实例强耦合"的簇：`_files` 是 `FileList.ItemsSource` 的同一个实例，解绑/重绑必须留在 MainWindow；`ApplyNav` 还要同步 `_curDir` 才能防止跨模式串目录 |
| 最小可行切法 | `BrowseState` 只持有 `_files`（同一实例的引用）+ `_fidStack/_pathList/_curFid/_curDir/_shareNav/_driveNav/_dirCache/_dirSize*`；`ApplyNav` 拆成"数据部分（类内）+ 解绑/重绑（MainWindow）" |
| 禁止 | 在类内 `new ObservableCollection`；把 `FileList` 传进类；把 `_curDir` 与 `_files` 分开两个所有者 |
| 验收 | 大分享目录滚 200 条 → 切"我的网盘" → 切回：列表、滚动位置、路径一致；再滚动不出现"分享文件跑进我的网盘" |
| 风险 | 高。改错的表现是"卡顿 / 列表串目录 / 快照丢失"，且只在真机大目录下复现 |

---

### Step 8：日志（`LogPipeline`）—— 不做

`EnqueueLog` 是唯一漏斗（`Download.cs:101`），但它同时管：队列上限 20000（`:103`）、去重（`Log.cs:75-81`）、分级（`LogClassify`）、UI 刷新定时器、落盘。没有日志黄金样本前，拆它等于把"用户看不到日志/内存爆"的风险引入。**保持现状**。

---

## 5. 风险矩阵

| Step | 典型改错 | 用户可见后果 | 只读预验证（不 build） | 编译后验证 |
|---|---|---|---|---|
| 1 | 四分支判反；把 `Source>0` 短路搬进规则 | 续传失败/误标"需重新解析" | 两函数分支表逐行对照；`grep "== 2 \|\| == 3"` 应为 0 | 4 条断言 + 旧记录 4 类各一条 |
| 2 | `UiPolicy` 不重建；Volatile 丢 | 0 并发卡死；限速不生效 | 4 个 `RebuildPolicy()` 调用点仍在；`Volatile.*_policy` 只在新类 | 改限速看"策略 vN"日志 |
| 3 | 手记路径变；字典 comparer 丢；AutoClean 判断提前 | 云端垃圾不清理；重复清理；关开关仍删文件 | `GeZi.cleanup.txt` 只剩 1 处；`OrdinalIgnoreCase` 仍在；语句顺序标号 | 阿里/迅雷各下一次，比对 `GeZi.cleanup.txt` |
| 4 | `ShareSession` 反向依赖 `_client`；Dispose 顺序变；`ApplyNav` 直写 | 解析把登录账号顶掉；`ObjectDisposedException`；分享状态被导航覆盖 | 新类里 `grep "_client\|_activeKind\|MainWindow"` 为空；Dispose 四处顺序不变 | 夸克/UC 各解析一次 + 登录阿里后再解析夸克 |
| 5 | 缓存键用错 kind；`_ownProvider` 被误 Dispose；身份被浏览动作写 | **跨账号复用客户端**（隐私）；反复重登；重启身份错 | `ParkCurrentPan` 调用序列；`ActivePanKind =` 只出现在登录路径 | 四家登录/切换/登出；观察是否重新走登录 |
| 6 | 转发属性 setter 漏；`ref _settings` | 启动 NRE（全程序） | `private AppSettings _settings;` 为 0；`ref/out _settings` 为 0 | 启动 + 改一项设置 + 重启 |
| 7 | 新集合实例；类内碰 `FileList`；`_curDir` 不同步 | 列表空白/卡顿/串目录 | `new ObservableCollection<ShareFileItem>` 计数不变；`FileList.ItemsSource` 只在 MainWindow | 大目录往返 + 滚动 |
| 8 | 去重/限流改判据 | 日志刷屏/内存涨/日志丢失 | — | 需黄金样本，故不做 |

**全局风险**：这个目录**正在被另一条线改**（HEAD 在我分析期间前进了 4 个提交）。每一步开工前：`git log -1` 必须与基准一致，或先 rebase；否则行号全错。**不要**用 `git reset --hard` 回退别人的在途提交。

---

## 6. 只读验证手册（可复现命令）

### 6.1 先存快照

```bash
cd "C:/Users/dove/Desktop/测试/review/repo"
git log -1 --format='%H %s'
wc -l src/GeZi/MainWindow*.cs | tail -1
python ~/.capy/work/mw_boundary_audit.py --json > ~/.capy/work/mw-before.json
```

每一步做完再跑一次 `--json > mw-after.json`，用 `diff` 只看**预期字段**的 `readers/writers` 变化；其它字段的任何变化都说明这一步越界了。

### 6.2 引用闭合（搬完后必须为 0）

```bash
# 以 Step 4 为例：分享字段只允许出现在新类和转发点
grep -rn "_panKind\|_panShareRef\|_shareUrl" src/GeZi --include='MainWindow*.cs'
grep -rn "_pwdId\|_stoken\|_passcode" src/GeZi --include='MainWindow*.cs'
```

预期：4b 之后，`MainWindow*.cs` 里只剩 `ShareSession.cs`（不在 glob 内）与 MainWindow 的合成属性（`ShareClient`/`TransitClient`）。

### 6.3 写点归属

```bash
# 某字段在哪些文件被赋值（含就地改）
grep -rnP "(?<![\w.])_activeKind\s*(?:\?\?=|[-+*/|&]?=)(?!=)" src/GeZi --include='*.cs'
grep -rnP "_quarkCache\s*\[[^]]*\]\s*=" src/GeZi --include='*.cs'
```

预期：Step 5b 之后，`_activeKind =` 只出现在 `PanAccount.cs` + `ApplyLoginAsync` 里的转发属性；`_quarkCache[...] =` 只在 `PanAccount.cs`。

### 6.4 禁改面 diff（必须为空）

```bash
git diff --unified=0 | grep -E '^\+' | grep -E 'Dispatcher|BeginInvoke|Task\.Run|ConfigureAwait\(false\)|lock \(' 
```

任何一行都说明这一步碰了 F2。日志面同理：

```bash
git diff --unified=0 | grep -E '^\+' | grep -E '_logQueue|App\.LogSink|LogStore|EnqueueLog\('
```

### 6.5 搬运等价性

```bash
git diff --color-moved=dimmed-zebra --color-moved-ws=allow-indentation-change
git diff -w --stat
```

要求：diff 的形状 = 「新文件 + 旧文件删块 + 转发行」，不允许出现"顺手改写"。对整块搬移，逐行对比 token（去空白）应完全一致。

### 6.6 XAML 面

```bash
# 75 个 handler / 137 个 x:Name（改前改后都应不变）
grep -oE '\b(Click|SelectionChanged|Checked|Unchecked|TextChanged|MouseDown|MouseUp|MouseDoubleClick|Loaded|Closing|Closed|Drop|DragOver|KeyDown|KeyUp|GotFocus|LostFocus|ValueChanged|Expanded|Collapsed|Scroll|SizeChanged|IsVisibleChanged|PreviewKeyDown|ContextMenuOpening)="[A-Za-z_][A-Za-z0-9_]*"' src/GeZi/MainWindow.xaml | sed 's/.*="//;s/"//' | sort -u | wc -l
grep -c 'x:Name="' src/GeZi/MainWindow.xaml
```

### 6.7 每一步的人工最小场景

| Step | 场景（2 分钟内） |
|---|---|
| 1 | 打开续传列表：4 类来源的旧记录都在，标记与改前一致 |
| 2 | 设置里改"最大总速度"→ 详细日志出现"策略 vN" |
| 3 | 阿里/迅雷各下一个文件 → 完成日志有"已清理临时转存"，`GeZi.cleanup.txt` 归零 |
| 4 | 登录阿里 → 解析一个夸克分享 → 账号卡片仍是阿里（不被顶掉） |
| 5 | 四家来回切两次：第二次不出现"登录中"等待 |
| 6 | 改一个设置 → 重启 → 设置仍在 |

---

## 7. 明确不建议做的三件事

1. **不要先拆日志/历史/账号的 "Presenter"**。它们需要把 `Dispatcher` 亲和、`ObservableCollection` 绑定、模态框一起搬；`PLAN-DETAIL.md:186` 也写了"事件订阅与 Dispatcher 亲和会让行为变化无法靠自检验证"。本轮所有步骤都遵守"状态搬走、UI 留下"。
2. **不要为了减行数去拆 `ResumePendingBatchAsync`（607 行）或 `ApplyProviderLoginAsync`（441 行）**。这两块是用户报障最集中的区域（续传、四家登录），且是"编排"不是"状态"；拆它们需要 golden 场景，不是机械搬家。
3. **不要引入事件总线、双向回调、或给状态类加锁**。状态类的数据流只允许：MainWindow → 类（方法/属性赋值），类 → MainWindow（返回值/只读属性）。需要 UI 时由 MainWindow 传委托进去，且只允许"日志/提示"这类单向副作用。

---

## 8. 附：与台账/计划的差异（供你更新文档）

| 台账说法 | 实测 | 说明 |
|---|---|---|
| `MainWindow.xaml.cs` 2041 行 | **2062** | 又前进了 21 行（S2–S4b） |
| 22 个 partial | **23** | 新增/改名以 `ls` 为准 |
| 24575 行 / 494 方法 / 165 字段 | **24874 / 497 / 167** | 口径：类体缩进 ≤8；const 单列；嵌套类型成员不计 |
| `_settings` 394 处引用、100 处赋值 | **393 代码引用 / 99 处写** | 裸 grep 431（含注释）；394 是含注释口径 |
| `_settings` 10 个文件就地改 | **确认 10 个**（Account 46、Settings 25、xaml 6、Xunlei 6、Download 4、Aliyun 4、Tray 4、Misc 1、Clipboard 1、Theme 1） | 与台账一致 |
| "最小第一步抽 PendingSourceRules / RetryDecision / ShareUrlRules" | **只有 PendingSourceRules 还需要抽** | `ShareUrlParser`（Providers/Shared）、`AutoRetryPolicy`（Core/Support）、`LinkRoutePolicy`（Core/Support）已存在；再抽就是重复 |

---

### 一句话总结

**先把"谁拥有状态"定死（6 个类、单向持有、无事件、无锁），再谈搬方法。** 按 Step 0→6 做，每一步的 diff 形状都可以预测、可以只读验证；Step 7/8 留给下一轮，因为它们的风险不在状态，而在 WPF 的绑定实例与日志时序。
