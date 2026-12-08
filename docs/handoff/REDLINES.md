# 红线 —— 违反就会出事故或返工

> 只收「按字面执行否则会坏事」的条目，不收风格建议。
> 每条给出位置、为什么、以及哪天定的。新加条目请补日期；条目被推翻请标 ~~删除线~~ 并写明被哪条取代，**不要静默删掉**。
> 最后更新：2026-11-19（接手整理，来源：30,000 行开发记忆 + 当前源码核对）

---

## 一、交付与部署

**1. 绝不整目录覆盖部署。**
只能用 `python C:/Users/dove/GeZiTest/deploy.py Release`（白名单复制 + 拉黑 `GeZi.config.xml` / `GeZi.state.json` + 复制后断言 Cookie 非空）。
`cp -rf bin/Release/net48/. <测试目录>/GeZiRelease/` 会用一个空默认 config 覆盖用户配置，把 DPAPI Cookie 清空 —— 用户被登出，且**不可恢复**。**真发生过。**
位置：`C:\Users\dove\GeZiTest\deploy.py`（不在仓库内，见 `STATE.md`）。

**2. `deploy.py` 从 `repo\src\GeZi\bin` 取产物。**
在外副本（`buildcheck\` 之类）编译**不会回写**到这个目录 → 部署出去的是上一次的旧 exe，界面看起来"改了没生效"。
判断方法：`md5sum GeZiRelease/GeZi-download.exe repo/src/GeZi/bin/Release/net48/GeZi-download.exe` 必须一致。

**3. 编译必须走 pwsh / powershell.exe，不能在 bash 里 `dotnet build`。**
bash（MSYS）下恒定 `MSB3883: 意外的异常` + `拒绝访问`，根因是 `.tmpbuild\tmp` 上的 DENY ACE 让 Roslyn 起不来 `csc`。增量"所有项目都是最新的"时会伪装成功，极易误判成代码问题。

**4. 发布包结构：zip 内必须带顶层 `GeZi/` 目录**（用户 2026-11-15 拍板"永久生效"）。
落地在 `tools/package_release.py` 的 `TOP_LEVEL_DIR` + 显式 `writestr("GeZi/", b"")`（`zipfile` 默认不写目录条目，只改 arcname 会少一条）。

**5. 目录里只允许白名单文件。** 每加一个 `Private=true` 的本地 `Reference`，必须同步 `tools/package_release.py` 的 `REQUIRED_BINARIES` / `OPTIONAL_BINARIES`，否则别人的机器启动即 `FileNotFoundException`（`zxing.dll` 漏过）。

## 二、环境

**6. 工作区内不要跑 exe。** 项目目录带 `Low Mandatory Level:(OI)(CI)(NW)` 标签，区内的 exe 是低完整性进程：`ShellExecute(目录)`→5、`Process.Start`→拒绝访问、explorer 子进程→`0xC0000142`。验证一律复制到工作区外的 `GeZiTest\GeZiRelease\`。自查：`whoami /groups | findstr /i Mandatory`（Medium 正常、Low 降权）。

**7. 本机 .NET Framework 的 TLS 不可用**（沙盒无 SChannel 凭据）。协议/API 验证一律用 Python，不要用 .NET 探针下"接口不可用"的结论。

**8. `%TEMP%` 在沙盒内不可写**，自检与探针的临时目录用 `AppDomain.CurrentDomain.BaseDirectory` 或工作区内路径。

## 三、数据与配置

**9-b. 落盘方式按介质自动选（2026-11-19 起；2026-11-22 改成「隐式自动」）。**
设置页**只有两个选项**：顺序写 / 共写，**没有「自动」这一项**（用户要求删掉）。
默认就是自动：用户没点过 → `StorageModeExplicit = false` → 按介质挑一个，radio 上亮着的那个
就是当前生效值；**用户点过任何一项 → `StorageModeExplicit = true` → 永久固定**，换盘不再变。
所有调用方一律读 `EffectiveStorageMode`，**不要直接读 `StorageMode`**（老配置里存的是 1，
直接读会把「从没点过」误当成「用户指定共写」）。
判定规则只有一处：`DiskMedia.AutoModeForPath`（机械盘 / 探测不出 / **USB 总线** → 顺序写，
内置固态 → 共写）；UI 提示行与调度器共用它，不要各写一套。
⚠️ `IsUsbAttached` 只影响**落盘方式**，不影响并发：并发压制看的是 `TreatsAsHdd`（寻道惩罚），
把 USB 也砍到 128 会让 h2 只剩 5~7 MB/s（见 ROUNDS 2026-11-21）。
顺序写**不参与边下边看**（用户明确要求，避免 moov 优先/播放抢占把顺序写变成乱序写），
`TaskItem.CanPlay` 在顺序写且未完成时返回 false；
判断「这个任务是不是顺序写」必须用 `job.ResolvedStorageMode`，不能用 `_settings.StorageMode == 0`。
`MainWindow.Misc.cs` 里原本硬编码 `FusionStorageMode = Shared` 的那行**不要改回去** ——
它会绕过全部设置，让顺序写永远不可能生效。

**9. `Settings` 用 `XmlSerializer`，字段与枚举成员只能"架空"、不能物理删除。**
老配置里存的是枚举**名字**（如 `<StorageMode>SharedFile</StorageMode>`），删掉枚举成员会让反序列化抛异常 → 用户的设置与全部登录凭证一起归零。做法：保留成员、移除入口、代码恒定走新路径。

**10. 用户数据只有两个文件**：`GeZi.config.xml`（登录态 + 设置）与 `GeZi.state.json`（历史 + 未完成任务）。任何测试脚本必须先备份、测完还原。

**11. 转存副本只能在任务终态删除**（`CleanupStoredAsync`）。取链后立刻删源会造成 503 洪泛，16 连接只剩 1 MB/s。

## 四、下载引擎

**12. 分片合并按区间覆盖定位：`S <= target && target <= E`。**
严格 `S == target` 是 2026-10-13 引入的回归：边下边合时 target 落在分片中间 → 找不到片 → 合并线程静默退出，进度停在 96~98%、目标文件只有几十 KB。

**13. 进度、长度、完成与否都不能用内存计数冒充磁盘事实。** 完成判据是实际字节 + 校验；长度相等不代表内容正确（顺序写下网络收满 ≠ 已落盘）。

**14. 失败永不判死**（用户红线）：任何失败都要有后续路径（重试 / 续传 / 重开软件）。`ChunkStalledException` 之类不得升级成 Fatal。

**15. 五层解耦：`GeZi.DownloadEngine` 与 `GeZi.Providers` 零引用。** 代理开关之类需要引擎内自带静态配置、由上层写入，不许反向 using。

## 五、网盘协议

**16. `pan.quark.cn` 只能走固化的 OpenSSL 3.5.7 桥**（`src/GeZi.Core/lib/OpenSSL/*.dll`，P/Invoke 在 `Support/OpenSslTls.cs`）。SChannel / OpenSSL 3.0.x / BouncyCastle 全被 WAF 按 ClientHello 的 supported_groups 大小 RST。别再穷举 TLS 方案。

**17. 账号与分享是两件事**：`_activeKind`（当前登录账号）≠ `_panKind`（当前分享）。UC 走 `PanKind==2||3`（`UsesProvider`），**不能写成"不是夸克"** —— 写成后者会让 UC 用错客户端取链，CDN 直接 403。

**18. 免转存只对夸克 / UC 成立**（用户原话：linkswift 只有夸克和 uc 可以免转存）。阿里 / 迅雷内部就是转存→取链→删副本。

**19. 夸克 `share_fid_token` 必须与列目录时的 `stoken` 整组传递**，换一个 stoken 配旧 token → HTTP 403 / code 41020。

## 六、界面

**20. 布局三件套**：占剩余空间的行必须 `Height="*"`（`Auto` 行里放 `*` 子行会测量不收敛、CPU 飙满）；写了 `Grid.Row="N"` 就必须有 N+1 个 `RowDefinition`；`StackPanel` 不会填满父容器（要 `Stretch`）。

**21. `AppTextBox` 模板里 Padding 只交给 `PART_ContentHost` 的 TextBoxView。** 模板再绑一次 `Margin="{TemplateBinding Padding}"` 会让 Padding 算两遍，文字被裁。

**22. 绝不用 `DeferRefresh()` 包数据源增删**（只适合改 Filter/Sort/Group），也不要给 `ObservableCollection` 加"一次通知带多个 NewItems"的 AddRange —— `ListCollectionView` 会抛 `NotSupportedException`，且元素已进集合，兜底重插会变重复行。

## 七、协作规矩（用户的，违反会被中止会话）

**23. 全程中文、用人话汇报。**
**24. 改任何源码前先问用户**，哪怕一行注释或临时测试钩子。
**25. 区分「实测通过」与「未实测」**，没跑过的不能说成通过；每轮汇报必须有"未验证"段。
**26. 某个操作很绕/做起来很难时立刻停下来交给用户手动做**，不要自己空耗（信号：模拟点击点不中、只能靠坐标猜、交互链超过 3~4 步、反复抓拍失败）。
**27. 不擅自推送 GitHub**；只有用户明确说推才碰远端。改代码前先做本地 git 备份（tag + `git bundle`）。
**28. 源码 / 提交说明 / 发布说明 / Release body 一律不出现「AI」字眼。**
**29. 思考过程也必须用中文**（2026-11-19 用户新加的规则）。不只是汇报，连内部推理、计划、草稿都不要用英文；用户会看思考过程。

---

## 八、任务生命周期（2026-11-22 新增）

**30. 删除任务必须等引擎回报终态才移除任务行。**
用户原话：「只有到这个任务完全被终止的时候才会在任务栏将这个任务删除，让用户知道这时候才是真正删除了」。
`OnTaskDeleteLocal` 对**活任务**只置 `DeletePending` + `DeleteAndRemoveRequested` + `CancelJob()` + `Cancelling`，
**绝不能在同一个循环里 `RemoveTaskRow`** —— 那会造成「行没了但 `_batchRunning` 还是 true」，
点退出就弹「还有下载任务正在运行」，用户看着就是程序在胡说。
移除行只允许发生在两处：`OnJobUpdate` 收到终态（`Cancelled`/`Failed`/`Completed`）之后的 `FinishDelete`，
或 30 秒看门狗兜底。看门狗只放掉任务行，**不许把任务标成失败**（与第 14 条同一件事），
已下载部分与续传信息留在磁盘上，用户下次仍可见、仍可重试。
位置：`MainWindow.Tasks.cs` 的 `OnTaskDeleteLocal` / `FinishDelete` / `ScheduleDeleteWatchdog`。
配套：`RunOneAsync` 排队等并发槽时也要响应该任务的取消（`sem.WaitAsync` 与 `job.Cancel` 赛跑），
否则排在第 N 位的任务被删掉后，「正在删除…」要等前面全部跑完才消失。

**31. 换链 / 续传 / 下载请求只许用「任务自己的上下文」，不许用「当前浏览那一家」的凭证。**
用户切了网盘之后，旧任务必须凭 item 上记的 `PanKind`/`PwdId`/`Stoken` 知道「这条任务是哪家网盘的」，
否则会拿「正在浏览那一家」的 Cookie 去撞旧分享链接（轻则 404，重则下到别人的同名文件）。
但**账号指纹只许用来解释，绝不许用来判死**（见第 32 条）。
位置：`MainWindow.Download.cs` 的 `RefreshLinkAsync`，`MainWindow.Tasks.cs` 的 `LiveCookieFor`。

**32. 账号指纹不是账号身份：阿里/迅雷不参与校验，拿指纹拦续传算 bug。**
现场事故（2026-11-22 用户诊断包）：同一个迅雷账号，令牌登录写的是 `XunleiDeviceId`、网页登录写的是 `XunleiWebDeviceId` ——
设备号是**登录方式级**的，同一账号每重登一次指纹就变一次。当时 `CheckAccountMismatch` 判成「另一个账号」→ 续传被永久拒绝
（日志反复「跳过续传：用另一个迅雷云盘账号下载的」），而界面弹的是「这 1 个任务需要登录对应网盘才能续传」，
用户重登无数次都无效 —— 越登越续不上。
规矩：① `ComputeAccountTag` 对阿里/迅雷一律返回空串（=不校验；直链按 fid 取，换账号取链自然失败，不会下到别人的文件）；
② 指纹不一致只记一行日志当线索，**不许 `continue`、不许 `return null`**；
③ 失败提示必须说真实原因（缺登录态 / 取链失败 / 账号可能不同），**不许像原来那样一律写成「需要登录」**
（`SkippedResume.NeedLogin` 决定走哪句）。
位置：`MainWindow.Pending.cs` 的 `ComputeAccountTag` / `CheckAccountMismatch` / `SkippedResume` / `ResumePendingBatchAsync` 的汇总分支。

**33. 续传进度不许因为「元数据缺失」被丢弃 —— 没有证据就不能判它是另一个文件。**
ETag 探测不到、文件总长当时还没测出来，都是**常态**（CDN 不回 ETag、OpenSSL 桥、刚点下载就崩），
不是「换了文件」的证据。判「换了文件」只允许两种情况：总长两边都已知且不等，或 `总长|网盘|fid` 里的网盘/Fid 明确不同。
指纹比较一律走 `SourceKeyRule.Same`，不许再手写 `string.Equals` 整串比 —— `?|3|fid` 与 `8666546176|3|fid` 是同一个文件。
位置：`GeZi.DownloadEngine/Resume/SourceKeyRule.cs`、`DownloadService.LoadResumeAsync`。

**34. 失败原因必须落盘，不许只留在日志里。**
用户不会翻日志。任务失败时 `SyncPending` 必须把 `t.Error`（已翻成人话）写进 `PendingTask.ResumeHint`，
「未完成」窗口的行副文本与悬停提示都要显示它 + 下一步动作。
原来只有「失败」两个字，用户重开软件完全不知道上次为什么断 —— `ResumeHint` 字段注释早就写明了这件事，却一直没人写它。
写字段时记得**问一句：这个字段真的有人写、有人读吗**？设计齐全但没接上的字段比没有更糟（看着像已实现）。
位置：`MainWindow.Pending.cs` 的 `SyncPending` / `ShowPendingOnStartup`，`MainWindow.xaml.cs` 的 `PendingRow`。

**35. 「谁是同一个账号」只许有一份判据，而且必须从账号 id 算，不许从设备号算。**
实现只有 `GeZi.Core.Support.AccountIdentity`（`AccountIdFrom` / `DeviceIdFrom` / `Fingerprint`）。
取值顺序：账号 id（`aid:`，迅雷 sub / user_id）→ 夸克系 Cookie 字段（`pus:`/`uid:`/`ctk:`）→ 设备号（`dev:`）→ 整串（`raw:`）。
**设备号是登录方式级的**：令牌登录与网页登录各一套，网页登录还可能重发 —— 拿它当账号身份，用户每重登一次就多出一个"自己"，
续传也会被判成换了账号（2026-11-03 / 11-14 / 11-22 三次事故同源）。
**`raw:` 整串兜底最危险**：里面含两小时轮换的 access_token，等于每次续期都换个人。只在前面全部拿不到时才允许落到它。
历史上 `AccountStore.StableCookieFingerprint` 与 `MainWindow.Pending.ComputeAccountTag` 各写了一套，只改一份就复发 —— 新代码一律走 `AccountIdentity`。
位置：`src/GeZi.Core/Support/AccountIdentity.cs`，调用方 `AccountStore`（档案查重）、`ApplyProviderLoginAsync`（档案 key）。
**36. 接口能给的账号 id 优先于任何本地解析。**
阿里 `user_id`（`/v2/user/get`）、迅雷 `sub`（凭证串）都是真正的账号身份；昵称会重名会被改，设备号随登录方式变。
新代码要账号身份时：① 先问 provider 的 `AccountId`（接口给的）；② 再让 `AccountIdentity` 从凭证串解析；③ 都没有才落设备号。
**不许**再自己写 `ExtractDeviceId` 式的解析（历史上三份实现各自为政，改了 A 没改 B 就复发）。
位置：`GeZi.Core/Api/PanProvider.cs` 的 `AccountId`，`GeZi.Core/Support/AccountIdentity.cs`，`AccountStore.Save(..., accountId)`。
**比较前必须先判可比性**（`AccountIdentity.Comparable`）：只允许 `aid:`/`pus:`/`uid:`/`ctk:` 之间比较。
`dev:` 与 `raw:` 一律不可比 —— 前者随登录方式变，后者含轮换 token。
没有这道判据，新旧指纹格式一换，所有历史任务都会被标成「可能换过账号」（2026-11-22 差点这么干）。

**37. 凭证可以落盘，但必须加密；直链快照是兜底，不是替代取链。**
续传一律先取新链；取不到时才用 `PendingTask.LinkSnapshot`（`LinkSnapshot.Pack`，DPAPI 密文）里的存量直链与请求头接着下 ——
断网、维护、分享失效、账号被切这些情况原来一律 skip，等于把「已下 90%」判死（红线 14）。
**绝不允许**明文落盘 Cookie / 令牌：`SecretProtector.Protect` 失败就放弃快照，不许回退明文。
位置：`src/GeZi.Core/Support/LinkSnapshot.cs`、`MainWindow.Pending.cs` 的 `SyncPending` / `ResumePendingBatchAsync`。

**38. 资源标识（ETag / Last-Modified）变了，绝不能单独当作「换了文件」的证据。**
换链换 CDN 节点时 ETag 跟着变是**常态**，而每次换链引擎都会重建服务实例、重新探测、重读续传状态 ——
判据一错就是「每次换链都从头下」，用户看到的是进度倒退。
规则：标识只能**证明相同**；要证明「不同」必须靠本地源文件指纹（`总长|网盘|fid`，与网络无关）。
统一入口 `ResumeGuard.ValidatorUsable`，不许再手写 `hasNow && hasOld && !Equals` 这种东西（2026-11-04 与 11-22 各漏一次）。
位置：`src/GeZi.DownloadEngine/Resume/ResumeGuard.cs`、`DownloadService.LoadResumeAsync`。

**39. 换链要在分片级做，不许为了换一条链把整个服务实例重建。**
重建 = 速度统计归零 + 连接车道全灭 + 重扫续传表（几百毫秒空窗），用户看得见「又重来了」。
正路：`ChunkDownloader` 撞到 401/403/412 → `DownloadConfiguration.TryRefreshLinkAsync`（3 秒复用，512 路只取一次）→
`Request.Redirect` → 抛 `LinkRefreshedException` → `Download()` 零退避原地重试。
外层 `FusionDownloader` 的重建换链**只作兜底**（连续失败/取不到链时）。
位置：`Request.Redirect`、`LinkRefreshedException`、`DownloadConfiguration.TryRefreshLinkAsync`、`ChunkDownloader`。

**40. 日志三级：简单（`Log`）、详细（`LogDetail`）、诊断（`LogTrace`/`[诊]`）。**
诊断级**两个视图都不显示**，只进 GeZi.log 与诊断包：引擎的 `[调试]`/`[警告]`/`[h2]` 前缀、
`续传命中`、`收尾`、`连接租约` 一律归它 —— 用户点开「详细」看到满屏重试，就会以为程序一直在坏。
启动**不许**把 `[诊] ` 行回填进界面（历史上就是它让用户一开机就看到昨天几百条重试）。
日常级参与通用去重（45 秒窗口，结果性信息豁免）。
位置：`MainWindow.Log.cs` 的 `IsDiagnosticOnly` / `IsDuplicateCandidate` / `FlushLogs` / 恢复分支。

**41. 熔断只能「让这一片歇会儿」，绝不许把整个任务判死。**
迅雷/夸克按并发限流时，个别分片被持续回 503，而其余十几路照常下、总进度还在涨 ——
2026-11-22 之前的实现是「这一片连续 30 轮没下动 → 抛 `ChunkStalledException` → worker 取消全局 → 任务失败」，
用户一天内被这样打断九次（12:31~12:45），每次都得从 41% 重来。
规则：达阈值只调 `Chunk.MarkCooldown(StalledChunkCooldownSeconds)` 并**正常返回**，
worker 在 `finally` 里看到冷却就延迟放回队列，连接立刻让给别的分片；冷却结束自动重试，续传点不动。
`NoProgressRounds` 必须在设冷却时清零（否则带着 30 回来立刻再熔断）。502/503/504 走换链，但**要记一轮无进展**（有界）。
位置：`Chunk.MarkCooldown` / `IsCoolingDown`、`ChunkDownloader` 熔断分支、`DownloadService` worker `finally`。

**42. 总长未知的进度帧不许覆盖界面百分比。**
引擎 `DownloadProgress.Percent = Total > 0 ? Done*100/Total : 0`；
每次 service 重建（失败重试 / 降速自愈）头几帧拿不到总长，Percent 就是 0 ——
界面照抄就是「进度条归零、文本变 —」，3~10 秒后才跳回真实值（用户截图 41.6% → 0 → 42.4%）。
规则：`u.Progress.Total <= 0` 时只更新速度，不碰 `Percent` / `Done` / `Total`。
位置：`src/GeZi/MainWindow.Tasks.cs` 的进度更新分支。

**43. 日志框（Wrap TextBox）一次渲染不超过 800 行。**
`LogMaxLines = 2000` 是**内存**历史上限；真正塞进 `LogBox.Text` 的必须另行截断，
否则切「详细」时 2000 行一次折行要两秒（诊断包实测：简单 87 行 / 详细 1079 行，用户报「切详细卡两秒」）。
规则：按**过滤后的可见行**保留最近 `LogVisibleMaxLines = 800` 条，顶部注明省略条数指向 GeZi.log；
增量 `AppendText` 累积 200 条就整体重建一次，防止行数无限增长。
位置：`MainWindow.Log.cs` 的 `RebuildLogBox` / `FlushLogs`、`MainWindow.xaml.cs` 的两个常量。

**44. 换链不许中断本轮：只改「下一次请求用哪个地址」，不重建服务实例。**
`CancelAsync` + `new DownloadService` 的代价是四层的：连接池全灭（握手空窗）、速度计归零、
诊断快照读到活跃连接 0（车道全灰）、5 秒平滑重新爬 —— 用户看到的是十几秒断崖。
正路：取到新链后 `service.HotSwitchLink(url)`（内部 `Request.Redirect`），
在飞的连接用手里的旧链把分片下完，新连接自动走新链。
换链后必须重置本轮判定窗口（`roundStartTicks` / `peakBps` / `peakSmoothBps` / `lowStreak` / `lastEvalTicks`），
否则爬升期会被上一轮的峰值判据再判成掉速、变成连环换链。
取不到链才退回重建（`CancelAsync`）—— 兜底不能丢。
位置：`DownloadService.HotSwitchLink`、`FusionDownloader` 的降速自愈分支。

**45. 每家网盘的下拉档位必须用自己那份候选数组。**
迅雷多了 6 / 8 两档（`XunleiThreadPresets`），其余三家仍用 `ThreadPresets`。
弹窗里「初值定位 / 恢复默认 / 选中写盘」三处都要按 `PanKind` 取对应数组 ——
漏一处就会出现「下拉显示 8、实际写进去 16」这种静默错位（索引对不上，用户看不出）。
默认值不许跟着改：迅雷仍是 16，新档位只是放开可选范围。
位置：`MainWindow.xaml.cs` 的两个数组、`MainWindow.Settings.cs` 的 `presetsOf`。

**46. 去重摘要行不许上屏。**
「（同类 N 条已合并）」是去重机制的副产品，每 8 秒补一条，在 503 风暴里本身就成了刷屏源
（用户诊断包实测 1166 行里 319 行是它，占 27%）。它对看界面的人零价值，
而原始行本来就打了。一律走诊断级：只进 GeZi.log，简单和详细两个视图都不显示。
位置：`MainWindow.Download.cs` 的 `EnqueueLog`（按「（同类」前缀判 `summaryLine`）。

**47. 降速自愈按网盘分流：换链只对「多节点」的迅雷有意义。**
夸克一次取三条直链，日志里明写「分布在 1 个主机」—— 换链只换签名，服务端按主机限速；
UC 单 IP 总带宽 7~8 MB/s、阿里单 IP 2.5 MB/s 硬限，换链换不掉 IP。
这三家掉速时**不做换链**（会在界面上空转、还打断连接），只记一条 `[诊断] 降速观察` 进 GeZi.log。
阈值也必须按家分开：迅雷 16 路峰值实测 0.6~1.5 MB/s，用夸克的 5 MB/s 当线永远触发不了。
统一入口 `GeZi.Core.Support.PanHealPolicy`（`ActionFor` / `FloorBpsFor` / `ReasonFor`）。
位置：`src/GeZi.Core/Support/PanHealPolicy.cs`、`FusionDownloader` 的降速自愈分支。

**48. 热切换之后必须让活跃分片重连，而且不许清零峰值。**
两个坑都实测踩过（14:38 那轮）：
其一，`HotSwitchLink` 只改「下一次请求用哪个地址」，512 路在飞连接全挂旧链，
分片 1.45 MB、单连接 8.6 KB/s → 一片 170 秒，三分钟后新链才被用上 —— 必须调
`DownloadService.RequestReconnectUnfinished()` 让它们断流重连。
其二，触发自愈的前提是 `worthHealing = peakSmoothBps >= 掉速线`，
热切换后若把 `peakSmoothBps` 清零，新速度永远够不到线 → **再也不自愈**，卡在低速。
热切换不重建实例、速度是连续下降的，旧峰值仍然可比，所以只重置 `roundStartTicks` /
`lowStreak` / `lastEvalTicks`，不碰峰值。
位置：`FusionDownloader` 热切换成功分支、`DownloadService.RequestReconnectUnfinished`。

**49. 换链之后必须重建连接，否则等于没换；512 路要分批。**
热切换只改「下一次请求用哪个地址」，在飞的连接全挂旧地址 —— 实测分片 1.45 MB、
每路 9.2 KB/s 时，要 170 秒才有第一批新请求用上新链。而原来的「重建 service」
把 512 条连接全换新，速度确实回到 20 兆以上（用户实测对照）。
规则：换链成功 → 分片多的网盘分批重建（8 批 × 8 秒，全程至少七成在传）、
分片少的（迅雷 16 路）一次断完。**链池与取链频率的逻辑不许动**（用户明确要求）——
池轮换是有用的，缺的只是「换完之后连接跟上」。
位置：`PanHealPolicy.ShouldBatchReconnect`、`DownloadService.RequestReconnectBatch`、
`FusionDownloader` 热切换成功分支。

**50. 换链断连的事交给引擎，归零的事交给界面，两件不许混进一个策略里。**
引擎该做什么：换链之后**一次性**把所有未完成分片断流重连（512 条连接同时用新直链重建，
速度一次到位）——分批重建的窗口（8 批 × 8 秒 = 64 秒）比换链判定周期（16 秒）还长，
会变成「永远在重建」，实测速度只在 3.7~5.2 晃。
界面该做什么：`TaskItem.DisplaySpeed` 在下载中状态走「保持 + 衰减」（掉到幽灵值 1/3 以下
按每秒 ×0.7 落），`ActiveConnections` 掉到 0 时保留车道亮灯数最多 8 秒（比诊断 5 秒周期长）。
暂停/完成/失败一律立刻清零，不做任何保留。
判据门槛用**全局峰值** `globalPeakBps`（跨轮不清零）—— 用本轮峰值会在换链后自锁，
用全局峰值才能既判得出「该不该换」、又让 `healFutileStreak` 节流正常工作。
位置：`FusionDownloader` 热切换分支、`TaskItem.DisplaySpeed` / `ActiveConnections`。

**51. 直链池是「单向消费」：用完一批立刻取新的一批。**
实测否定过「带冷却的轮换」（2026-11-22 15:27~15:31）：七次换链全复用池内旧链，
「上一条均速」7.2 / 4.1 / 4.3 / 3.7 / 4.6 —— 一次都没过 5 MB/s 掉速线；
而同一天用新链时单次冲 16.11、新任务 28.10。**快的是新签发的链，不是「哪条链」**，
复用旧链即使全断重连也还是低配额。
规则：`List<string>` + cursor 一路往前，用完立刻调 `AlternateUrlsRefresher` 重新取三条
（一次取 N 条是为了摊薄接口调用，不是为了让池常驻）。别再引入「冷却复用」这套结构。
位置：`FusionDownloader` 的 `linkPool` / `ResolveNextLinkAsync`。

**52. 「一次性全断」必须真的断干净：重置重连额度 + 覆盖抢占切片。**
`RequestExternalReconnect` 打上的标记，在 `ReadStream` 里要过 `MaxSpeedReconnects` 这关 ——
额度用完的分片会把标记丢掉、连接继续挂旧链（日志里「第 2/3 次」一百多条）。
所以全断前先 `Chunk.ResetSpeedReconnects()`。
另外抢占切出来的后半段登记在 `_splitChunks`，不在 `Package.Chunks` 里，遍历时必须一起算上。
位置：`DownloadService.RequestReconnectUnfinished`。

**53. 下载前必须检查目标盘空间，不足要弹窗；算不出来就放行。**
原来整条链路没有任何一处看磁盘 —— 引擎有个 `ThrowIfNotEnoughSpace` 但从没被调用，
于是磁盘满了只能等下到一半写盘失败。现在入口在 `RunJobsCoreAsync` 开头调
`EnsureDiskSpaceForJobs(jobs)`：总大小（`job.Pending.Size`）对比 `DriveInfo.AvailableFreeSpace`，
不够就 `AppDialog.Show` 让用户选「仍然开始 / 取消」，取消要把刚加的任务行一并移除。
**兜底原则**：大小未知、盘查不到（UNC / 未就绪）、任何异常 —— 一律放行，检查本身绝不能挡住下载。
位置：`src/GeZi/MainWindow.Tasks.cs` 的 `EnsureDiskSpaceForJobs` / `FreeSpaceOn`。

**54. `Icons.xaml` 里的实心几何（`IconRefresh`）只能上 `Fill`，绝不能配 `Stroke`。**
一整套图标都是 Lucide 24×24 描边路径，菜单里统一 `Stroke` + `StrokeThickness=1.7` 渲染；
唯独 `IconRefresh` 是实心几何（`F1` 前缀 + 闭合环带 + 实心三角）。拿它配 `Stroke`
画出来是实心图形的一圈轮廓，箭头变成乱线（用户原话「重试图标太丑了」）。
需要描边场合（菜单图标、旋转 spinner）一律用 `IconRefreshStroke`（Lucide `refresh-cw`）。
新增图标时先看有没有 `F1` 前缀，有就说明它是填充几何。
位置：`src/GeZi/Resources/Icons.xaml`、`MainWindow.xaml` 的 `TaskRetryItem` / `PanStateBusySpin`。
