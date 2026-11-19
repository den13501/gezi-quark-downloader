# 当前状态（本文件由 `tools/handoff_state.py` 生成，不要手改）

> 生成时间：2026-11-19 22:08　|　仓库：`repo`
> 手写内容只放在 `ROUNDS.md`（每轮追加 15 行）与 `REDLINES.md`（红线）；本文件只放机器能判定的事实。
> ⚠️ 本文件描述的是**生成时刻**的状态，可能比 HEAD 落后一个提交（它自己在提交里）。以 `git log -1` 为准。

## 版本与提交

| 项 | 值 |
|---|---|
| 当前提交 | `e7fcc85 修 CI 红与警告策略：disk.c_detected 改为宿主事实 SKIP，TreatWarningsAsErrors 上移到 props` |
| 当前分支 | `main` |
| 上游 | `origin/main` |
| 领先上游 | 4 个提交 |
| 落后上游 | 0 个提交 |
| 最近标签 | `v2.4.4` |
| 各工程 `<Version>` | GeZi=2.4.4、GeZi.Application=2.4.4、GeZi.Core=2.4.4、GeZi.DownloadEngine=2.4.4、GeZi.Providers=2.4.4 |

## 工作区

| 项 | 值 |
|---|---|
| 未提交改动 | 有 2 项 |
| C# 行数 | 74439 |
| XAML 行数 | 7581 |
| 自测断言数（`Check(` 计数） | 606 |

## 未推送的本地提交

```
e7fcc85 修 CI 红与警告策略：disk.c_detected 改为宿主事实 SKIP，TreatWarningsAsErrors 上移到 props
d6264dd Merge remote-tracking branch 'origin/main'
5e824e3 新增交接手携包：AGENTS.md 入口 + 红线/记忆索引/轮次日志 + 状态生成脚本
1115389 打包结构固定为顶层 GeZi/ 目录（用户拍板，从今往后所有发布包统一）
```

## 构建 / 验证（真命令，不是记忆里的旧口径）

```powershell
# 编译（必须在 pwsh / powershell.exe 里跑；bash 下 dotnet build 会报 MSB3883）
$env:TMP='C:\Users\dove\Desktop\测试\.tmpbuild'; $env:TEMP=$env:TMP
dotnet build ./GeZi.slnx -c Release -t:Rebuild -nodeReuse:false -m:1 -p:UseSharedCompilation=false -p:TreatWarningsAsErrors=true

# 自检（零依赖控制台断言，末行 SELFTEST_OK）
.\tests\GeZi.SelfTest\bin\Release\net48\GeZi.SelfTest.exe

# 部署（绝不允许整目录覆盖，只走白名单脚本）
python C:/Users/dove/GeZiTest/deploy.py Release

# 打包（zip 内部必须带顶层 GeZi/ 目录）
python tools/package_release.py --from-build --out artifacts
```

## 未验证项与下一步

见 `ROUNDS.md` 最新一轮的「未验证」段。任何「编译通过」都不等于「实测通过」。
