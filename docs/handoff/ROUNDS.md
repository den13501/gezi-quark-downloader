# 轮次日志 —— 每轮一段，最新在最上面

> 规矩：一次改动一段，≤15 行，必须写「什么没验证」。`STATE.md` 是机器生成的快照，本文件是人写的流水账。
> 写之前先 `python tools/handoff_state.py` 刷新快照。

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
