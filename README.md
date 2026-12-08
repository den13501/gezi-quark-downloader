# 鸽子下载（GeZi）

> 一个 Windows 桌面端的**四网盘下载器** —— 夸克 / UC / 阿里云盘 / 迅雷云盘，
> 分享链接解析、免转存直链、高并发多连接下载、边下边播、多账号管理、深色模式。
> 基于 **.NET Framework 4.8 + WPF** 开发，第三方库固化随仓库分发（仅内嵌登录需还原 1 个 NuGet 包）。
>
> 当前版本 **v2.4.5** —— 界面按现代简约风整体重做，账号体系改用网盘真实 ID 识别。
> 本版改了什么见 [RELEASE-2.4.5.md](RELEASE-2.4.5.md)。

<p align="center">
  <img src="src/GeZi/Resources/app-logo.png" width="120" alt="鸽子下载">
</p>
<p align="center">
  <img src="https://img.shields.io/github/repo-size/den13501/gezi-quark-downloader?style=social" alt="Repo Size">
  <img src="https://visitor-badge.laobi.icu/badge?page_id=den13501.gezi-quark-downloader&radius=12" alt="Visitors">
  <img src="https://img.shields.io/github/license/den13501/gezi-quark-downloader?style=social" alt="License">
  <img src="https://img.shields.io/github/stars/den13501/gezi-quark-downloader?style=social" alt="Stars">
</p>

---

## 🇹🇼 繁體中文版（台灣）特色

這個倉庫是上游 [huaotem-bot/GeZi-downloader](https://github.com/huaotem-bot/GeZi-downloader)（原名 `gezi-quark-downloader`）的**繁體中文（台灣）分支**。
上游的功能與修正會持續整合進來，並在此基礎上提供下列額外內容：

| | 本分支（`v2.4.5-zh-Hant.1`） | 上游簡體版（`v2.4.5`） |
|---|---|---|
| **介面語言** | 完整繁體中文（台灣）：主視窗、設定、登入（含內嵌／簡訊／QR Code 視窗）、收藏夾、小提示卡片、需續期狀態、橫向滾輪選擇器、工作、歷史、系統匣、對話框、工具提示與動態狀態，用語採台灣慣用詞 | 簡體中文 |
| **OpenSSL 憑證驗證** | ✅ 沿用並實測驗證上游 `v2.4` 改寫的 `SSL_VERIFY_PEER` + `SSL_set1_host` + Windows 憑證庫驗證（絕不降級 `SSL_VERIFY_NONE`）；`H2ChunkTransport` 亦走 `WinHttpHandler` 預設憑證驗證 | ✅ 已於 v2.4 改為 `SSL_VERIFY_PEER` + Windows 憑證庫 |
| **登入資料與快照保護** | ✅ DPAPI + 獨立金鑰檔（`secret.key` 收緊目前使用者 ACL），加密失敗中止儲存（`SecretProtectionException`），絕不降級明文；`LinkSnapshot` 亦採 DPAPI 加密落盤 | ✅ 已於 v2.4 改為獨立 `secret.key` + fail-closed + `LinkSnapshot` |
| **設定／帳號／歷史／收藏檔** | ✅ 唯一暫存檔 + `Flush(true)` + `File.Replace` 原子更新，**額外保留 `.bak` 備份**，主檔損毀時自動改讀 `.bak` 復原 | 單向 `File.Replace(..., null)`，不保留 `.bak` 備份 |
| **開啟網址** | ✅ 只接受 HTTP／HTTPS，拒絕帶帳密（user-info）的網址 | 任意字串交給 Windows Shell |
| **檢查更新** | ✅ 指向本分支的 Releases；認得 `-zh-Hant.N` 修訂號；過濾僅接受安全 HTTPS 連結；遵循「跟隨系統代理」 | 指向上游倉庫且寫死直連 |
| **打包與安全審查** | ✅ [SECURITY-AUDIT.md](SECURITY-AUDIT.md) 逐版記錄審查結果（並隨包附上上游 [RELEASE-2.4.5.md](RELEASE-2.4.5.md)）；SBOM 標示 `AGPL-3.0-or-later`；打包白名單額外封鎖 `.bak` 與 `.broken-*` | 基礎白名單打包（SBOM 仍寫 `GPL-3.0-or-later`） |

### 版本與下載命名

- 版本號 `vX.Y.Z-zh-Hant.N`：`X.Y.Z` 對應整合的上游版本，`N` 是繁中版自己的修訂號。
  例如 `v2.4.5-zh-Hant.1` 是以上游 `v2.4.5` 為基礎的第一個繁中版（組件版本 `2.4.5.1`）。
- 執行檔與壓縮檔跟隨上游命名：主程式 `GeZi-download.exe`，發布包 `GeZi-vX.Y.Z-zh-Hant.N-win-x64.zip`（內附 `SHA256SUMS.txt`、`sbom.json`、`RELEASE-2.4.5.md` 與 `SECURITY-AUDIT.md`）。
- 每個 Release 都會註明整合的**上游提交／標籤**，方便對照差異。

### 與上游的關係

- 上游有新版本時，我們會檢視變更、整合進來，並**重新檢視本分支的安全強化是否被覆蓋**；
  本分支已將整合記錄與新模組審查紀錄在 [SECURITY-AUDIT.md](SECURITY-AUDIT.md)。
- 在地化由 `tools/localize_zh_hant.py` 重複套用，上游新增的介面文字可以用同一條流程轉換，不必手動逐字翻譯（並保護 WebView2 JS 指令碼與協定／引擎比對字串不被誤改）。
- 繁中版**不修改**下載引擎與四家網盤 API 的行為，功能面以上游為準；
  只有安全性、更新檢查與在地化相關的差異會在本分支維護。
- 自上游 `v2.4.0` 起授權已轉為 **AGPL-3.0**，本分支同步遵循並採用 `AGPL-3.0`。
- 目前 `GeZi.Core`、`GeZi.Providers`、`GeZi.DownloadEngine`、`GeZi.Application` 部分訊息仍為簡體字，會在後續版本逐步盤點；本說明文件下方的功能介紹沿用上游內容。

> 回報問題時，請先說明是否為繁中版獨有的部分（介面文字、`.bak` 復原、網址過濾、檢查更新），
> 或是下載引擎、各網盤介面本身的行為，方便判斷該在哪個倉庫處理。

---

## ✨ 功能特性

### 下载
- **统一共写落盘**：所有连接写同一个文件，自动适配固态盘与机械盘（机械盘走大批量写合并，磁头友好）
- **高并发多连接**：单文件最高 4096 条连接，按文件大小自动计算合适的并发
- **每网盘独立连接预算**：夸克 512 / UC 256 / 阿里云盘 64 / 迅雷云盘 16，按各家服务端实测拐点取默认值
- **三档性能模式**：标准 / 输出 / 超载，一键切换单文件并发上限（512 / 1024 / 3000）
- **断点续传**：中途暂停、软件重启、直链失效，都能接着下，不会从头重下（免转存任务同样支持）
- **限速自适应**：被服务端限流时自动退避，空闲后自动恢复
- **取消即清理**：取消任务会立刻删除本地残留（想保留进度请用「暂停」）
- **机械盘保护**：下载目录在机械盘上时自动压低并发、改走大批量合并写入，机械盘上不提供边下边播（会说明原因，不是点了没反应）
- **下载前空间检查**：目标盘放不下时先提示，不会下到一半才发现写不进
- **失败自动重试**：连接类失败 3 分钟后自动再来一轮，最多 2 轮，不用一直守着点重试

### 解析与登录
- **分享链接解析**：支持四网盘分享链接（含带口令的链接），按域名自动判断网盘
- **免转存直链**：文件右键可选「免转存下载」，不占用网盘空间
- **二维码识别**：分享页只给二维码图片时，可截图识别（Ctrl+V / 选文件 / 拖拽）
- **扫码登录**：内置 OpenSSL 通道完成扫码登录与账号信息获取
- **多账号**：可保存多个账号，一键切换；账号档案按网盘隔离，列表里显示账号头像与昵称
- **账号身份按真实 ID 识别**：以网盘自己的账号 ID 为准（不是昵称，也不是设备号）——同名不同号不会串，同一账号也不会重复建档
- **登录态四家并发校验**：启动与切换网盘时四家同时校验，不再依次等待
- **「需续期」状态**：阿里云盘 / 迅雷云盘授权到期时，「当前状态」显示「需续期」并在「切换」旁给出「续期」按钮，续期成功自动恢复为已登录
- **扫码登录不依赖 Python**：走内置 OpenSSL 通道，失败时按真实原因提示

### 多网盘
统一在 `IPanProvider` 之下，新增网盘不影响下载引擎：

| 网盘 | 免转存 | 状态 |
|---|---|---|
| 夸克网盘 | ✅ | 已上线 |
| UC 网盘 | ✅ | 已上线 |
| 阿里云盘 | ❌ | 已上线 |
| 迅雷云盘 | ❌ | 已上线 |

**怎么用**：设置页「网盘线程设置」可分别调四家并发；主界面粘分享链接 → 解析。
程序按域名自动判断网盘。

> 详见 [docs/MULTI-PAN.md](docs/MULTI-PAN.md) —— 含**实测数据**（UC 的 CSRF 机制、
> 阿里协议验证、三域名 TLS 可达性）以及如何用你自己的账号一键验证。

### 体验
- **边下边播**：未下完也能用 VLC 播放已下载部分
- **深色模式**：亮色 / 深色 / 跟随系统
- **托盘常驻 + 悬浮小窗**：关掉主窗口也继续下载
- **导出直链**：纯直链 / curl / aria2c 三种格式
- **拖拽添加**：支持拖拽链接、文件到窗口
- **小贴士**：侧栏底部常驻卡片，12 秒自动轮换一条使用提示，右侧箭头可手动看下一条
- **灵动岛提示**：解析、入队、登录等结果在窗口顶部以岛状提示反馈，不打断当前操作
- **统一的弹窗样式**：续传、获取直链、下载历史、账号列表、网盘连接数、识别二维码等窗口按同一套样式重做（整窗一色、按钮分主次、危险操作靠右）
- **连接数横向滚轮**：中心高亮、两侧透视、松手吸附，支持键盘与点选，带轻微选择音

---

## 🖥 系统要求

| 项 | 要求 |
|---|---|
| 操作系统 | **Windows 10 1903+ / Windows 11**（推荐）<br>Windows 8.1 / Windows 7 SP1 理论可用，需自行安装 .NET Framework 4.8 |
| 运行时 | **.NET Framework 4.8**（Win10 1903 起系统内置） |
| 播放器（可选） | **VLC** —— 仅边下边播功能需要 |
| 架构 | x64 |

> ⚠️ **本软件仅支持 Windows**，不支持 Linux / macOS。
> （UI 基于 WPF、运行时为 .NET Framework，两者均为 Windows 独占。）

---

## 🚀 使用

### 方式一：下载发行版（推荐）

1. 从 [Releases](https://github.com/den13501/gezi-quark-downloader/releases) 下载 `GeZi-v2.4.5-zh-Hant.1-win-x64.zip` 并解压到任意目录
2. 双击 `GeZi-download.exe` 即可运行
3. 若系统缺少 .NET Framework 4.8，Windows 会弹窗提示，按引导安装即可

> 无需安装 Python —— 扫码登录所需的 OpenSSL 已内置于 `lib/OpenSSL/` 目录。
> 下载完成后可以对照包内 `SHA256SUMS.txt` 校验文件完整性。

### 方式二：从源码构建

```bash
# 1. 克隆仓库
git clone <仓库地址>
cd GeZi

# 2. 构建（Release）
dotnet build GeZi.slnx -c Release

# 3. 运行
src/GeZi/bin/Release/net48/GeZi-download.exe
```

**依赖说明** —— 除一个包外，其余第三方库均以固化 DLL 形式随仓库分发：

| 依赖 | 形式 | 说明 |
|---|---|---|
| ZXing.Net / OpenSSL | 固化 DLL（`lib/`） | 无需还原 |
| **Microsoft.Web.WebView2** | **NuGet 包** | 多网盘内嵌登录用，`dotnet build` 会自动还原（需联网一次） |

> 自 2.4.0 起不再是「零 NuGet」：引入 WebView2 是为了在程序内打开网盘官方登录页、
> 自动获取 Cookie（UC/阿里/迅雷没有可用的扫码登录接口）。
> 代价是构建时需要能还原这一个包；**运行时**不打包 WebView2 Runtime，
> 机器上缺失时内嵌登录会自动降级为手动粘贴，程序照常可用。

### 方式三：开发、测试与打包

```bash
# 1. 全量重建（要求 0 警告 / 0 错误）
dotnet build GeZi.slnx -c Release -t:Rebuild

# 2. 跑自测（零额外依赖的控制台断言，退出码 0 = 全过）
dotnet run --project tests/GeZi.SelfTest/GeZi.SelfTest.csproj -c Release

# 3. 打包发布产物（含 LICENSE / SHA256SUMS.txt / sbom.json）
python tools/package_release.py --from-build --out artifacts
```

- `tests/GeZi.SelfTest`：覆盖连接预算分配、路径预检、慢连接看门狗、DPAPI 加解密、残留清理、诊断包。
- `.github/workflows/build.yml`：CI 门禁 = 0 警告 0 错误 + 自测全过 + 可打包。
- 详细说明见 [docs/TESTING.md](docs/TESTING.md) 与 [docs/RELEASE-CHECKLIST.md](docs/RELEASE-CHECKLIST.md)。

---

## 🧱 项目结构

```
GeZi/
├── src/
│   ├── GeZi/                     # 主程序（WPF 界面层）
│   │   ├── MainWindow.xaml(.cs)  # 主窗口
│   │   ├── Resources/            # 主题色、样式、图标
│   │   │   ├── Colors.Light.xaml # 亮色配色（36 个键）
│   │   │   ├── Colors.Dark.xaml  # 深色配色（与亮色键一一对应）
│   │   │   └── ...
│   │   └── ...
│   ├── GeZi.Application/         # 应用服务层
│   ├── GeZi.DownloadEngine/      # 下载引擎（调度、并发、落盘、续传）
│   ├── GeZi.Providers/           # 四网盘 Provider
│   └── GeZi.Core/                # 核心逻辑（无 UI 依赖，可单独复用）
│       ├── Api/                  # 四网盘 API 客户端
│       ├── Support/              # 连接预算、慢连接看门狗、二维码等工具
│       ├── lib/ZXing/            # 固化的 ZXing DLL（二维码解码）
│       └── lib/OpenSSL/          # 固化的 OpenSSL 3.5.7（扫码登录通道）
├── tests/GeZi.SelfTest/          # 零 NuGet 自测宿主（控制台断言 + 退出码）
├── tools/package_release.py      # 发布打包：白名单 + LICENSE + 校验和 + SBOM
├── docs/                         # 测试说明 / 发布清单 / 多网盘实测
├── .github/workflows/build.yml   # CI 门禁（构建 + 自测 + 打包）
├── LICENSE                       # AGPL-3.0
├── THIRD-PARTY-NOTICES.md        # 第三方组件声明
├── SECURITY-AUDIT.md             # 繁中版逐版安全審查報告
└── RELEASE-2.4.5.md              # 本版发布说明
```

---

## 📜 许可证

本项目以 **GNU Affero General Public License v3.0** 发布，详见 [LICENSE](LICENSE)。

```
Copyright (C) 2026  Yi Yuan

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU Affero General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU Affero General Public License for more details.
```

这意味着：你可以自由使用、修改、分发本软件，
但**任何分发（含修改版）都必须同样以 AGPL-3.0 开源**，并提供完整源代码。

> ⚠️ AGPL-3.0 比 GPL-3.0 多一条：**如果你把修改版部署成网络服务供他人使用，
> 也必须向这些使用者提供完整源代码**（第 13 条）。桌面软件通常不触发这条，
> 但自建在线解析服务会触发。

### 为什么是 AGPL-3.0

GeZi 的多网盘协议实现参考了同样以 AGPL-3.0 发布的开源项目
（[LinkSwift](https://github.com/hmjz100/LinkSwift)、
[YunX](https://github.com/CYQawa/YunX)、
[wenxi](https://github.com/z7786/wenxi)）。
AGPL-3.0 与 GPL-3.0 是**单向兼容**的：GPL 代码可以并入 AGPL 工程，反之不行。
把许可证统一切到 AGPL-3.0，才能合法地复用这些项目的实现经验。

### 第三方组件

本项目使用了以下第三方开源组件，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)：

| 组件 | 许可证 |
|---|---|
| ZXing.Net | Apache-2.0 |
| OpenSSL | Apache-2.0 |

---

## ⚠️ 免责声明

1. 本项目**仅供学习与技术研究**使用。
2. 本项目通过调用**网盘的非公开接口**实现功能，可能随服务端变更而失效。
3. 请勿将本软件用于**商业用途**，或用于**侵犯他人版权 / 违反服务条款**的行为。
4. 使用者应自行承担因使用本软件产生的一切后果，作者不承担任何责任。
5. 下载的内容版权归原权利人所有，请遵守相关法律法规。

---

## 🙏 致谢
感谢 [ZXing.Net](https://github.com/micjahn/ZXing.Net/) 提供的二维码解码能力，
以及 [Python](https://www.python.org/) 社区。

开发过程中参考了若干开源下载器的公开文档与设计思路（未复制其源代码），
在此一并致谢，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 第 5 节。

---

## ☕ 赞赏支持

如果这个项目对你有帮助，欢迎请作者喝杯咖啡 ☕

<p align="center">
  <img src="GeZi.png" width="260" alt="赞赏码">
</p>
