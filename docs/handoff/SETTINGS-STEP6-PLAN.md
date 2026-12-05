# `_settings` 直读点全清单与 Step 6 方案（LiveCredentials + Save 序列化副本）

> **性质**：只读分析，未改仓库任何文件、未 build、未做 git 写操作。
> **分析基线**：`C:\Users\dove\Desktop\测试\review\repo`，`main`，HEAD `3619ff4`（2026-12-05）；统计口径按 `0349535`→`3619ff4` 重扫：读/写数量不变（253+98），只有 `MainWindow.Pending.cs` 4 行平移；6a 复核按 `bee23f6`/`3619ff4` 的代码。
> **基线漂移说明**：开始分析时 HEAD 是 `69ddf37`，期间取链收敛 S2~S4b/S5（`dec24e1`/`39b12a5`/`0349535`/`baf2c15`/`65b009a`）、`bee23f6`（Step 6a）、`2cf3463`（续传拆分 Step 1）、`3619ff4`（台账回填）被提交进 main；`MainWindow.Download.cs` / `MainWindow.Pending.cs` 行号发生平移；本表已按 `3619ff4` 重扫。`MainWindow.Account.cs`、`MainWindow.Settings.cs` 自 `69ddf37` 起未变；`Settings.cs` 只在 `bee23f6` 改了 `SaveCore`/`CloneForSave`，20 个 DTO 属性的行号未变。扫描时 `MainWindow.Pending.cs` 还有一处未提交改动（续传拆分后续），若后续继续提交，Download/Pending 的少数行号会再漂移；以本文的函数名锚点 + 附录 A 的重扫脚本为准。

---

## 0.0 重要：分析期间仓库已变化（2026-12-05 追加，必读）

本文开始时的前提是「Save 会临时改共享对象、Step 6 两步都待做」。分析结束前，仓库 HEAD 从 `69ddf37` 走到 `3619ff4`：

- `bee23f6` `fix(state): SettingsStore.Save 改用序列化副本，不再临时改调用方对象（Step 6a）`：**原 4 步方案的 Step 1（Save 副本）已经落地**。
- `3619ff4` 台账：**Step 6b（凭证/身份拆 `LiveCredentials`）判定不做**，理由写在 LEDGER 第 260 行与提交说明里。

因此本文的定位要改成三句话：

1. **第 1~3 节的全量清单仍然有效**：按 `3619ff4` 重扫，仍是 253 个 `_settings.` 直读 + 14 个 Policy 别名读 + 98 个写点；20 个凭证/身份字段的 62 写/176 读不变。
2. **第 6 节不再只是方案，而是对 `bee23f6` 的复核**：6a 的方向对，但代码里有 **2 个必须补的口子**（异常逃逸、XML 往返克隆的额外风险/成本），建议先做一个很小的 `6a.1`。
3. **第 4~5、7 节的 LiveCredentials 设计保留**，作为「6b 若重新拍板」的完整方案；如果维持「不做」，至少要知道残余风险是什么（多字段读仍可能看到半更新），见 0.2。

> **术语**：第 4~6 节里若出现 Step 2/3/4，指的是原 4 步方案的「加 LiveCredentials / 改写点 / 改读点」，对应现在的 **6b-1 / 6b-2 / 6b-3**；Step 1（Save 副本）已由 6a 完成。`Step 6` 是任务名，不是编号。

### 0.1 对 Step 6a 的复核（`bee23f6`）

**做对了什么**

| 点 | 证据 |
|---|---|
| 不再改调用方对象 | `Settings.cs:815` 生成 `onDisk` 副本；816-824 只改副本；856 结束，没有 `finally` 还原 |
| 密文只在副本上 | `Settings.cs:816-824` 的 9 个 `Protect` 全部写 `onDisk` |
| `ClipboardAutoParseSet` 只置副本 | `Settings.cs:827` |
| 序列化的是副本 | `Settings.cs:836` `Ser.Serialize(fs, onDisk)` |
| 消掉「Save 期间读到密文」 | 活对象 `s` 的 9 个字段在 Save 前后都是明文 |
| 消掉「finally 覆盖并发新凭证」 | 没有 `finally`，不会把 `s` 写回旧值 |

**还差什么**

| # | 问题 | 证据 | 严重度 | 建议 |
|---:|---|---|---|---|
| A | **异常从 `Save` 逃逸**：`CloneForSave` 和 9 个 `Protect` 在 `try` 之外 | `Settings.cs:815-827` 在 `try`（`:830`）之外；`SecretProtector.Protect` 失败会抛 `SecretProtectionException`（`SecretProtector.cs:279-284`）；`Ser.Serialize(ms, s)` 遇到非法 XML 字符/集合修改也会抛。旧实现在 `try` 内（旧 `:823-831`，catch `:846-855`）会记 `LastError` + Detail；**现在会把异常抛给调用方**。`MainWindow.Tray.cs:110` 的注释「Save 内部整段 try/catch，失败只写 LastError、从不外抛」已经不成立。 | **高** | 把 `Settings.cs:815-827` 整体移进 `try`（`tmpPath` 可以留在外面，或一起移进去），保证任何异常都走 `LastError` + `[state] 设置保存失败` + 删 tmp。 |
| B | **`CloneForSave` 用 XmlSerializer 往返**：每次 Save 把**明文凭证**序列化进 `MemoryStream` 再反序列化 | `Settings.cs:865-873`。功能上能工作，但：① 多一份临时明文 XML 副本；② 非法 XML 字符/集合并发修改会抛异常（叠加 A）；③ 比 `MemberwiseClone` 慢；④ 提交说明说「手写 60 个字段」才用 XML，但 `MemberwiseClone` 不是手写 60 个字段。 | 中 | 在 `AppSettings` 加 `internal AppSettings CloneForSave() { var c=(AppSettings)MemberwiseClone(); c.PartsDirsKnown = PartsDirsKnown == null ? null : new List<string>(PartsDirsKnown); return c; }`，`SettingsStore` 改调它。字段全带、null/`double` 原样、无 XML 异常、无临时明文 XML。 |
| C | **没有等价性断言** | `bee23f6` 只改了 `Settings.cs`，没有测试；`GeZi.SelfTest` 不引用 WPF 的 `GeZi`（`Program.cs:3369` 已写明），所以 build + SelfTest 覆盖不到 `SettingsStore.Save`。 | 中 | 加 `#if DEBUG SettingsStore.VerifySerializationCopy()`（见 6.6），启动跑一次；或在 `Save` 内做 9+1 字段的前后断言。 |
| D | **Save 的「快照」仍可能跨字段撕裂**：XML 序列化逐字段读 `s`，另一个线程在写 `s` | `Settings.cs:869` `Ser.Serialize(ms, s)` 读的是活对象；`_cachedCookieChangedHandler` 在后台写 `s.Cookie`（`Account.cs:1768/1770`），登录流程在 UI 线程逐个写 7 个身份字段。6a 消除了「Save 改 s」，但没有消除「Save 读 s 时看到半更新」。 | 低-中 | 这是 6b 的唯一剩余价值；若维持 6b 不做，见 0.2 的「6b-lite」。 |
| E | **每次 Save 多一次完整序列化** | `Settings.cs:869` + `:836`，55 个字段 + `PartsDirsKnown` 列表各一次。 | 低 | 改 `MemberwiseClone` 后消失。 |

**结论**：6a 的方向正确，两个真实风险（读到密文、finally 覆盖并发写）确实消掉了；但 **A 是回归**（旧实现不会外抛，新实现会），**B 是可选但明显更稳的改法**，**C 是验收缺口**。建议先做 `6a.1`：A + B + C，三个都很小，不动 6b 的 200+ 读点。

### 0.2 对「6b 判定不做」的看法

台账的理由是「200+ 直读点拆成两份状态 + 每次写入重建，同步漏一处就是两份凭证打架」——**这个担心是对的**，但它描述的是「拆到一半 / 长期镜像」的失败模式，不是「按本文 4 步、最后用编译期封死」的失败模式。本文的 Step 2~4 就是为这个担心设计的：

- Step 2 先加不可变 `LiveCredentials` + `CredentialStore`，不接线；
- Step 3 只改写点，用临时镜像保证旧读点仍新鲜，Debug 断言 + audit 脚本抓漏；
- Step 4 一次性改读点、删镜像、把 20 个 DTO 属性改名 `...OnDisk`，**漏一个读点就编译失败**，不会带病上线。

如果维持「不做」，6a 之后的残余风险是：

| 残余风险 | 例子 | 后果 | 严重度 |
|---|---|---|---|
| 多字段读看到半更新 | `CreateProviderFor`（`Account.cs:210-226`）一次读 10 个凭证；登录成功一次写 7 个身份字段（`Account.cs:1894-1916`） | 某一次请求拿到「新 Cookie + 旧 XunleiPanToken」→ 401/重试；界面短暂显示旧昵称 | 低-中，瞬态 |
| Save 文件跨字段撕裂 | Save 的 XML 序列化读 `s` 时，另一个线程正在写 | 重启后可能拿到一组「新 refresh_token + 旧 access_token」；代码优先 refresh_token，通常能自愈 | 低 |
| 写入组之间没有原子性 | `PersistProviderToken` 先写 RT 再清 AT（`Account.cs:99-100`） | 中间被读/被 Save 可能看到两者并存 | 低 |

**如果不想做完整 6b，但又想消掉「多字段半更新」**，可以做一个 **6b-lite**：不加 LiveCredentials，只加一把 `_credentialGate` 锁：

- 12 个写事务（3.2）在锁内一次改完；
- 6 类多字段读函数（4.2 第 8 条）在锁内一次读完；
- 单字段读写不进锁（它们本身原子）。
- 成本：改 12 + 6 处，远小于 62 + 176；代价是锁竞争和「新读点忘了进锁」的风险，需要 audit 脚本。

这个 6b-lite 不是本文的主方案，但如果 6b 确定不做，它比「什么都不做」更接近 6b 的收益。


---

## 〇、一页结论

| 问题 | 结论 |
|---|---|
| 到底多少字段？ | `AppSettings` 共 **55** 个属性；`_settings.` 直接读 **45** 个字段，加上 `MainWindow.Policy.cs` 里 `var s = _settings;` 的 **1** 个别名字段 `PartsRoot`，正好 **46** 个，与台账的「46 个被真正读」完全对上。 |
| 到底多少读点？ | `_settings.` 直读 **253** 个（238 个不同 file:line，15 行一行两次）；加 Policy 别名读 **14** 个，正好 **267**，与台账「267 读」完全对上。 |
| 到底多少写点？ | **98** 个 `_settings.X = …`，与台账「98 写」完全一致。 |
| 12 凭证 + 8 身份对不对？ | **字段名一个不差，确实是 12+8=20 个**。但语义要更正：12 个里只有 **9 个是 DPAPI 密文**（8 个令牌/Cookie + 阿里设备私钥），另外 **3 个设备号是明文**；8 个身份里 `LastBrowsePanKind` **不是登录身份**，是「上次浏览哪家」的浏览记忆。如果 6b 重新拍板，仍按 20 个搬迁；当前 6b 不做，凭证仍留在 `_settings`。 |
| 最关键的风险 | **两份状态互相覆盖**。现有代码至少有 5 份副本：`_settings` DTO、UI 输入框、`_client`/`_ownProvider`、`AccountStore` 档案、provider 缓存。只做「再建一个 LiveCredentials」必然变成第 6 份。必须先定单向数据流 + 唯一发布者 + 编译期封死旧入口。 |
| 6a 之前的 Save 真 bug（已修） | 不只是「改坏了会把 Cookie 留成密文」：旧 `SaveCore` 在 UI 线程把共享 `_settings` 的 9 个字段临时改成密文（旧 `Settings.cs:823-831`），后台线程（`_cachedCookieChangedHandler`，`Account.cs:1744`）在窗口期内读 `_settings.Cookie` 会拿到 `enc:v1:…`；更糟的是后台线程此时写入的新 Cookie 会被 `finally`（旧 `Settings.cs:863-871`）用旧值覆盖 —— **真丢更新**，`IoLock` 管不到这次写入。`bee23f6` 已消除这两个风险；但 6a 自己有一个异常逃逸回归，见 0.1-A。 |
| 推荐提交顺序 | 原 4 步：① Save 改序列化副本 —— **已由 `bee23f6` 完成**，但需 `6a.1` 补异常逃逸/克隆方式/等价断言（见 0.1）；② 新增 `LiveCredentials`/`CredentialStore`（未接线，带断言）；③ 62 个写点全部走 store + 临时镜像；④ 176 个凭证/身份读点改快照 + 删镜像 + 重命名 DTO 属性封死旧入口。按当前台账 **6b 判定不做**，②③④ 保留作为复核方案；若维持不做，只做 `6a.1`（+ 可选 `6b-lite`）。 |

**统计总表**

| 类别 | 字段数 | 读 | 写 | 合计 |
|---|---:|---:|---:|---:|
| 凭证 | 12 | 142 | 44 | 186 |
| 身份 | 8 | 34 | 18 | 52 |
| 策略 | 12 | 33 | 15 | 48 |
| 路径 | 3 | 23 | 6 | 29 |
| 其它 | 10 | 21 | 15 | 36 |
| **合计** | **45** | **253** | **98** | **351** |

> 策略 12 个：`ConcurrentTasks`、`SpeedTier`、`ThreadsQuark/Uc/Aliyun/Xunlei`、`HddMaxConcurrency`、`MaxTotalSpeedKb`、`StrictVerify`、`AutoClean`、`AltLinks`、`UseH2`。
> 路径 3 个：`OutDir`、`OutDirFallbackFrom`、`PartsDirsKnown`（`PartsDirsKnown` 同时进 `DownloadPolicy`）。
> 另：`PartsRoot` 只有 Policy 别名读，没有 `_settings.` 直读，所以不在上表 45 个里。

---

## 一、统计口径与命令

### 1.1 四组数字

命令（repo 根执行，bash）：

```bash
# 1) 只匹配 _settings. 的行数
grep -rn --include='*.cs' '_settings\.' src tests | wc -l
# 2) 含 _settings?. 的行数
grep -rn --include='*.cs' -E '_settings\s*(\?\.|\.)' src tests | wc -l
# 3) token 数（含注释/字符串）
grep -rho --include='*.cs' -E '_settings[[:space:]]*(\?\.|\.)[[:space:]]*[A-Za-z_][A-Za-z0-9_]*' src tests | wc -l
# 4) 代码 token（去注释/字符串；附录 A 的扫描器）
python %USERPROFILE%\.capy\work\scan_settings2.py . out.json
```

| 口径 | 结果 |
|---|---:|
| 只匹配 `_settings.` 的行数 | **357** 行 |
| 含 `_settings?.` 的行数 | **360** 行 |
| token 数（含注释/字符串） | **381** 个 |
| 代码 token（去注释/字符串） | **351** 个 = **253 读 + 98 写**，45 个字段，330 个不同 file:line |

**为什么台账是 365、本文是 351？** 差额正好 14，来源是 `MainWindow.Policy.cs:97` 的 `var s = _settings;` 之后 `s.X` 的 14 个别名读：

- `MainWindow.Policy.cs:108-121`：`ConcurrentTasks`、`SpeedTier`、`ThreadsQuark`、`ThreadsUc`、`ThreadsAliyun`、`ThreadsXunlei`、`HddMaxConcurrency`、`MaxTotalSpeedKb`、`AltLinks`、`StrictVerify`、`AutoClean`、`OutDir`、`PartsRoot`、`PartsDirsKnown` = 14 个。
- **253 + 14 = 267 读**；**267 + 98 = 365**；**45 直读字段 + `PartsRoot` = 46 字段**。三项全部对上，说明台账数字不是错的，只是口径把 Policy 别名读也算进去了。

**本文后续口径**：第 2 节读点清单 = 253 个 `_settings.` 直读（按字段列出每个 file:line）；2.6 单独列 14 个别名读点。合计 267。写点清单 = 98 个 `_settings.X = …`，逐个列出。

### 1.2 扫描器做了什么

`scan_settings2.py` 是一个逐字符状态机：识别 `//`、`/* */`、普通字符串、`@"..."`、`$"..."`、字符字面量，只把「代码区」里的 `_settings` 计入。它比裸 `grep` 少 30 个（381 → 351），少掉的都是注释和字符串里的举例；同时比第一版扫描器多 22 个，因为第一版遇到字符串就截断整行，漏掉了 `Log("…" + _settings.Who …)` 这类字符串之后的真实读点。**最终采用 351。**

---

## 二、全量读取点（253 个直读 + 14 个别名 = 267）

> 说明：一行里有两个 `_settings.X` 的，表里仍写一个行号（如 `Tasks.cs:2091` 两个 `UcCookie`），但字段计数按 2 算；`×2` 不额外标，读点数量以字段后的数字为准。

### 凭证（142 个读点）

- **Cookie**（22 读）：`MainWindow.Account.cs:212,448`；`MainWindow.Browse.cs:419,920`；`MainWindow.Download.cs:2018`；`MainWindow.History.cs:449`；`MainWindow.Misc.cs:621-622`；`MainWindow.Pending.cs:1297,1302,1347-1348,1452,1511-1512,2596`；`MainWindow.Tasks.cs:1744,2032,2092,2146,2439`；`MainWindow.xaml.cs:1199`。用途：构造 `PanCredential`/夸克客户端、判断“已登录”、启动选凭证、分享解析、续传/历史探活、账号缓存兜底比较、诊断包。
- **UcCookie**（23 读）：`MainWindow.Account.cs:213,453`；`MainWindow.Browse.cs:418,913`；`MainWindow.Download.cs:2017`；`MainWindow.History.cs:454`；`MainWindow.Pending.cs:1345-1346,1452,1509-1510,1513-1514,2596`；`MainWindow.Settings.cs:415`；`MainWindow.Tasks.cs:1731,2021,2091,2091,2139,2439,2518`；`MainWindow.xaml.cs:1176`。用途：构造 UC 分支客户端/凭证包、判断“已登录”、启动选凭证、分享解析、续传探活、设置页回填。
- **AliyunRefreshToken**（18 读）：`MainWindow.Account.cs:97,214,458`；`MainWindow.AliyunRenew.cs:108`；`MainWindow.Browse.cs:915-916`；`MainWindow.History.cs:460`；`MainWindow.Settings.cs:418-419`；`MainWindow.Tasks.cs:1734-1735,2024-2025,2141,2520-2521`；`MainWindow.xaml.cs:1179-1180`。用途：构造阿里客户端凭证包、判断“已登录”、启动选 `rt:`、续期入参、设置页回填、账号指纹。
- **AliyunAccessToken**（15 读）：`MainWindow.Account.cs:108,217,459`；`MainWindow.AliyunRenew.cs:109`；`MainWindow.Browse.cs:917`；`MainWindow.History.cs:459`；`MainWindow.Settings.cs:420-421`；`MainWindow.Tasks.cs:1736-1737,2026,2142,2521`；`MainWindow.xaml.cs:1181-1182`。用途：构造阿里客户端凭证包、短期令牌兜底、启动选 `at:`、设置页回填、账号指纹。
- **XunleiPanToken**（12 读）：`MainWindow.Account.cs:122,220,466`；`MainWindow.Browse.cs:919`；`MainWindow.History.cs:470`；`MainWindow.Settings.cs:423`；`MainWindow.Tasks.cs:1741,2028,2144,2522`；`MainWindow.xaml.cs:1191-1192`。用途：构造迅雷客户端、判断“已登录”、启动选凭证、续期/探活、设置页回填、账号指纹。
- **XunleiRefreshToken**（8 读）：`MainWindow.Account.cs:2157,2168,2170`；`MainWindow.XunleiRenew.cs:81,135,137`；`MainWindow.xaml.cs:1195-1196`。用途：账号登录轨续期入参、判断“是否还有可续期凭证”、启动选 `xlrt:`。
- **XunleiWebRefreshToken**（9 读）：`MainWindow.Account.cs:2107,2158,2186,2189`；`MainWindow.XunleiRenew.cs:82,153,156`；`MainWindow.xaml.cs:1193-1194`。用途：网页登录轨续期入参、判断“是否还有可续期凭证”、启动选 `xlrt:`。
- **XunleiCaptchaToken**（5 读）：`MainWindow.Account.cs:221,2075,2218`；`MainWindow.History.cs:473`；`MainWindow.XunleiRenew.cs:184`。用途：构造 `XunleiClient` 时附带（自动申请失败时的历史兜底）。
- **AliyunDevicePrivateKey**（7 读）：`MainWindow.Account.cs:219,2144,2146`；`MainWindow.ExportCookie.cs:372-373`；`MainWindow.History.cs:464,466`。用途：构造 `AliyunClient` 设备会话、导出 Cookie、登出清理。
- **AliyunDeviceId**（7 读）：`MainWindow.Account.cs:218,2144,2146`；`MainWindow.ExportCookie.cs:370-371`；`MainWindow.History.cs:464,466`。用途：构造 `AliyunClient` 设备会话、导出 Cookie、登出清理。
- **XunleiDeviceId**（6 读）：`MainWindow.Account.cs:225,2074,2164`；`MainWindow.History.cs:474`；`MainWindow.XunleiRenew.cs:131,182`。用途：构造 `XunleiLoginService`/`XunleiClient`、账号登录设备号、启动选设备号。
- **XunleiWebDeviceId**（10 读）：`MainWindow.Account.cs:223-224,2072-2073,2113,2189`；`MainWindow.XunleiRenew.cs:156,180-181`；`MainWindow.xaml.cs:983`。用途：网页登录设备号、`RefreshWebAsync` 入参、启动回写设备号。

### 身份（34 个读点）

- **Who**（16 读）：`MainWindow.Account.cs:1796,2358,2399,2406-2407,2417,2423,2431-2432,2532`；`MainWindow.Log.cs:843`；`MainWindow.Misc.cs:626-627,631`；`MainWindow.xaml.cs:1218,1218`。用途：账号名/档案 key/界面显示/昵称头像缓存命中/诊断包。
- **AvatarUrl**（3 读）：`MainWindow.Misc.cs:625,629,631`。用途：头像缓存命中与回填。
- **WhoAccountKey**（1 读）：`MainWindow.Misc.cs:620`。用途：昵称头像缓存的账号归属判据。
- **CurrentAccountKey**（3 读）：`MainWindow.Account.cs:773,1788,1791`。用途：当前档案 key、账号列表高亮、Cookie 续期写档案的归属兜底。
- **ActivePanKind**（4 读）：`MainWindow.Account.cs:1787`；`MainWindow.xaml.cs:1156-1158`。用途：启动选“上次登录身份”、Cookie 续期判断登录身份是否这家。
- **LastBrowsePanKind**（3 读）：`MainWindow.Account.cs:1696`；`MainWindow.xaml.cs:1154-1155`。用途：启动选“最后浏览那家”（浏览记忆，不是登录身份）。
- **AliyunUserId**（2 读）：`MainWindow.Account.cs:2388`；`MainWindow.Pending.cs:2619`。用途：续传账号指纹（`aid:`）。
- **XunleiWebSub**（2 读）：`MainWindow.Account.cs:2390`；`MainWindow.Pending.cs:2620`。用途：续传账号指纹（`aid:`）/档案账号 id。

### 策略（33 个读点）

- **ConcurrentTasks**（7 读）：`MainWindow.Download.cs:994,1378`；`MainWindow.Log.cs:815`；`MainWindow.Misc.cs:523`；`MainWindow.Settings.cs:384`；`MainWindow.SettingsGuard.cs:121`；`MainWindow.xaml.cs:1035`。用途：调度器创建、线程分配、设置页回填/回滚、诊断包。
- **SpeedTier**（6 读）：`MainWindow.Settings.cs:520,524,686,688,724,766`。用途：设置页档位预设、切换时夹 per-pan 上限。
- **ThreadsQuark**（1 读）：`MainWindow.Settings.cs:698`。用途：设置页切换档位时夹上限（读回写值）。
- **ThreadsUc**（1 读）：`MainWindow.Settings.cs:699`。用途：设置页切换档位时夹上限（读回写值）。
- **ThreadsAliyun**（1 读）：`MainWindow.Settings.cs:700`。用途：设置页切换档位时夹上限（读回写值）。
- **ThreadsXunlei**（1 读）：`MainWindow.Settings.cs:701`。用途：设置页切换档位时夹上限（读回写值）。
- **HddMaxConcurrency**（4 读）：`MainWindow.Log.cs:827`；`MainWindow.Misc.cs:565`；`MainWindow.Settings.cs:381`；`MainWindow.SettingsGuard.cs:128`。用途：调度器机械盘上限、设置页回填/回滚、诊断包。
- **MaxTotalSpeedKb**（3 读）：`MainWindow.Log.cs:820,820`；`MainWindow.Settings.cs:813`。用途：设置页回填、诊断包显示。
- **StrictVerify**（1 读）：`MainWindow.Settings.cs:393`。用途：设置页回填。
- **AutoClean**（5 读）：`MainWindow.Browse.cs:1602`；`MainWindow.Cleanup.cs:206`；`MainWindow.Log.cs:840`；`MainWindow.Settings.cs:391`；`MainWindow.SettingsGuard.cs:136`。用途：转存清理判据、设置页回填/回滚、诊断包。
- **AltLinks**（2 读）：`MainWindow.Download.cs:2168,2175`。用途：多直链取链条数（仍有直读）与日志。
- **UseH2**（1 读）：`MainWindow.xaml.cs:930`。用途：启动时设置 H2 默认通道。

### 路径（23 个读点）

- **OutDir**（16 读）：`MainWindow.Advisor.cs:74`；`MainWindow.Browse.cs:2084,2115`；`MainWindow.Download.cs:1074`；`MainWindow.Log.cs:828,935`；`MainWindow.Settings.cs:388,390,852,973,976`；`MainWindow.SettingsGuard.cs:140`；`MainWindow.xaml.cs:1009,1024,1027-1028`。用途：下载目录（路径/策略/UI/诊断包/目录选择框）。
- **OutDirFallbackFrom**（4 读）：`MainWindow.xaml.cs:996-997,999-1000`。用途：启动时“原目录恢复可写”兜底。
- **PartsDirsKnown**（3 读）：`MainWindow.Log.cs:837,837-838`。用途：诊断包显示分片历史目录。

### 其它（21 个读点）

- **UseSystemProxy**（4 读）：`MainWindow.Log.cs:841`；`MainWindow.Settings.cs:405,450`；`MainWindow.SettingsGuard.cs:132`。用途：启动时网络选项、设置页回填/回滚、诊断包。
- **OnCloseButton**（2 读）：`MainWindow.Settings.cs:400`；`MainWindow.Tray.cs:82`。用途：关闭按钮行为、设置页回填。
- **ClipboardAutoParse**（3 读）：`MainWindow.Clipboard.cs:133,209`；`MainWindow.Settings.cs:403`。用途：剪贴板监听开关、设置页回填。
- **Theme**（2 读）：`MainWindow.Log.cs:842`；`MainWindow.Theme.cs:198`。用途：主题应用、设置页单选同步、诊断包。
- **MiniLeft**（1 读）：`MainWindow.Tray.cs:276`。用途：小窗位置恢复。
- **MiniTop**（1 读）：`MainWindow.Tray.cs:277`。用途：小窗位置恢复。
- **MiniPosSet**（1 读）：`MainWindow.Tray.cs:273`。用途：小窗位置是否已保存。
- **AliyunRenewFailedTicks**（1 读）：`MainWindow.AliyunRenew.cs:120`。用途：阿里自动续期跨重启冷却。
- **XunleiRenewFailedTicks**（1 读）：`MainWindow.XunleiRenew.cs:92`。用途：迅雷自动续期跨重启冷却。
- **XunleiRefreshFailStreak**（5 读）：`MainWindow.Account.cs:2159,2206,2238,2240,2267`。用途：迅雷刷新令牌连续被拒计数（与 refresh_token 同判据）。



### 2.6 别名/间接读点（14 个，不计入 253）

| 位置 | 读的字段 | 用途 | 备注 |
|---|---|---|---|
| `MainWindow.Policy.cs:108` | `ConcurrentTasks` | 构造 `DownloadPolicy` | `var s = _settings;` 别名 |
| `MainWindow.Policy.cs:109` | `SpeedTier` | 同上 | 同上 |
| `MainWindow.Policy.cs:110` | `ThreadsQuark` | 同上 | 同上 |
| `MainWindow.Policy.cs:111` | `ThreadsUc` | 同上 | 同上 |
| `MainWindow.Policy.cs:112` | `ThreadsAliyun` | 同上 | 同上 |
| `MainWindow.Policy.cs:113` | `ThreadsXunlei` | 同上 | 同上 |
| `MainWindow.Policy.cs:114` | `HddMaxConcurrency` | 同上 | 同上 |
| `MainWindow.Policy.cs:115` | `MaxTotalSpeedKb` | 同上 | 同上 |
| `MainWindow.Policy.cs:116` | `AltLinks` | 同上 | 同上 |
| `MainWindow.Policy.cs:117` | `StrictVerify` | 同上 | 同上 |
| `MainWindow.Policy.cs:118` | `AutoClean` | 同上 | 同上 |
| `MainWindow.Policy.cs:119` | `OutDir` | 同上 | 同上 |
| `MainWindow.Policy.cs:120` | `PartsRoot` | 同上 | **只有这里有读** |
| `MainWindow.Policy.cs:121` | `PartsDirsKnown` | 同上 | 同上 |

**另外两处不计入 267 的间接访问**（它们通过 `AppSettings` 的另一个引用读写，不经过 `_settings`）：

| 位置 | 字段 | 用途 |
|---|---|---|
| `App.xaml.cs:255` | `Theme` | 启动主题初始化（`bootSettings`，读完整份配置但只取两个字段） |
| `App.xaml.cs:258` | `UseSystemProxy` | 启动网络选项 |
| `UpdateService.cs:135,142,151,163,164,176,221,224` | `UpdateLastCheckTicks` / `UpdateLatestVersion` / `UpdateIgnoredVersion` 读写 | 更新检查状态；`Settings` 静态引用与 `_settings` 是同一个对象（`xaml.cs:1046`） |

### 2.7 45 个直读字段总表

| 字段 | 类 | 读 | 写 | 在 `DownloadPolicy`？ | Step 6 搬？ |
|---|---|---:|---:|---|---|
| Cookie | 凭证 | 22 | 3 | — | 是 |
| UcCookie | 凭证 | 23 | 4 | — | 是 |
| AliyunRefreshToken | 凭证 | 18 | 6 | — | 是 |
| AliyunAccessToken | 凭证 | 15 | 7 | — | 是 |
| XunleiPanToken | 凭证 | 12 | 6 | — | 是 |
| XunleiRefreshToken | 凭证 | 8 | 3 | — | 是 |
| XunleiWebRefreshToken | 凭证 | 9 | 5 | — | 是 |
| XunleiCaptchaToken | 凭证 | 5 | 1 | — | 是 |
| AliyunDevicePrivateKey | 凭证 | 7 | 2 | — | 是 |
| AliyunDeviceId | 凭证 | 7 | 2 | — | 是 |
| XunleiDeviceId | 凭证 | 6 | 3 | — | 是 |
| XunleiWebDeviceId | 凭证 | 10 | 2 | — | 是 |
| Who | 身份 | 16 | 3 | — | 是 |
| AvatarUrl | 身份 | 3 | 3 | — | 是 |
| WhoAccountKey | 身份 | 1 | 1 | — | 是 |
| CurrentAccountKey | 身份 | 3 | 3 | — | 是 |
| ActivePanKind | 身份 | 4 | 2 | — | 是 |
| LastBrowsePanKind | 身份 | 3 | 3 | — | 是 |
| AliyunUserId | 身份 | 2 | 1 | — | 是 |
| XunleiWebSub | 身份 | 2 | 2 | — | 是 |
| ConcurrentTasks | 策略 | 7 | 1 | 是 | 否 |
| SpeedTier | 策略 | 6 | 1 | 是 | 否 |
| ThreadsQuark | 策略 | 1 | 2 | 是 | 否 |
| ThreadsUc | 策略 | 1 | 2 | 是 | 否 |
| ThreadsAliyun | 策略 | 1 | 2 | 是 | 否 |
| ThreadsXunlei | 策略 | 1 | 2 | 是 | 否 |
| HddMaxConcurrency | 策略 | 4 | 1 | 是 | 否 |
| MaxTotalSpeedKb | 策略 | 3 | 2 | 是 | 否 |
| StrictVerify | 策略 | 1 | 1 | 是 | 否 |
| AutoClean | 策略 | 5 | 1 | 是 | 否 |
| AltLinks | 策略 | 2 | 0 | 是 | 否 |
| UseH2 | 策略 | 1 | 0 | — | 否 |
| OutDir | 路径 | 16 | 4 | 是 | 否 |
| OutDirFallbackFrom | 路径 | 4 | 2 | — | 否 |
| PartsDirsKnown | 路径 | 3 | 0 | 是 | 否 |
| UseSystemProxy | 其它 | 4 | 1 | — | 否 |
| OnCloseButton | 其它 | 2 | 2 | — | 否 |
| ClipboardAutoParse | 其它 | 3 | 1 | — | 否 |
| Theme | 其它 | 2 | 1 | — | 否 |
| MiniLeft | 其它 | 1 | 1 | — | 否 |
| MiniTop | 其它 | 1 | 1 | — | 否 |
| MiniPosSet | 其它 | 1 | 1 | — | 否 |
| AliyunRenewFailedTicks | 其它 | 1 | 2 | — | 否 |
| XunleiRenewFailedTicks | 其它 | 1 | 2 | — | 否 |
| XunleiRefreshFailStreak | 其它 | 5 | 3 | — | **待拍板**（建议第 21 个） |
| **合计** | | **253** | **98** | | **20 + 1 候选** |

**55 个属性里没被 `_settings.` 读的 10 个**：`Threads`（已废弃、无真实读点）、`PendingReminderMuted`、`PendingMutedSignature`、`StorageMode`、`StorageModeExplicit`、`ClipboardAutoParseSet`（只在 `LoadCore` 读）、`PartsRoot`（只有 Policy 别名读）、`UpdateLastCheckTicks` / `UpdateLatestVersion` / `UpdateIgnoredVersion`（通过 `UpdateService.Settings` 读，见 2.6）。

---

## 三、全量写入点（98 个）

### 3.1 20 个 Step 6 字段：62 个写点

事务码：`PT`=`PersistProviderToken`（`Account.cs:84`）、`LO`=`DoLogout`（`Account.cs:1475`）、`RB`=`RememberBrowsePan`（`Account.cs:1692`）、`CC`=`_cachedCookieChangedHandler`（`Account.cs:1748`）、`AL`=`ApplyLoginAsync`（`Account.cs:1839`）、`AP`=`ApplyProviderLoginAsync`（`Account.cs:2027`）、`AS`=`ApplySettings`（`Settings.cs:949`）、`AR`=`SaveAliyunCredentialQuietly`（`AliyunRenew.cs:263`）、`XR`=`RunXunleiAutoRenewAsync`（`XunleiRenew.cs:120`）、`CR`=`ConsumeXunleiRecord`（`Download.cs:314`）、`DS`=`DeviceIdSink`（`xaml.cs:977`）、`RA`=`ResolveAccountInfoAsync`（`Misc.cs:589`）。

| 字段 | 写 | 写点（file:line，事务码） |
|---|---:|---|
| Cookie | 3 | `Account.cs:1509`（LO）、`Account.cs:1770`（CC）、`Account.cs:1896`（AL） |
| UcCookie | 4 | `Account.cs:1495`（LO）、`Account.cs:1768`（CC）、`Account.cs:1894`（AL）、`Settings.cs:1000`（AS） |
| AliyunRefreshToken | 6 | `Account.cs:99`（PT）、`Account.cs:1498`（LO）、`Account.cs:2338`（AP）、`AliyunRenew.cs:278`（AR）、`Settings.cs:1007,1011`（AS） |
| AliyunAccessToken | 7 | `Account.cs:100,110`（PT）、`Account.cs:1499`（LO）、`Account.cs:2339`（AP）、`AliyunRenew.cs:276`（AR）、`Settings.cs:1006,1014`（AS） |
| XunleiPanToken | 6 | `Account.cs:124`（PT）、`Account.cs:1506`（LO）、`Account.cs:2214,2352`（AP）、`Settings.cs:1017`（AS）、`XunleiRenew.cs:177`（XR） |
| XunleiRefreshToken | 3 | `Account.cs:2125,2177`（AP）、`XunleiRenew.cs:144`（XR） |
| XunleiWebRefreshToken | 5 | `Account.cs:2096,2124,2194`（AP）、`Download.cs:321`（CR）、`XunleiRenew.cs:161`（XR） |
| XunleiCaptchaToken | 1 | `Download.cs:327`（CR） |
| AliyunDevicePrivateKey | 2 | `Account.cs:1503`（LO）、`Account.cs:2348`（AP） |
| AliyunDeviceId | 2 | `Account.cs:1502`（LO）、`Account.cs:2346`（AP） |
| XunleiDeviceId | 3 | `Account.cs:2121,2175`（AP）、`XunleiRenew.cs:142`（XR） |
| XunleiWebDeviceId | 2 | `Download.cs:325`（CR）、`xaml.cs:985`（DS） |
| Who | 3 | `Account.cs:1512`（LO）、`Account.cs:1901`（AL）、`Account.cs:2356`（AP） |
| AvatarUrl | 3 | `Account.cs:1513`（LO）、`Account.cs:1906`（AL）、`Account.cs:2361`（AP） |
| WhoAccountKey | 1 | `Misc.cs:665`（RA） |
| CurrentAccountKey | 3 | `Account.cs:1514`（LO）、`Account.cs:1915`（AL）、`Account.cs:2418`（AP） |
| ActivePanKind | 2 | `Account.cs:1897`（AL）、`Account.cs:2353`（AP） |
| LastBrowsePanKind | 3 | `Account.cs:1697`（RB）、`Account.cs:1900`（AL）、`Account.cs:2355`（AP） |
| AliyunUserId | 1 | `Account.cs:2389`（AP） |
| XunleiWebSub | 2 | `Account.cs:2391`（AP）、`Download.cs:323`（CR） |

### 3.2 这 62 个写点必须按「事务」批量发布

| 事务 | 位置 | 涉及的 Step 6 字段 | 建议 |
|---|---|---|---|
| 登录成功（夸克/UC） | `Account.cs:1894-1916` | `UcCookie`/`Cookie`、`ActivePanKind`、`LastBrowsePanKind`、`Who`、`AvatarUrl`、`CurrentAccountKey` | **一次 `Update`**：先算好 `nick`/`acctKey`，再一次性写 7 个字段，最后 `Save`。现在是一个个赋值，读线程能短暂看到「新 Cookie + 旧昵称」。 |
| 登录成功（阿里/迅雷） | `Account.cs:2338-2418` | `AliyunRefreshToken`/`AliyunAccessToken`、`AliyunDeviceId`/`PrivateKey`、`XunleiPanToken`、`ActivePanKind`、`LastBrowsePanKind`、`Who`、`AvatarUrl`、`AliyunUserId`/`XunleiWebSub`、`CurrentAccountKey` | **一次 `Update`**（或两段：先凭证、后身份；但身份那一段要一次）。 |
| 登出 | `Account.cs:1495-1514` | 当前家的 Cookie/令牌/设备字段 + `Who`/`AvatarUrl`/`CurrentAccountKey` | **一次 `Update`**。注意现状不清 `AliyunUserId`/`XunleiWebSub`/`WhoAccountKey`，Step 6 原样保留，见风险 8.3。 |
| Cookie 续期回调 | `Account.cs:1768-1773` | `UcCookie` 或 `Cookie` | 单字段 `Update` + `Save`；它在后台线程，必须走 store 的锁，不能直接写 `_settings`。 |
| 令牌轮换 | `Account.cs:2096-2194`、`XunleiRenew.cs:142-177` | `XunleiWebRefreshToken`、`XunleiRefreshToken`、`XunleiDeviceId`、`XunleiPanToken` | 刷新返回的 `DeviceId+RefreshToken` **一次 `Update`**；`PanToken` 校验通过后再一次。刷新令牌单次有效，必须在 `using` 结束前 `Save`（现有 `XunleiRenew.cs:172`、`Account.cs:2256`）。 |
| 设置页手动粘贴 | `Settings.cs:1000-1017` | `UcCookie`、`AliyunRefreshToken`/`AliyunAccessToken`、`XunleiPanToken` | **一次 `Update`**；`try` 里哪个控件不存在就保留 store 旧值（不是保留 DTO 旧值）。 |
| 迅雷打包记录 | `Download.cs:319-327` | `XunleiWebRefreshToken`、`XunleiWebSub`、`XunleiWebDeviceId`、`XunleiCaptchaToken` | **一次 `Update`**：这 4 个来自同一条 `xlrec`，不能拆。 |
| 自动续期（阿里） | `AliyunRenew.cs:276-278` | `AliyunAccessToken` 或 `AliyunRefreshToken`（现状**不清另一个**） | 一次 `Update`；现状不清对侧，Step 6 原样保留（不要顺手归一）。 |
| 自动续期（迅雷） | `XunleiRenew.cs:142-177` | 设备号、refresh_token、pan_token | 设备号 + refresh_token 一次；pan_token 校验通过后一次。 |
| 记住浏览 | `Account.cs:1697` | `LastBrowsePanKind` | 单字段 `Update` + `Save`。 |
| 设备号回写 | `xaml.cs:985` | `XunleiWebDeviceId` | 单字段 `Update` + `Save`；回调线程未知，必须走 store。 |
| 缓存归属 | `Misc.cs:665` | `WhoAccountKey` | 单字段 `Update`；调用方 `ApplyLoginAsync` 紧接着 `Save`。 |

### 3.3 另外 36 个写点（Step 6 不动）

| 字段 | 写点 | 说明 |
|---|---|---|
| OutDir | `Settings.cs:969,975`；`xaml.cs:1000,1029` | 设置页/目录兜底 |
| ConcurrentTasks | `Settings.cs:964` | 设置页 |
| SpeedTier | `Settings.cs:689` | 设置页 |
| ThreadsQuark/Uc/Aliyun/Xunlei | `Settings.cs:651-654,698-701` | 设置页/夹上限 |
| HddMaxConcurrency | `Settings.cs:988` | 设置页 |
| MaxTotalSpeedKb | `Settings.cs:789,992` | 设置页 |
| AutoClean | `Settings.cs:978` | 设置页 |
| StrictVerify | `Settings.cs:979` | 设置页 |
| Theme | `Theme.cs:158` | 主题 |
| OnCloseButton | `Settings.cs:993`；`Tray.cs:109` | 关闭行为 |
| ClipboardAutoParse | `Clipboard.cs:181` | 剪贴板开关 |
| MiniLeft/MiniTop/MiniPosSet | `Tray.cs:264-266` | 小窗位置 |
| OutDirFallbackFrom | `xaml.cs:1001,1028` | 目录兜底 |
| UseSystemProxy | `Settings.cs:96` | 代理开关 |
| AliyunRenewFailedTicks | `AliyunRenew.cs:232,245` | 续期冷却 |
| XunleiRenewFailedTicks | `XunleiRenew.cs:210,233` | 续期冷却 |
| XunleiRefreshFailStreak | `Account.cs:2208,2234,2269` | **待拍板**：建议并入 LiveCredentials（第 21 个），见 5.1/8.1 |

### 3.4 `SettingsStore.Save` 的 31 个调用点

| 文件 | 次数 | 备注 |
|---|---:|---|
| `MainWindow.Account.cs` | 11 | 登录/登出/续期/令牌轮换 |
| `MainWindow.Settings.cs` | 4 | `ApplySettings` + 三个独立设置入口 |
| `MainWindow.xaml.cs` | 3 | 启动目录兜底 + 设备号回写 |
| `MainWindow.XunleiRenew.cs` | 3 | 自动续期 |
| `MainWindow.AliyunRenew.cs` | 3 | 自动续期 |
| `AboutWindow.xaml.cs` | 2 | 更新忽略状态（`UpdateService.Settings`） |
| `UpdateService.cs` | 1 | 更新检查结果（`s`） |
| `MainWindow.Tray.cs` | 1 | 关闭行为 |
| `MainWindow.Theme.cs` | 1 | 主题 |
| `MainWindow.Misc.cs` | 1 | 更新忽略状态（`UpdateService.Settings`） |
| `MainWindow.Clipboard.cs` | 1 | 剪贴板开关 |
| **合计** | **31** | 其中 4 个不是 `Save(_settings)`，但对象是同一个引用（`xaml.cs:1046` `UpdateService.Attach(_settings)`）。 |

> 这 31 个调用点**不需要改签名**：只要 `AppSettings` 上挂一个 `[XmlIgnore] CredentialStore Credentials`，`Save` 内部取 `s.Credentials.Current`。这样 `AboutWindow`/`UpdateService` 这类拿不到 `MainWindow` 字段的调用点不会漏。**前提**：`UpdateService.Settings` 必须和 `_settings` 是同一个引用（现状是；加 `Debug.Assert` 钉住）。

---

## 四、Step 6 的边界：哪些不动，哪些必须一起改

### 4.1 可以不动（25 个字段）

| 组 | 字段 | 结论 |
|---|---|---|
| 策略/路径（15） | `ConcurrentTasks`、`SpeedTier`、`ThreadsQuark/Uc/Aliyun/Xunlei`、`HddMaxConcurrency`、`MaxTotalSpeedKb`、`StrictVerify`、`AutoClean`、`AltLinks`、`UseH2`、`OutDir`、`OutDirFallbackFrom`、`PartsDirsKnown` | 不进 LiveCredentials。它们的 14 个已在 `DownloadPolicy`，剩下的直读是 UI/路径/诊断/调度器创建，属于 Step 5 的残留，不是 Step 6 的阻塞。 |
| UI/冷却（9） | `UseSystemProxy`、`OnCloseButton`、`ClipboardAutoParse`、`Theme`、`MiniLeft`、`MiniTop`、`MiniPosSet`、`AliyunRenewFailedTicks`、`XunleiRenewFailedTicks` | 不进 LiveCredentials；`Save` 的副本会原样带上它们。 |
| 待拍板（1） | `XunleiRefreshFailStreak` | 不进也能做 6b，但它和 refresh_token 同判据（`Account.cs:2157-2159`），建议并入；见 5.1。 |

### 4.2 必须一起改（少一个就漏）

1. **20 个字段本身**：12 凭证 + 8 身份。
2. **62 个写点**（3.1）：必须全部改成 `CredentialStore.Update(...)`，且按 3.2 的事务批量。漏一个写点 = 该字段在 Save 时被 store 的旧值覆盖，或（Step 3 临时镜像下）镜像断言失败。
3. **176 个凭证/身份读点**（第 2 节）：必须全部改成 `var c = Creds.Current; c.X`。漏一个读点 = Step 4 重命名 DTO 属性后编译失败；这正是我们要的保险。
4. **`SettingsStore.LoadCore` / `SaveCore`**：Load 负责 `DTO → LiveCredentials` 并擦除 DTO；Save 负责 `LiveCredentials → 副本 → 磁盘`。二者必须同一次改完。
5. **`AppSettings` 的 20 个 DTO 属性**：6b-3 重命名为 `...OnDisk` + `[XmlElement("原字段名")]`，把旧名字从编译期拿掉。
6. **`MainWindow.xaml.cs:925` 的 Load 和 `:1046` 的 `UpdateService.Attach`**：Load 后 `_settings.Credentials` 必须已就绪；Attach 必须断言是同一对象。
7. **UI 凭证输入框**（`Settings.cs:415-423` 读、`1000-1017` 写）：读改 store，写改一次 `Update`；不能一边 store 一边 DTO。
8. **6 类多字段读函数**：`CreateProviderFor`（`Account.cs:205`，10 个字段）、`DirCacheAccountTag`（`Browse.cs:901`，4 个）、`BuildProbeProvider`（`History.cs:442`，8 个）、`ValidatePanSessionsAsync`（`Tasks.cs:2413`，5 个）、`PendingDownloadCookie`/`ComputeAccountTag`（`Pending.cs:2580/2605`）、启动自动登录选凭证（`xaml.cs:1154-1199`，6 个凭证 + 2 个身份）。这些函数必须在入口取**一次** `Current`。
9. **`_cachedCookieChangedHandler`（后台线程）与 `PersistProviderToken`（UI/调用线程）**：两个 writer 必须走同一个 store 锁；这是当前 Save 丢更新的根因。
10. **`XunleiRefreshFailStreak` 如果决定并入**：3 个写点（`Account.cs:2208/2234/2269`）和 5 个读点一起改；不并入则明确留在 `_settings`，但不要和 creds 快照混读。

### 4.3 写入点与同步方向

| 方向 | 时机 | 允许？ | 说明 |
|---|---|---|---|
| DTO → LiveCredentials | 仅 `LoadCore` | ✅ | 解密后的 20 个字段一次性 `FromSettings`；随后 `ClearRuntimeFields()`。 |
| LiveCredentials → DTO | 仅 `SaveCore` 的私有副本 | ✅ | 副本上写 20 个 `...OnDisk`，原 `_settings` 不写。 |
| LiveCredentials → DTO | Step 3 临时镜像 | ⚠️ 临时 | `Published` 回调把 20 个字段写回 `_settings`，供旧读点使用；Step 4 删除。 |
| 运行时写 DTO | 任何地方 | ❌ | Step 4 后旧属性名不存在，编译期挡住。 |
| 运行时写 LiveCredentials | 任何地方 | ✅ 但只能经 `CredentialStore.Update` | `LiveCredentials` 本身不可变。 |
| `_settings.X = ...` | 20 个字段 | ❌ | 62 个写点必须全部替换。 |

**一句话**：运行时只有「LiveCredentials 一份明文运行态」；DTO 只在 Load/Save 的边界出现，且 Load 后就被擦空。

---

## 五、LiveCredentials 设计

### 5.1 字段清单：12 凭证 + 8 身份（核实）

**A. 12 个凭证字段**

| # | 字段 | 类型 | 落盘 | 说明 |
|---:|---|---|---|---|
| 1 | `Cookie` | string | DPAPI | 夸克 Cookie |
| 2 | `UcCookie` | string | DPAPI | UC Cookie |
| 3 | `AliyunRefreshToken` | string | DPAPI | 阿里长效 |
| 4 | `AliyunAccessToken` | string | DPAPI | 阿里短期（互斥兜底） |
| 5 | `XunleiPanToken` | string | DPAPI | 迅雷 access_token / `xlrec` 打包串 |
| 6 | `XunleiRefreshToken` | string | DPAPI | 迅雷账号登录轨 refresh_token |
| 7 | `XunleiWebRefreshToken` | string | DPAPI | 迅雷网页登录轨 refresh_token |
| 8 | `XunleiCaptchaToken` | string | DPAPI | 迅雷 x-captcha-token（临时） |
| 9 | `AliyunDevicePrivateKey` | string | DPAPI | 阿里设备私钥（secp256k1） |
| 10 | `AliyunDeviceId` | string | **明文** | 阿里设备号（稳定设备身份，不是秘密） |
| 11 | `XunleiDeviceId` | string | **明文** | 迅雷账号登录设备号 |
| 12 | `XunleiWebDeviceId` | string | **明文** | 迅雷网页登录设备号 |

> 9 个 DPAPI 字段 = `SaveCore` 现在实际加密的 9 个（`Settings.cs:823-831`、`733-744`）。3 个设备号明文，与现状一致。

**B. 8 个身份字段（文档口径）**

| # | 字段 | 类型 | 说明 |
|---:|---|---|---|
| 13 | `Who` | string | 当前昵称（也是档案 key 的一部分） |
| 14 | `AvatarUrl` | string | 头像缓存 |
| 15 | `WhoAccountKey` | string | 昵称/头像缓存的账号 uid 归属 |
| 16 | `CurrentAccountKey` | string | 当前账号档案 key |
| 17 | `ActivePanKind` | int | 当前登录身份是哪家 |
| 18 | `LastBrowsePanKind` | int | **浏览记忆**（上次看哪家），不是登录身份 |
| 19 | `AliyunUserId` | string | 阿里 user_id（续传 `aid:`） |
| 20 | `XunleiWebSub` | string | 迅雷 sub（续传 `aid:`） |

**核实结论**：

- 12 个凭证字段名、8 个身份字段名**全部存在**，一个不多一个不少。
- 但 8 个身份里 **`LastBrowsePanKind` 名不副实**：它在 `Account.cs:1692` 由「切换页签」写入，在 `xaml.cs:1154` 只影响启动先打开哪家；代码注释明确说它与 `ActivePanKind` 是两件事（`Account.cs:1682-1684`）。放进 LiveCredentials 可以（它同样不能进策略快照），但**类注释必须写「LiveCredentials = 凭证 + 登录身份 + 浏览记忆」**，否则下一个人会以为它是账号身份。
- 可选第 **21** 个：`XunleiRefreshFailStreak`（int，5 读/3 写）。它不是凭证，是「凭证健康状态」；**若 6b 重新拍板，建议并入**，理由见 8.1。当前台账 6b 不做，它留在 `_settings`。

### 5.2 形态：不可变快照 + Builder + 唯一发布者（net48，不用 record）

```csharp
// src/GeZi.Core/Settings/LiveCredentials.cs（新文件；放 Core 才能进 SelfTest）
namespace GeZi.Core.Settings
{
    public sealed class LiveCredentials
    {
        public string Cookie { get; private set; }
        // … 另外 19 个（可选第 21 个 XunleiRefreshFailStreak）
        public int XunleiRefreshFailStreak { get; private set; }

        public sealed class Builder
        {
            public string Cookie { get; set; }
            // … 另外 19 个
            public int XunleiRefreshFailStreak { get; set; }

            internal Builder(LiveCredentials c) { /* 逐字段拷贝；null → "" */ }
            public LiveCredentials Build() => new LiveCredentials(this);
        }

        private LiveCredentials(Builder b) { /* 逐字段赋值；null → "" */ }
        public Builder ToBuilder() => new Builder(this);
        public bool SameAs(LiveCredentials other) { /* 20 个字段逐比 */ }
        public IReadOnlyList<string> DiffFields(LiveCredentials other) { /* 日志/断言用 */ }
    }

    public sealed class CredentialStore
    {
        private readonly object _gate = new object();
        private LiveCredentials _current;
        private int _revision;

        public LiveCredentials Current => Volatile.Read(ref _current);
        public int Revision => Volatile.Read(ref _revision);

        public CredentialStore(LiveCredentials initial) { _current = initial ?? throw new ArgumentNullException(nameof(initial)); }

        public LiveCredentials Update(Action<LiveCredentials.Builder> mutate)
        {
            if (mutate == null) return Current;
            lock (_gate)
            {
                var b = _current.ToBuilder();
                mutate(b);
                var next = b.Build();
                var changed = next.DiffFields(_current);
                if (changed.Count == 0) return _current;   // 没变就不发布
                Volatile.Write(ref _current, next);
                _revision++;
                Published?.Invoke(next, _revision, changed);
                return next;
            }
        }

        public event Action<LiveCredentials, int, IReadOnlyList<string>> Published;
    }
}
```

**为什么不是 `record`**：`AGENTS.md` 明确禁 `record`（net48 无 `IsExternalInit`）。Builder 是 net48 下最稳的写法。

**为什么不是「可变类 + 锁」**：读者如果拿到 `Current` 后对象还能被改，就会看到半更新；不可变快照 + `Volatile` 发布才能保证「一次读到的 20 个字段属于同一版」。这是身份/凭证成组读取（如 `CreateProviderFor` 一次读 10 个）正确的关键。

### 5.3 谁是唯一写入者

| 对象 | 唯一写入者 | 读者 | 备注 |
|---|---|---|---|
| `LiveCredentials` 实例 | **无**（构造后不可变） | 所有业务代码 | 只读快照 |
| `CredentialStore._current` | **`CredentialStore.Update`**（`lock (_gate)` 内） | `Current` | 发布者只有一个方法 |
| `AppSettings` 的 20 个 `...OnDisk` | **`SettingsStore.LoadCore`**（反序列化）和 **`SaveCore` 的私有副本** | `XmlSerializer` | 6b-3 后运行时无人读写 |
| `GeZi.config.xml` | **`SettingsStore.Save`**（31 个调用点最终都到这里） | `Load` | 不变 |
| UI 凭证输入框 | `LoadSettingsToUi` 初始化 + 用户输入 | `ApplySettings` | **显示缓冲，不是权威** |
| `_client.CookieStr` / `_ownProvider` 令牌 | 登录/续期/心跳刷新 | 业务代码 | **线上最新**；只允许 client → store 回写 |
| `AccountStore` 档案 | 登录/切换账号/Cookie 续期 | 账号列表/切换 | 每账号历史快照，不是当前权威 |

**结论**：调用 `Update` 的地方可以很多（10 个文件），但**发布者只有一个方法**；`AppSettings` DTO 在运行时不再接受写入。

### 5.4 「每次写入重建」怎么做

1. `Update` 在锁内 `ToBuilder()` 克隆当前快照（20 个字段全部带上旧值）。
2. `mutate` 只改要改的字段；同一个 lambda 可以改多个，**一次发布**。
3. `Build()` 产出新实例；`DiffFields` 算出变化字段；没变就不发布。
4. `Volatile.Write` 原子换引用；读者要么看到旧版，要么看到新版，不会看到「新 Cookie + 旧昵称」。
5. 返回新快照，调用方用返回值，不要再读 `Current`（避免两次读之间又被别人更新）。

**写事务示例**：

```csharp
// 登录成功（夸克/UC）：7 个字段一次发布
var c = Creds.Update(x =>
{
    if (kind == PanKind.Uc) x.UcCookie = client.CookieStr; else x.Cookie = client.CookieStr;
    x.ActivePanKind = (int)kind;
    x.LastBrowsePanKind = (int)kind;
    x.Who = nick ?? "";
    x.AvatarUrl = realAvatar ?? client.AvatarUrl ?? "";
    x.CurrentAccountKey = acctKey ?? "";
});
SettingsStore.Save(_settings);   // Save 取 c，不会再读 7 个旧字段
```

**日志**：`GeZi.Core` 里没有 `LogDetail`，所以 `CredentialStore` 只抛 `Published` 事件；`MainWindow` 订阅后用 `LogDetail("[creds] v" + revision + " fields=" + string.Join(",", changed))` 记录。只记字段名，不记值。这样用户报「切账号后名字没变」时，日志能直接看出哪一版改了哪些字段。

### 5.5 如何避免「两份状态互相覆盖」（最关键）

| # | 规则 | 防的是什么 |
|---:|---|---|
| 1 | **单一权威**：运行时只认 `CredentialStore.Current`；`AppSettings` 的 20 个 DTO 字段在 Load 后擦空，Save 只往私有副本写 | 两份明文互相覆盖 |
| 2 | **单向流**：DTO → Live 只在 Load；Live → DTO 只在 Save 副本；运行时写只进 Live | 双向同步写成环 |
| 3 | **更新在锁内 read-modify-write**：`Update` 拿最新 `_current` 克隆后再改 | 两个线程各读旧值、后写覆盖先写 |
| 4 | **事务批量**：登录/登出/打包记录/令牌轮换一次 `Update` 改多个字段 | 「新 token + 旧 deviceId」这类半更新 |
| 5 | **读点入口取一次快照**：`var c = Creds.Current;` 后全程用 `c`；长流程在 `Update` 后重新取 | 一次业务读到两版字段 |
| 6 | **Save 只读快照**：`SaveCore(s, creds)` 的 `creds` 是一个引用；并发 `Update` 只会让文件晚一版，不会混版 | Save 与 Update 交叉 |
| 7 | **DTO 改名封死**：20 个属性改成 `CookieOnDisk` 等，旧名字编译期消失 | 漏改的读/写悄悄走旧路 |
| 8 | **临时镜像只活在 6b-2**：`Published` 回写 DTO 供旧读点；6b-3 删除并加 grep 门禁 | 镜像变成永久第二状态 |
| 9 | **不把 store 回灌给活客户端**：只允许 client → store；store → client 只在新建客户端时 | 用旧快照把刚刷新的客户端顶回去 |
| 10 | **UI 输入框不自动回写**：只有用户点应用才 `Update`；外部刷新不改输入框（现状），Step 6 保持 | 旧文本框覆盖新 Cookie（这是现状就有的风险，见 8.4） |

**副本/权威表**：

| 副本 | 位置 | 角色 | 6b-3 后 |
|---|---|---|---|
| `AppSettings` 20 个 `...OnDisk` | `Settings.cs:330-508` | 磁盘 schema | Load 后为空；Save 副本临时填 |
| `LiveCredentials.Current` | `_settings.Credentials` | **唯一运行态权威** | 20 个字段 |
| UI 三个凭证框 | `MainWindow.Settings.cs:415-423` | 显示/编辑缓冲 | 只在 Load 和用户编辑时变 |
| `_client` / `_ownProvider` | MainWindow 字段 | 线上最新会话 | 变化时推回 store |
| `AccountStore` 档案 | `accounts/{key}.xml` | 每账号历史 | 登录/续期时写，不作为当前源 |
| provider 缓存 | `_quarkCache` / `_providerCache` | 每家会话 | 切回时复用；不反向覆盖 store |

### 5.6 读点迁移规则

- **单字段、短函数**：`var c = Creds.Current;` 然后 `c.Cookie`。
- **多字段、构造对象**（`CreateProviderFor`、`BuildProbeProvider`、`DirCacheAccountTag`、启动选凭证）：入口取一次 `c`，整个 `switch`/对象初始化都用 `c`，**绝不**在分支里再读 `_settings`。
- **长异步流程**（`ApplyProviderLoginAsync`、`RunXunleiAutoRenewAsync`）：每次 `Update` 后把返回值赋给局部 `c`；后续判断用 `c`，不要用 `_settings` 或 `Creds.Current` 重新读（除非明确要拿别人刚写的新版）。
- **判断「有没有凭证」**（`HasPanCredential`、`RefreshPanCards`）：一次 `c`，四家一起判断，保证四张卡是同一版状态。
- **写后读**（`ApplyProviderLoginAsync` 里先写 `Who` 再算 `acctKey`）：改成**先算 `acctKey`（用局部 `nick`），再 `Update`，再用返回值**；不要写一半读一半。

---

## 六、`SettingsStore.Save` 改序列化副本

> 当前 HEAD 的 Save 已经是 6a（`bee23f6`）。所以本节先复核现状，再给 `6a.1`（最小补丁）与 6b（若重新拍板）两种形态。

### 6.1 6a 之前的旧实现（对照；旧行号是 `bee23f6` 之前的）

| 行（旧） | 做什么 | 问题 |
|---:|---|---|
| 809-819 | 把 9 个明文字段存进 `raw*` 局部变量 | 需要 9 个局部变量 + 9 个 restore 语句，靠人肉成对 |
| 823-831 | 把 `s.Cookie` 等 9 个字段**改成密文** | 共享对象进入「密文态」；后台读者可能读到 `enc:v1:` |
| 835 | `s.ClipboardAutoParseSet = true` | **不还原**，严格逐字段等价已经失败 |
| 841 | `Ser.Serialize(fs, s)` | 序列化的是共享对象，不是快照 |
| 863-871 | `finally` 把 9 个字段还原 | 如果后台线程在 823-871 之间写了新 Cookie，会被旧值覆盖 → **丢更新** |
| 823-871 | 若进程在窗口期被杀 / OOM / 未来新增字段漏了 restore | 活对象可能永久留密文；`Protect` 看到 `enc:v1:` 会原样返回，文件不会坏，但客户端会拿密文去请求 → 401 |

**真实现场**：`_cachedCookieChangedHandler` 在后台线程（`Account.cs:1743-1746` 明确写「事件在后台线程触发」），它在 `1768/1770` 直接写 `_settings.UcCookie/Cookie`，然后 `1773` 调 `Save`。如果 UI 线程的另一次 Save 正在 823-871 之间，`finally` 的 `s.Cookie = rawCookie` 会把后台刚写的新 Cookie 顶回旧值；随后后台的 `Save` 再把这个旧值写盘。`IoLock` 只锁 Save，不锁 1768/1770 的写，所以拦不住。

### 6.2 6a 实际实现（`bee23f6`，当前 HEAD）

当前代码在 `Settings.cs:803-873`：

```csharp
AppSettings onDisk = CloneForSave(s);                  // 815
onDisk.Cookie = SecretProtector.Protect(s.Cookie);     // 816
// … 另外 8 个 Protect（817-824）
onDisk.ClipboardAutoParseSet = true;                   // 827
string tmpPath = FilePath + "." + Guid.NewGuid()...;   // 829
try                                                    // 830
{
    // Ser.Serialize(fs, onDisk)                        // 836
}
catch (Exception ex) { /* LastError + Detail + 删 tmp */ } // 846-855
```

`CloneForSave` 在 `Settings.cs:865-873`：`Ser.Serialize(ms, s)` → `ms.Position=0` → `Ser.Deserialize(ms)`。它**不修改 `s`**，方向是对的；但有两个硬问题。

**做对了什么**

| 点 | 证据 |
|---|---|
| 不再改调用方对象 | `Settings.cs:815` 生成 `onDisk`；816-824 只改副本；没有 `finally` 还原 |
| 密文只在副本上 | 9 个 `Protect` 全部写 `onDisk` |
| `ClipboardAutoParseSet` 只置副本 | `Settings.cs:827` |
| 序列化的是副本 | `Settings.cs:836` |
| 消掉「Save 期间读到密文」 | 活对象 `s` 的 9 个字段在 Save 前后都是明文 |
| 消掉「finally 覆盖并发新凭证」 | 没有 `finally`，不会把 `s` 写回旧值 |

**还差什么（按严重度）**

| # | 问题 | 证据 | 严重度 | 建议 |
|---:|---|---|---|---|
| A | **异常从 `Save` 逃逸**：`CloneForSave` 和 9 个 `Protect` 在 `try` 之外 | `Settings.cs:815-827` 在 `try`（`:830`）之外；`SecretProtector.Protect` 失败会抛 `SecretProtectionException`（`SecretProtector.cs:279-284`）；`Ser.Serialize(ms, s)` 遇到非法 XML 字符/集合修改也会抛。旧实现把这些放在 `try` 内（旧 `:823-831`，catch `:846-855`），会记 `LastError` + Detail；**现在会把异常抛给调用方**。`MainWindow.Tray.cs:110` 的注释「Save 内部整段 try/catch，失败只写 LastError、从不外抛」已经不成立。 | **高** | 把 `Settings.cs:815-827` 整体移进 `try`；`tmpPath` 可留在外面，或一起移进去。保证任何异常都走 `LastError` + `[state] 设置保存失败` + 删 tmp。 |
| B | **`CloneForSave` 用 XmlSerializer 往返**：每次 Save 把**明文凭证**序列化进 `MemoryStream` 再反序列化 | `Settings.cs:865-873`。功能上能工作，但：① 多一份临时明文 XML 副本；② 非法 XML 字符/集合并发修改会抛异常（叠加 A）；③ 比 `MemberwiseClone` 慢；④ 提交说明说「手写 60 个字段」才用 XML，但 `MemberwiseClone` 不是手写 60 个字段。 | 中 | 在 `AppSettings` 加 `internal AppSettings CloneForSave() { var c=(AppSettings)MemberwiseClone(); c.PartsDirsKnown = PartsDirsKnown == null ? null : new List<string>(PartsDirsKnown); return c; }`，`SettingsStore` 改调它。字段全带、null/`double` 原样、无 XML 异常、无临时明文 XML。 |
| C | **没有等价性断言** | `bee23f6` 只改 `Settings.cs`，没有测试；`GeZi.SelfTest` 不引用 WPF 的 `GeZi`（`Program.cs:3369` 已写明），build + SelfTest 覆盖不到 `SettingsStore.Save`。 | 中 | 加 `#if DEBUG SettingsStore.VerifySerializationCopy()`（见 6.6），启动跑一次；或在 `Save` 内做 9+1 字段的前后断言。 |
| D | **Save 的「快照」仍可能跨字段撕裂**：XML 序列化逐字段读 `s`，另一个线程在写 `s` | `Settings.cs:869` `Ser.Serialize(ms, s)` 读的是活对象；`_cachedCookieChangedHandler` 在后台写 `s.Cookie`（`Account.cs:1768/1770`），登录流程在 UI 线程逐个写 7 个身份字段。6a 消除了「Save 改 s」，但没有消除「Save 读 s 时看到半更新」。 | 低-中 | 这是 6b 的唯一剩余价值；若维持 6b 不做，见 0.2 的「6b-lite」。 |
| E | **每次 Save 多一次完整序列化** | `Settings.cs:869` + `:836`，55 个字段 + `PartsDirsKnown` 列表各一次。 | 低 | 改 `MemberwiseClone` 后消失。 |

### 6.3 建议的 `6a.1`（最小补丁，不动 6b）

只改 `Settings.cs`（`AppSettings.CloneForSave` + `SaveCore`），目标是把 A/B/C 补掉，不引入 `LiveCredentials`：

```csharp
// AppSettings 内
internal AppSettings CloneForSave()
{
    var copy = (AppSettings)MemberwiseClone();
    copy.PartsDirsKnown = PartsDirsKnown == null ? null : new List<string>(PartsDirsKnown);
    return copy;
}

private static void SaveCore(AppSettings s)
{
    LastError = null;
    if (s == null) return;

    string tmpPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try
    {
        AppSettings onDisk = s.CloneForSave();                 // 不再 XML 往返
        onDisk.Cookie = SecretProtector.Protect(s.Cookie);     // 只改副本
        // … 另外 8 个
        onDisk.ClipboardAutoParseSet = true;
        using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            Ser.Serialize(fs, onDisk);
            fs.Flush(true);
        }
        if (File.Exists(FilePath)) File.Replace(tmpPath, FilePath, null);
        else File.Move(tmpPath, FilePath);
    }
    catch (Exception ex) { /* 同现状：LastError + Detail + 删 tmp */ }
}
```

**为什么 `MemberwiseClone` 等价、且比 XML 往返更好**

- `AppSettings` 的 55 个状态全是自动属性（字符串/整数/布尔/枚举/`List<string>`），没有事件、没有非序列化字段、没有 setter 副作用。`MemberwiseClone` 逐字段拷贝，等价于 XML 往返的「逐字段深拷贝」。
- 唯一的可变引用是 `PartsDirsKnown`（`List<string>`）；显式 `new List<string>(...)` 后，副本与 `s` 不共享可变状态。
- 字符串不可变；其他都是值类型/枚举。副本与 `s` 完全独立。
- 不产生临时明文 XML；不会因非法 XML 字符/集合修改抛异常；不需要 `MemoryStream` 和二次序列化。
- 文件输出与 XML 往返版本相同：55 个字段值相同，9 个凭证在副本上被 `Protect` 覆盖。
- 唯一的坑：`MemberwiseClone` 是 `protected`，所以 `CloneForSave` 必须写在 `AppSettings` 类内（或派生类），不能写在 `SettingsStore` 里。这正是上面的写法。

**自证**：见 6.6；另外 `grep -n 'Ser.Serialize(ms, s)' src/GeZi/Settings.cs` 应为 0。

### 6.4 6b 的 Save 形态（若 6b 重新拍板）

6b 需要 `AppSettings` 挂 `[XmlIgnore] CredentialStore Credentials`，20 个 DTO 属性改名 `...OnDisk`，然后：

```csharp
public static void Save(AppSettings s)
{
    if (s == null) return;
    lock (IoLock)
    {
        var creds = s.Credentials != null ? s.Credentials.Current : LiveCredentials.FromSettings(s);
        SaveCore(s, creds);
    }
}

private static void SaveCore(AppSettings s, LiveCredentials creds)
{
    LastError = null;
    string tmpPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
    try
    {
        var onDisk = s.CloneForSave();
        onDisk.ApplyCredentials(creds);       // 20 个 ...OnDisk = creds 的 20 个字段（明文）
        ProtectSecrets(onDisk);               // 只加密副本的 9 个字段
        onDisk.ClipboardAutoParseSet = true;
        // 序列化 onDisk，同 6.3
    }
    catch (Exception ex) { /* 同现状 */ }
}
```

**与 6a 的差别**：6a 的 `onDisk` 20 个字段来自 `s`（逐字段读活对象，可能跨字段撕裂）；6b 的 `onDisk` 20 个字段来自**一个** `creds` 引用（进入 Save 时取一次），文件里的 20 个凭证属于同一版。这是 6b 唯一能带来、6a 给不了的东西。

### 6.5 等价性证明

**定义**：`S` = `AppSettings` 原有 55 个属性值（6b 后多出的 `[XmlIgnore] Credentials` 是引用，不在比较范围，Save 也不改它）；`C` = `LiveCredentials` 的 20 个字段值（仅 6b）；`Save(S,C)` = `Write(Serialize(Build(S,C)))`。

**引理 1：`CloneForSave(S)` 不改变 `S`。**
- 6a：`Ser.Serialize(ms, s)` 只读 `s`；`Deserialize` 新建对象，不写 `s`。∎
- 6a.1：`MemberwiseClone` 是浅拷贝，不调用 setter；`PartsDirsKnown` 新建 List，不修改原 List。∎

**引理 2：`ApplyCredentials(onDisk,C)` 只写 `onDisk`（仅 6b）。**
`onDisk` 是引理 1 的新对象；`C` 是不可变快照；20 个字符串不可变。∎

**引理 3：`ProtectSecrets(onDisk)` 只写 `onDisk` 的 9 个字符串和 `ClipboardAutoParseSet`。**
`SecretProtector.Protect` 是纯函数（除记忆化缓存），不引用 `S`/`C`。∎

**引理 4：`Ser.Serialize(fs, onDisk)` 只读 `onDisk`。**
`XmlSerializer` 通过反射读公开属性；`Credentials` 标了 `[XmlIgnore]`（仅 6b），不会被序列化。∎

**定理：`Save(S,C)` 返回后，`S` 的 55 个字段与调用前逐字段相同；`C` 仍是调用前的同一个快照引用（仅 6b；除非其他线程在这期间合法 `Update` 发布了新版，那时 `C` 旧引用本身不变）。**
由引理 1-4，`S` 和 `C` 从未被写入。唯一的静态副作用是 `LastError`、`SecretProtector` 的记忆化缓存、以及可选的 `LastSavedCredentialRevision`（不属于 `S`/`C`）。∎

**推论 1：Save 期间后台读者不会看到 `enc:v1:`。**
`S` 的 9 个字段在 Save 前后都是明文；`onDisk` 才是密文，而 `onDisk` 只被序列化，不被其他线程引用。∎

**推论 2（仅 6b）：Save 不会覆盖并发的新凭证。**
并发 writer 走 `CredentialStore.Update`，只改 store 的 `_current`；Save 用的是进入时的 `creds` 引用，不会写回 store，也没有 `finally` 旧值还原。最坏情况是文件晚一版，下一次 Save 会写上新版；绝不会把新版改回旧版。∎

**文件等价**：
- 序列化的类型、属性顺序、XML 元素名都不变（6b 的 `...OnDisk` 用 `[XmlElement("原字段名")]` 保持 `<Cookie>` 等）。
- `ClipboardAutoParseSet` 在文件里仍是 `true`（和旧实现一致），但内存 `S` 不再被改。
- DPAPI 密文每次随机（`CryptProtectData` 带随机盐），所以**不能比字节**；等价口径是 `Load(Save(S,C))` 解密后 20 个凭证 == `C`（6b）或 == `S` 的 20 个字段（6a/6a.1），其余 35 个 == `S`（允许 `LoadCore` 现有的 `Threads`/`HddMaxConcurrency`/`ConcurrentTasks` 夹取与 `ClipboardAutoParse` 默认值归一）。
- 异常路径：`CloneForSave` / `Protect` / `Serialize` 抛异常时，`onDisk` 丢弃，`S`/`C` 未动；6a 目前 A 未修，异常会外抛（这是 6a 的回归，不是等价性证明的例外）。

**一个必须写进测试的边界**：不能把已经是 `enc:v1:` 的字段再包一层。`SecretProtector.Protect` 本身有 `IsProtected` 短路（`SecretProtector.cs:270-271`），所以幂等；测试仍要断言 `onDisk.Cookie` 只有一个 `enc:v1:` 前缀。

### 6.6 自证断言/日志

| 时机 | 断言/日志 | 作用 |
|---|---|---|
| 每次 `Save`（Debug） | 反射快照 `S` 的 55 个属性，Save 后逐字段比较；不同则 `Debug.Fail` + `[state] Save 污染内存对象: 字段列表` | 严格等价 |
| 每次 `Save`（Release） | 只比较 9 个明文字段 + `ClipboardAutoParseSet`；不同则 `FileLog.Error` | 低成本兜底 |
| 每次 `Save` | `FileLog.Write(Detail, "[state] 保存完成 creds=v" + creds.Revision + " fields=" + changed)`（6b）或 `"[state] 保存完成"`（6a） | 可追踪 |
| 启动（Debug） | `SettingsStore.VerifySerializationCopy()`：哨兵 20 字段 → Clone/Protect → 断言 `S` 不变、副本 9 个密文、3 个设备号明文、`ClipboardAutoParseSet` 只在副本为 true → MemoryStream 序列化/反序列化 → 解密后 20 字段与哨兵一致 | 无磁盘的纯逻辑自检 |
| 启动（Debug） | 对 `S`（6a）或 `creds`（6b）的 9 个 DPAPI 字段断言 `!SecretProtector.IsProtected(value)` | 运行态绝不能是密文 |
| 关闭（Debug，可选） | `CredentialStore.Revision == SettingsStore.LastSavedCredentialRevision`（仅 6b） | 有没有 Update 了却没 Save |
| **6a 异常回归测试** | 构造 `AppSettings { Cookie = "a\u0001b" }`（非法 XML 字符），调 `Save`：断言**不抛异常**、`LastError != null`、配置文件未被替换 | 直接覆盖 A |

> 由于 `tests/GeZi.SelfTest` 不引用 WPF 的 `GeZi` 项目（`Program.cs:3369` 明确说 AppSettings 在 WPF 主程序里），`SettingsStore` 的测试**不能**放 SelfTest。要么放 `#if DEBUG` 的 App 启动探针，要么新建一个引用 `GeZi` 的 Windows 测试宿主（工作量大，不建议为 Step 6 单开）。`LiveCredentials`/`CredentialStore` 放 `GeZi.Core`，可以进 SelfTest。

## 七、提交顺序（按当前仓库状态校正）

> 原计划的「4 步」是：Save 副本 → 加 LiveCredentials → 改写点 → 改读点。现在第 1 步已经由 `bee23f6` 完成，且台账判定 6b 不做。所以实际顺序改成：`6a.1`（补 6a 的口子）→ 6b 三步（仅当重新拍板）。

### 总表

| 步 | 状态 | 建议提交信息 | 改什么 | 自证 |
|---:|---|---|---|---|
| 6a | ✅ 已完成 `bee23f6` | `fix(state): SettingsStore.Save 改用序列化副本` | `Settings.cs`：`CloneForSave` + 副本加密 + 只置副本 flag | build + SelfTest；但无 `Save` 等价测试（见 0.1-C） |
| 6a.1 | **建议立即做** | `fix(state): Save 异常兜底 + MemberwiseClone + 等价探针` | `Settings.cs`：A 移进 try、B 换 `MemberwiseClone`、C 加 `VerifySerializationCopy` | 见 7.1；`Save` 注入非法 XML 字符不抛、55 字段不变 |
| 6b-1 | ⏸ 仅当 6b 重新拍板 | `feat(core): 新增 LiveCredentials/CredentialStore（未接线，带断言）` | `GeZi.Core/Settings/LiveCredentials.cs`；`SelfTest` 新增 `live_credentials.*` | SelfTest 全过（20 字段、不可变、无丢更新、无撕裂读、批量原子） |
| 6b-2 | ⏸ 仅当 6b 重新拍板 | `refactor(settings): 凭证/身份写入统一走 CredentialStore（临时镜像）` | `AppSettings.Credentials`；`LoadCore` 建 store + 镜像；`SaveCore` 从 store 取；62 个写点改 `Update`；`--writes` 门禁 | `grep` 无 20 字段的 `_settings.X =`；Debug 镜像断言；`[creds] vN` 日志；设置页只改主题时凭证不被清空 |
| 6b-3 | ⏸ 仅当 6b 重新拍板 | `refactor(settings): 凭证/身份读取改快照，封死 AppSettings 运行态属性` | 176 个读点改 `Creds.Current`；删镜像；20 个 DTO 属性改名 `...OnDisk` + `[XmlElement]`；`LoadCore` 擦空 DTO；`--reads` 门禁 | Release 0 警告；`grep` 0 个 `_settings.Cookie` 等；Save/Load 哨兵往返；真机四家登录/重启 |

### 7.1 `6a.1`：Save 异常兜底 + MemberwiseClone + 等价探针

**改动（只动 `Settings.cs`）**

1. **A（异常逃逸）**：把 `Settings.cs:815-827` 的 `CloneForSave` + 9 个 `Protect` + `ClipboardAutoParseSet` 整体移进 `try`（`:830`）。`tmpPath` 可以留在 `try` 前；如果 `CloneForSave` 抛异常，`catch` 里 `File.Exists(tmpPath)` 为 false，不会误删。
2. **B（克隆方式）**：`AppSettings` 内加：
   ```csharp
   internal AppSettings CloneForSave()
   {
       var copy = (AppSettings)MemberwiseClone();
       copy.PartsDirsKnown = PartsDirsKnown == null ? null : new List<string>(PartsDirsKnown);
       return copy;
   }
   ```
   删除 `SettingsStore.CloneForSave` 的 `MemoryStream`/`Ser.Serialize` 往返。
3. **C（等价探针）**：`#if DEBUG SettingsStore.VerifySerializationCopy()`，在 `MainWindow` 构造末尾或 `App` 启动调用一次。内容见 6.6。
4. 可选：`Save` 成功时 `FileLog.Write(Detail, "[state] 保存完成")`；失败时保持现有 `[state] 设置保存失败`。

**自证**

1. `grep -n 'Ser.Serialize(ms, s)' src/GeZi/Settings.cs` → 0。
2. `grep -n 'AppSettings onDisk = CloneForSave(s)' src/GeZi/Settings.cs` 在 `try` 内（缩进检查）。
3. **异常回归测试**：构造 `AppSettings { Cookie = "a\u0001b" }`，调 `Save`：
   - `Save` 不抛异常；
   - `LastError != null`，日志有 `[state] 设置保存失败`；
   - 原配置文件未被替换（mtime/hash 不变）。
   旧 6a 会在这条测试上抛 `InvalidOperationException`，6a.1 应通过。
4. **等价探针**：`VerifySerializationCopy` 断言：
   - `probe` 的 55 个属性在 `CloneForSave` 后逐字段相同；
   - `onDisk` 的 9 个字段以 `enc:v1:` 开头，3 个设备号仍是明文；
   - `onDisk.ClipboardAutoParseSet == true`，`probe.ClipboardAutoParseSet == false`；
   - MemoryStream 序列化/反序列化 + `Unprotect` 后 20 个字段 == 哨兵；
   - 连续两次 `CloneForSave`，`probe` 仍全部明文。
5. **手工**：设置页连续点两次「应用」，第二次保存后仍能正常下载（Cookie 没被密文污染）。

**风险**：`MemberwiseClone` 是浅拷贝；`PartsDirsKnown` 已深拷贝，其他字段是字符串/值类型/枚举。`AppSettings` 未来若加 `[XmlIgnore]` 的引用类型字段，`CloneForSave` 会多带一份引用；但序列化会忽略它，不会落盘。加字段时在 `CloneForSave` 里检查一下即可。

### 7.2 `6b-1`：新增 LiveCredentials / CredentialStore（纯新增）

> 仅当 6b 重新拍板才做。如果维持台账「不做」，跳到 7.5。

**改动**

- 新文件 `src/GeZi.Core/Settings/LiveCredentials.cs`（命名空间 `GeZi.Core.Settings`；Core 已被 SelfTest 引用）。
- `LiveCredentials` 20 个只读属性 + `Builder` + `ToBuilder`/`Build`/`SameAs`/`DiffFields`。
- `CredentialStore`：`Current`（`Volatile.Read`）、`Revision`、`Update`（`lock` + 克隆 + 发布）、`Published` 事件。
- `SelfTest` 加 `Run("live_credentials", TestLiveCredentials)`，断言：
  1. 20 个字段名/类型与清单一致（反射）；
  2. 公开属性没有 setter（不可变）；
  3. `Update` 返回新实例，旧快照字段不变；
  4. 8 线程 × 500 次各改不同字段，最终 20 个字段都在，`Revision == 4000`（无丢更新）；
  5. 写者交替把 `A/B/C` 三个字段设成同一版本号，读者 100k 次断言三者相等（无撕裂读）；
  6. 一次 `Update` 改 5 个字段，读者只能看到全旧或全新（批量原子）；
  7. `Revision` 单调递增，未变化不发布。

**自证**：`GeZi.SelfTest.exe` 末行 `SELFTEST_OK`，且输出含 `live_credentials.*` 全过。

**风险**：纯新增，零生产接线；唯一风险是 `Volatile.Read(ref LiveCredentials)` 在 net48 的可用性（有，`System.Threading.Volatile`）。

### 7.3 `6b-2`：62 个写点全部走 store（临时镜像）

**改动**

- `AppSettings` 加 `[XmlIgnore] public CredentialStore Credentials { get; internal set; }`。
- `SettingsStore.LoadCore` 末尾：
  ```csharp
  var creds = s.ToLiveCredentials();          // 20 个字段
  s.Credentials = new CredentialStore(creds);
  s.Credentials.Published += (next, rev, changed) => s.MirrorCredentials(next); // 临时镜像
  ```
  注意：镜像回调在 `Update` 的锁内执行，只做 20 个字符串赋值、内部 `try/catch` 自吞异常，不能回调 `Update`（会死锁）。
- `SettingsStore.Save` 用 `s.Credentials.Current`，`BuildSerializableCopy` 用它覆盖 20 个 DTO 字段。
- 10 个写文件、62 个写点改成 `Creds.Update(x => ...)`；按 3.2 的事务批量。`MainWindow` 加：
  ```csharp
  private CredentialStore Creds => _settings.Credentials;
  ```
- 加 `tools/audit_settings_access.py --writes`：扫描 `_settings.<20 字段>\s*=`，白名单只允许 `Settings.cs` 的镜像/适配器；CI/本地 `--check` 失败即拦。
- Debug 断言：每次 `Update` 后 `Debug.Assert(Creds.Current.SameAs(_settings.ToLiveCredentials()))`（镜像完整性）；`Save` 前也断言。
- 日志：`CredentialStore.Published` 事件由 `MainWindow` 订阅，记 `[creds] vN fields=...`（Core 不依赖日志设施）。

**自证**

1. `grep -rnP --include='*.cs' '_settings\.(<20 字段全名见附录 B>)\s*=' src/GeZi` → 0（排除注释/文档）。
2. 跑一次登录/登出/设置页粘贴/迅雷扫码/阿里续期，日志出现 `[creds] v0 loaded` 与每次 `[creds] vN fields=...`。
3. Debug 镜像断言 0 失败。
4. **设置页只改主题**：`ApplySettings` 会 Save，但凭证字段从 store 取；保存后重新 Load，20 个凭证与保存前一致（证明 Save 不再拿 DTO 旧值覆盖）。
5. **并发测试**：后台线程每 10ms 写 `Cookie` 新值（模拟 `_cachedCookieChangedHandler`），UI 线程连续 Save 100 次；最终内存 store 和文件里的 `Cookie` 都是最新值，0 次回退。
6. SelfTest 不受影响（未引用 GeZi）。

**风险**：这是**临时双状态**（store + DTO 镜像）。镜像断言和 audit 脚本是唯一防线；不允许把这一步单独发版。

### 7.4 `6b-3`：176 个读点改快照 + 封死 DTO

**改动**

- 20 个 DTO 属性改名：`Cookie` → `CookieOnDisk`，……，全部加 `[XmlElement("Cookie")]` 等（附录 B）。`ToLiveCredentials`/`ApplyCredentials`/`MirrorCredentials` 改用新名字。
- `LoadCore` 在 `s.ToLiveCredentials()` 后调 `s.ClearRuntimeCredentialFields()`（20 个 `...OnDisk = ""`）；**不再**订阅镜像。
- 176 个凭证/身份读点改成 `var c = Creds.Current;` + `c.X`；3.2 的长流程按 5.6 处理。
- `Save` 的 `BuildSerializableCopy` 仍从 `creds` 覆盖 20 个 `...OnDisk`；`s` 的 20 个字段为空，Save 后仍为空。
- `tools/audit_settings_access.py --reads`：扫描 20 个旧字段名（`_settings.Cookie` 等）应为 0；由于旧属性名已不存在，编译器是主门禁，脚本是防回归。
- 删除 `Published` 镜像订阅；保留 `Published` 事件给日志（可选）。

**自证**

1. Release 构建 0 警告 0 错误（`TreatWarningsAsErrors=true`）：任何漏改的 `_settings.Cookie` 都会 CS1061（不存在）。
2. `grep -rn '_settings\.\(Cookie\|UcCookie\|...\)' src tests` → 0。
3. `grep -rn 'CookieOnDisk' src` → 只在 `Settings.cs`（Load/Save/适配器）。
4. 启动 Debug 断言：`creds` 的 9 个字段都不以 `enc:v1:` 开头。
5. 哨兵往返：`SettingsStore.VerifySerializationCopy` 仍过；额外断言 `Load` 后 `_settings.CookieOnDisk == ""` 且 `creds.Cookie == 哨兵`。
6. 真机四家：
   - 夸克扫码登录 → 重启仍登录；
   - UC 粘贴 Cookie → 重启仍登录；
   - 阿里扫码/令牌 → 重启仍登录；
   - 迅雷扫码（`xlrec`）→ 重启仍登录；
   - 四家各切一次账号，`Who`/`AvatarUrl`/`CurrentAccountKey` 正确；
   - 设置页只改主题 → 重启后四家凭证都在；
   - 登出当前家 → 只清当前家，其他三家不受影响。

**风险**：机械大改（176 个读点），但编译器兜底；真正的风险是「读点虽然改了，但一次业务里取了两次 `Current`」——用 5.6 的规则 + code review 兜。

### 7.5 如果维持「6b 不做」

按当前台账，只做 `6a.1`；6b 三步不启动。若还想消掉「多字段半更新」，做 0.2 的 **6b-lite**（12 个写事务 + 6 类多字段读函数进同一把 `_credentialGate` 锁），不要拆数据模型。6b-lite 的自证：

- `grep` 12 个写事务都在 `lock (_credentialGate)` 内；
- 6 类多字段读函数都在 `lock (_credentialGate)` 内；
- 并发测试：写者交替改 7 个身份字段，读者循环读 7 个，断言不会出现混合版本；
- 单字段读写不進锁，避免把 176 个读点全拖慢。

## 八、风险与未决问题

### 8.1 `XunleiRefreshFailStreak` 到底进不进？

- **现状**：5 读 / 3 写，全部在 `ApplyProviderLoginAsync` 的迅雷分支；读点 `Account.cs:2159` 和两个 refresh_token 在**同一个 `if` 条件**里，写点 `2208/2234/2269` 和令牌轮换在同一段。
- **进**：LiveCredentials 变成 21 个字段；凭证快照自带「这条 refresh_token 是否已被判死」，跨线程不会出现「新 token + 旧 streak」。代价：清单从 12+8 变 13+8，与台账口径不一致，需要在台账注明「12+8 是凭证/身份；streak 是凭证健康位」。
- **不进**：留在 `_settings`，Save 副本照常带上；但 `2159` 必须确保读 token 和 streak 时在同一 UI 线程顺序读，不能一边 `Creds.Current` 一边 `_settings.XunleiRefreshFailStreak`。
- **建议**：**如果 6b 重新拍板，建议进**。它只有 3 个写点，迁移成本低；不进会在 6b-3 留下一个「半个凭证状态」的例外。**如果维持 6b 不做**，就明确写「streak 是 UI 线程独占的冷却计数，不参与凭证快照」，并保证 `Account.cs:2157-2159` 的 token+streak 在同一 UI 线程顺序读。

### 8.2 `LastBrowsePanKind` 的名字

它不是身份，是浏览记忆。建议保留在 LiveCredentials（同为「必须实时、不能进策略快照」的字段），但类注释写清三组：`凭证 12 / 登录身份 7 / 浏览记忆 1`。不要为了凑「8 身份」把它叫身份。

### 8.3 登出不清 `AliyunUserId` / `XunleiWebSub` / `WhoAccountKey`

现状 `DoLogout`（`Account.cs:1495-1514`）只清当前家的 Cookie/令牌/设备和 `Who/Avatar/CurrentAccountKey`，不清 `AliyunUserId`、`XunleiWebSub`、`WhoAccountKey`。后果：登出阿里后新建任务仍可能带旧 `aid:` 指纹；换账号续传时可能误判「同账号」。这是**现状行为**，Step 6 不应顺手改；建议单独开一条 bug，拍板「登出是否清账号 id」。如果决定清，就在 6b-2 的登出事务里一起清，并加断言；6b 不做则单独开一条 bug。

### 8.4 UI 输入框可能用旧值覆盖新 Cookie

`LoadSettingsToUi`（`Settings.cs:415-423`）把凭证填进三个输入框；之后后台 Cookie 续期只改 store，不改输入框；用户下次点「应用」时 `ApplySettings` 会把输入框里的旧值写回。**这是现状就有的风险**，6a/6b 都不会自动修复。建议后续加「输入框脏标记」：只有用户改过的框才覆盖当前凭证；6b 不做时它覆盖的是 `_settings`，6b 做了则覆盖 store。先保持现状，并在 `ApplySettings` 注释里写明。

### 8.5 缓存 provider / 非当前账号

`_quarkCache` / `_providerCache` 里的非当前账号实例可能持有比 `_settings`（6b 后是 store）更新的 token（例如后台预热/续期）。6b 的方向是「client → store 回写」，不是「store → client 回灌」；6b 不解决缓存实例的 freshness，只保证不把 store 的旧值灌回去。需要后续单独审计 `PrewarmProvider`/`ParkCurrentPan` 的 token 回写。

### 8.6 `App.xaml.cs` 的两次 Load

`App.xaml.cs:254` 先 `SettingsStore.Load()` 做主题/代理，`MainWindow.xaml.cs:925` 再 Load 一次。两次都会 DPAPI 解密 9 个字段（6b 后还会各建一个 store，第一个随后被 GC）。不影响正确性，但多一次解密成本。6a/6b 都不动；如果以后要优化，可以让 App 把 `bootSettings` 传给 MainWindow，避免二次 Load。

### 8.7 行号漂移

并行提交仍在改 `Download.cs`/`Pending.cs`；本表已按 `3619ff4` 重扫，但 `Pending.cs` 扫描时有未提交改动。实施 6a.1/6b 前用附录 A 重扫一次，以函数名 + 最新行号为准。

### 8.8 SelfTest 覆盖不到 `SettingsStore`

`tests/GeZi.SelfTest` 不引用 `GeZi`（WPF），所以 `SettingsStore.Save` 的等价性只能靠 `#if DEBUG` 的 App 内探针 + 手工往返。若一定要 CI 级测试，需要新建引用 `GeZi` 的 Windows 测试宿主；不建议为 6a.1 单开，等 T57 集成宿主。

### 8.9 6a 的异常逃逸是当前最该先修的风险

`bee23f6` 把 `CloneForSave` 和 9 个 `Protect` 放在 `try` 外（`Settings.cs:815-827` vs `try` `:830`）。旧实现会捕获 `SecretProtectionException` / XML 序列化异常并记 `LastError`，新实现会把异常抛给 `Save` 调用方；`MainWindow.Tray.cs:110` 的「Never throws」注释已经不成立。DPAPI 失败虽然罕见，但一旦发生，用户看到的是设置页/关窗/登录流程直接崩，而不是「保存失败」提示。**建议 6a.1 第一件事就是把它移进 try**；这条与 6b 无关，不需要任何架构决策。


---

## 附录 A：重扫命令

```powershell
# 1. 代码 token（推荐）
python C:\Users\dove\.capy\work\scan_settings2.py `
  C:\Users\dove\Desktop\测试\review\repo `
  C:\Users\dove\.capy\work\occ-latest.json

# 2. 裸口径（含注释/字符串，仅用于和台账对账）
cd C:\Users\dove\Desktop\测试\review\repo
grep -rn --include='*.cs' -E '_settings\s*(\?\.|\.)' src tests | wc -l   # 360 行
grep -rho --include='*.cs' -E '_settings[[:space:]]*(\?\.|\.)[[:space:]]*[A-Za-z_][A-Za-z0-9_]*' src tests | wc -l  # 381 token

# 3. 20 个字段的写点门禁（6b-2 后应为 0；6b 不做则保持现状）
grep -rnP --include='*.cs' '_settings\s*(\?\.|\.)\s*(Cookie|UcCookie|AliyunRefreshToken|AliyunAccessToken|XunleiPanToken|XunleiRefreshToken|XunleiWebRefreshToken|XunleiCaptchaToken|AliyunDevicePrivateKey|AliyunDeviceId|XunleiDeviceId|XunleiWebDeviceId|Who|AvatarUrl|WhoAccountKey|CurrentAccountKey|ActivePanKind|LastBrowsePanKind|AliyunUserId|XunleiWebSub)\s*=(?!=)' src tests

# 4. 20 个字段的读点门禁（6b-3 后应为 0；6b 不做则不用跑）
grep -rnP --include='*.cs' '_settings\s*(\?\.|\.)\s*(Cookie|UcCookie|AliyunRefreshToken|AliyunAccessToken|XunleiPanToken|XunleiRefreshToken|XunleiWebRefreshToken|XunleiCaptchaToken|AliyunDevicePrivateKey|AliyunDeviceId|XunleiDeviceId|XunleiWebDeviceId|Who|AvatarUrl|WhoAccountKey|CurrentAccountKey|ActivePanKind|LastBrowsePanKind|AliyunUserId|XunleiWebSub)\b' src tests
```

> `scan_settings2.py` 在 `C:\Users\dove\.capy\work\`（工作区外，只读分析用）。如果后续要进 CI，建议改写成 `tools/audit_settings_access.py`，按 `--writes`/`--reads` 两个模式退出码 0/1，和现有 `tools/audit_empty_catch.py --check` 风格一致。

## 附录 B：20 个 DTO 属性的 XML 名映射（Step 4 用）

| 原属性（旧名） | 新属性（`...OnDisk`） | `[XmlElement]` | 行（`Settings.cs`） | 落盘 |
|---|---|---|---|---:|
| `Cookie` | `CookieOnDisk` | `"Cookie"` | 330 | DPAPI |
| `UcCookie` | `UcCookieOnDisk` | `"UcCookie"` | 338 | DPAPI |
| `ActivePanKind` | `ActivePanKindOnDisk` | `"ActivePanKind"` | 351 | 明文 |
| `LastBrowsePanKind` | `LastBrowsePanKindOnDisk` | `"LastBrowsePanKind"` | 374 | 明文 |
| `AliyunRefreshToken` | `AliyunRefreshTokenOnDisk` | `"AliyunRefreshToken"` | 377 | DPAPI |
| `AliyunAccessToken` | `AliyunAccessTokenOnDisk` | `"AliyunAccessToken"` | 387 | DPAPI |
| `XunleiPanToken` | `XunleiPanTokenOnDisk` | `"XunleiPanToken"` | 390 | DPAPI |
| `AliyunDeviceId` | `AliyunDeviceIdOnDisk` | `"AliyunDeviceId"` | 400 | 明文 |
| `AliyunDevicePrivateKey` | `AliyunDevicePrivateKeyOnDisk` | `"AliyunDevicePrivateKey"` | 403 | DPAPI |
| `AliyunUserId` | `AliyunUserIdOnDisk` | `"AliyunUserId"` | 413 | 明文 |
| `XunleiCaptchaToken` | `XunleiCaptchaTokenOnDisk` | `"XunleiCaptchaToken"` | 416 | DPAPI |
| `XunleiRefreshToken` | `XunleiRefreshTokenOnDisk` | `"XunleiRefreshToken"` | 425 | DPAPI |
| `XunleiWebRefreshToken` | `XunleiWebRefreshTokenOnDisk` | `"XunleiWebRefreshToken"` | 436 | DPAPI |
| `XunleiRefreshFailStreak` | `XunleiRefreshFailStreakOnDisk` | `"XunleiRefreshFailStreak"` | 447 | 明文 |
| `XunleiWebSub` | `XunleiWebSubOnDisk` | `"XunleiWebSub"` | 456 | 明文 |
| `XunleiWebDeviceId` | `XunleiWebDeviceIdOnDisk` | `"XunleiWebDeviceId"` | 465 | 明文 |
| `XunleiDeviceId` | `XunleiDeviceIdOnDisk` | `"XunleiDeviceId"` | 474 | 明文 |
| `Who` | `WhoOnDisk` | `"Who"` | 476 | 明文 |
| `WhoAccountKey` | `WhoAccountKeyOnDisk` | `"WhoAccountKey"` | 489 | 明文 |
| `AvatarUrl` | `AvatarUrlOnDisk` | `"AvatarUrl"` | 496 | 明文 |
| `CurrentAccountKey` | `CurrentAccountKeyOnDisk` | `"CurrentAccountKey"` | 508 | 明文 |

> `XunleiRefreshFailStreak` 若决定并入 LiveCredentials，也一起改名；若留在 `_settings`，就不改名，只保证 Save 副本带上它。

---

## 附录 C：本次只读分析未做的事

- 未修改仓库任何文件；仓库里的提交/未提交改动都属于并行工作，与本次只读分析无关。
- 未 build、未跑 SelfTest、未跑真机四家登录。
- 未实现 `tools/audit_settings_access.py`、`LiveCredentials`、任何 6a.1/6b 代码。
- 未验证 DPAPI 在当前机器上的实际往返（只读源码；`SecretProtector` 的单元测试已有 `secret.*` 断言在 SelfTest 里）。
