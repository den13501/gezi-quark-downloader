# AGENTS.md —— 接手必读（5 分钟）

> 这是**唯一入口**。读完这 5 分钟再动任何东西；不要先去翻 30,000 行开发记忆。
> 本项目由用户 tem huao 独立维护，Windows 桌面端产品，无团队、无评审，所以这里的纪律就是全部纪律。

## 0. 三十秒认清项目

- **鸽子下载（GeZi）**：Windows 桌面端四网盘下载器（夸克 / UC / 阿里云盘 / 迅雷云盘），分享链接解析、免转存直链、多连接分片下载、边下边播、深色模式、托盘与小窗。
- 技术栈：**WPF + .NET Framework 4.8（net48）+ C#，x64**。不是 .NET 6/8，**禁用 .NET 6+ API**（`Random.Shared`、`File.Move(overwrite)`、`RandomAccess`、`record`、`Channel`、`IAsyncEnumerable`）。
- 唯一 NuGet 依赖：`Microsoft.Web.WebView2 1.0.3351.48`（多网盘内嵌登录）。ZXing 与 OpenSSL 是仓库内固化 DLL，离线可构建。
- 规模：约 78,000 行。`src/GeZi`（WPF 界面）43k、`src/GeZi.DownloadEngine` 15k、`src/GeZi.Providers` 12k、`src/GeZi.Core` 5.8k、`src/GeZi.Application` 1.3k、`tests/GeZi.SelfTest` 4.2k。
- 分层（单向引用，`DownloadEngine` 与 `Providers` **零引用**）：
  `Core ← DownloadEngine ← Providers ← Application ← GeZi`。
  ⚠️ `GeZi.Application` 项目的根命名空间必须叫 **`GeZi.Services`**，否则 WPF 的 `Application.Current` 会被解析成命名空间（CS0234/CS0118）。

## 1. 接手三步

1. 读 `docs/handoff/REDLINES.md`（28 条，违反就出事故）。
2. 跑 `python tools/handoff_state.py`，看它生成的 `docs/handoff/STATE.md`（当前提交、未推提交、版本号、断言数、真命令）。该文件是生成物、**不入库**（含提交哈希，每跑一次就变），所以新 clone 里没有它，跑一次就有。
3. 看 `docs/handoff/ROUNDS.md` **最新一轮**（改了什么、验证到哪、什么没验证、下一步）。

需要历史背景时查 `docs/handoff/MEMORY-INDEX.md`（30,000 行记忆的主题索引 + 已过期清单），**不要直接信记忆里的"当前状态"**。

## 2. 用户的铁律（违反会被中止会话）

1. **全程中文**，用人话汇报，不堆工具输出。
2. **改任何源码前先问用户**，哪怕一行注释或临时测试钩子。
3. **区分「实测通过」与「未实测」**。没跑过的不能说成通过；每轮汇报必须有"未验证"段。
4. **操作很绕/做起来很难时立刻停下来交给用户手动做**（信号：模拟点击点不中、只能靠坐标猜、要构造环境里没有的前置状态、交互链超过 3~4 步、反复抓拍失败）。用户原话："你直接让我来做，别在自己浪费时间了我能更快"。
5. **不擅自推送 GitHub**，只有用户明确说推才碰远端。**改代码前先做本地 git 备份**（tag + `git bundle`，见 `ROUNDS.md` 里的备份命令）。
6. 源码 / 提交说明 / 发布说明 / Release body **一律不出现「AI」字眼**。
7. **思考过程也用中文** —— 不只是汇报，内部推理、计划、草稿一律中文（用户会看思考过程）。
8. 分析问题必须**出表格**（编号 / 现象 / 位置 / 根因 / 影响 / 严重度 / 建议改法），不能用大段段落代替。
9. 🚨 **四网盘等价原则（死记忆，2026-12-04 用户再次强调）**：本项目有四家网盘
   —— **夸克 / UC / 阿里 / 迅雷**。用户原话：「不要只看夸克，要把所有的网盘都看一遍」。
   - **任何**与网盘相关的改动、修复、审计，必须**逐家核对四遍**，不允许「夸克改了就算完」。
   - 四家的**能力必须对齐**：节流、5xx/429 退避、401 刷新一次、网络异常重试、
     取链失败隔离、链接有效期判据、转存副本清理、完成校验 —— 缺一家就是 bug。
   - 用户实际反馈过的错误多数来自**迅雷与阿里**（不是夸克）。排查顺序里它们不能排在后面。
   - 汇报时必须给出四家矩阵（行=能力，列=四家），并标出哪一家是「代码里确实没有」
     还是「有但没验证」。只在夸克上验证过的东西，一律写「未验证（其余三家）」。

## 3. 构建 / 验证 / 部署（真命令）

**编译必须用 pwsh / powershell.exe，不能在 bash 里 `dotnet build`**（MSYS 下恒定 `MSB3883` + 拒绝访问，根因是 `.tmpbuild\tmp` 上的 DENY ACE）。

```powershell
# 1. 编译（改引用类必须 -t:Rebuild；验收标准 0 警告 0 错误）
$env:TMP='C:\Users\dove\Desktop\测试\.tmpbuild'; $env:TEMP=$env:TMP
Set-Location 'C:\Users\dove\Desktop\测试\review\repo'
dotnet build ./GeZi.slnx -c Release -t:Rebuild -nodeReuse:false -m:1 `
  -p:UseSharedCompilation=false -p:TreatWarningsAsErrors=true

# 2. 自检（零依赖控制台断言，606 个 Check，末行必须是 SELFTEST_OK）
.\tests\GeZi.SelfTest\bin\Release\net48\GeZi.SelfTest.exe

# 3. 部署（白名单 + 拉黑用户 config/state + Cookie 自检；绝不整目录覆盖）
tasklist | grep -i gezi || echo NO_GEZI_PROCESS     # 有进程先问用户，别直接杀
python C:/Users/dove/GeZiTest/deploy.py Release
md5sum C:/Users/dove/GeZiTest/GeZiRelease/GeZi-download.exe `
       src/GeZi/bin/Release/net48/GeZi-download.exe   # 两个哈希必须一致

# 4. 打包（zip 内必须带顶层 GeZi/ 目录）
python tools/package_release.py --from-build --out artifacts
```

**exe 只能在沙盒外运行**：项目目录带 `Low Mandatory Level` 标签，区内 exe 是低完整性进程（`ShellExecute`→5、explorer 子进程→`0xC0000142`）。验证一律复制到 `C:\Users\dove\GeZiTest\GeZiRelease\`，**只复制二进制，不要覆盖用户的 `GeZi.config.xml` / `GeZi.state.json` / `accounts/`**。自查：`whoami /groups | findstr /i Mandatory`。

**本机 .NET Framework 的 TLS 不可用**（沙盒无 SChannel 凭据）→ 任何接口/协议验证用 Python，不要用 .NET 探针下"接口坏了"的结论。

## 4. 每轮收尾仪式（强制）

1. `python tools/handoff_state.py` 重新生成 `docs/handoff/STATE.md`。
2. 在 `docs/handoff/ROUNDS.md` 追加**一轮一段**（≤15 行）：改了什么 / 验证到哪一步 / **什么没验证** / 下一步。
3. 若这轮推翻了某条红线或某条记忆，直接改 `REDLINES.md` / `MEMORY-INDEX.md` 并在 `ROUNDS.md` 注明。
4. 本地 `git add` + `git commit`（**不 push**，除非用户明确要求）。

## 5. 现在最该知道的三件事

1. **CI 是红的**：`tests/GeZi.SelfTest/Program.cs` 的 `disk.c_detected` 断言本机 `C:` 能识别 SSD/HDD，GitHub runner 返回 `Unknown`；"0 警告 0 错误 + 自测全过"的门禁因此失效。
2. **构建不可复现**：没有 `global.json`、没有 lock file；CI 钉 SDK `8.0.x`，本机是 `10.0.401`。
3. **部署逻辑一半在仓库外**：`deploy.py` / `package.py` 在 `C:\Users\dove\GeZiTest\`，不在版本控制里，换台机器就没人会部署了。

细节见 `docs/handoff/STATE.md` 与 `ROUNDS.md`。
