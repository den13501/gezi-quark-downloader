#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""生成交接状态快照 docs/handoff/STATE.md（零第三方依赖，只用标准库）。

为什么要有这个脚本：手写的"当前状态"一定会过期。仓库里已经躺着一堆
互相矛盾的旧状态描述（记忆库里 22 份文件、4 处自相矛盾），代价是每个接手的人
都要重新核一遍。这里把"能机器判定的事实"全部生成出来，人只写"未验证项"。

用法：
    python tools/handoff_state.py            # 生成并覆盖 docs/handoff/STATE.md
    python tools/handoff_state.py --print    # 只打印，不落盘
    python tools/handoff_state.py --check    # 工作区不干净返回退出码 2（给 CI/收尾仪式用）

退出码：0 正常；2 --check 且工作区有未提交改动；1 出错。
"""

from __future__ import annotations

import argparse
import datetime
import os
import re
import subprocess
import sys

for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
STATE_PATH = os.path.join(REPO_ROOT, "docs", "handoff", "STATE.md")


def run(*args: str) -> str:
    """跑一条 git 命令，失败时返回一句可读的说明而不是抛异常。"""
    try:
        out = subprocess.run(
            ["git"] + list(args),
            cwd=REPO_ROOT,
            capture_output=True,
            timeout=30,
        )
    except (OSError, subprocess.SubprocessError) as ex:  # pragma: no cover
        return f"（取不到：{type(ex).__name__}）"
    if out.returncode != 0:
        msg = out.stderr.decode("utf-8", "replace").strip().splitlines()
        return "（取不到：" + (msg[0] if msg else f"exit {out.returncode}") + "）"
    return out.stdout.decode("utf-8", "replace").strip()


def read_text(rel: str) -> str:
    try:
        with open(os.path.join(REPO_ROOT, rel), "r", encoding="utf-8") as f:
            return f.read()
    except OSError:
        return ""


def project_versions() -> list[tuple[str, str]]:
    """每个 csproj 的 <Version>，按项目名排序。"""
    found = []
    for base, dirs, files in os.walk(os.path.join(REPO_ROOT, "src")):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
        for name in files:
            if name.endswith(".csproj"):
                body = read_text(os.path.relpath(os.path.join(base, name), REPO_ROOT))
                m = re.search(r"<Version>([^<]+)</Version>", body)
                if m:
                    found.append((name[: -len(".csproj")], m.group(1)))
    return sorted(found)


def count_lines(pattern: str) -> int:
    total = 0
    for base, dirs, files in os.walk(REPO_ROOT):
        # 跳过构建产物与本地临时目录（.tmpbuild 里有 24 个探针 .cs，会把行数算虚）
        dirs[:] = [
            d for d in dirs
            if d not in ("bin", "obj", "artifacts")
            and not d.startswith(".")
            and not d.startswith("tmp")
        ]
        for name in files:
            if name.endswith(pattern):
                try:
                    with open(os.path.join(base, name), "r", encoding="utf-8", errors="replace") as f:
                        total += sum(1 for _ in f)
                except OSError:
                    pass
    return total


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--print", dest="to_stdout", action="store_true")
    ap.add_argument("--check", action="store_true")
    args = ap.parse_args()

    # 本文件自己每轮都会被重新生成，算进"未提交"会让状态永远显示脏
    dirty_lines = [
        line for line in run("status", "--porcelain").splitlines()
        if "docs/handoff/STATE.md" not in line
    ]
    dirty = "\n".join(dirty_lines)
    if args.check and dirty:
        print("工作区不干净，先提交或备份再继续：")
        print(dirty)
        return 2

    head = run("log", "-1", "--format=%h %s")
    branch = run("rev-parse", "--abbrev-ref", "HEAD")
    upstream = run("rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}")
    ahead = run("rev-list", "--count", "@{u}..HEAD") if "（取不到" not in upstream else "（无上游）"
    ahead_list = run("log", "--oneline", "@{u}..HEAD") if "（取不到" not in upstream else ""
    behind = run("rev-list", "--count", "HEAD..@{u}") if "（取不到" not in upstream else "（无上游）"
    last_tag = run("describe", "--tags", "--abbrev=0", "--match", "v*")
    if "（取不到" in last_tag:
        last_tag = run("describe", "--tags", "--abbrev=0")
    versions = project_versions()
    ver_line = "、".join(f"{name}={ver}" for name, ver in versions) if versions else "（未找到 <Version>）"
    cs_lines = count_lines(".cs")
    xaml_lines = count_lines(".xaml")
    checks = len(re.findall(r"\bCheck\(", read_text(os.path.join("tests", "GeZi.SelfTest", "Program.cs"))))

    def yn(flag: bool) -> str:
        return "有" if flag else "无"

    now = datetime.datetime.now().strftime("%Y-%m-%d %H:%M")
    lines = [
        "# 当前状态（本文件由 `tools/handoff_state.py` 生成，不要手改）",
        "",
        f"> 生成时间：{now}　|　仓库：`{os.path.basename(run('rev-parse', '--show-toplevel')) or os.path.basename(REPO_ROOT)}`",
        "> 手写内容只放在 `ROUNDS.md`（每轮追加 15 行）与 `REDLINES.md`（红线）；本文件只放机器能判定的事实。",
        "> ⚠️ 本文件描述的是**生成时刻**的状态，可能比 HEAD 落后一个提交（它自己在提交里）。以 `git log -1` 为准。",
        "",
        "## 版本与提交",
        "",
        "| 项 | 值 |",
        "|---|---|",
        f"| 当前提交 | `{head}` |",
        f"| 当前分支 | `{branch}` |",
        f"| 上游 | `{upstream}` |",
        f"| 领先上游 | {ahead} 个提交 |",
        f"| 落后上游 | {behind} 个提交 |",
        f"| 最近标签 | `{last_tag}` |",
        f"| 各工程 `<Version>` | {ver_line} |",
        "",
        "## 工作区",
        "",
        f"| 项 | 值 |",
        "|---|---|",
        f"| 未提交改动 | {('有 ' + str(len(dirty.splitlines())) + ' 项') if dirty else '无'} |",
        f"| C# 行数 | {cs_lines} |",
        f"| XAML 行数 | {xaml_lines} |",
        f"| 自测断言数（`Check(` 计数） | {checks} |",
        "",
    ]

    if ahead_list and "（取不到" not in ahead_list:
        lines += ["## 未推送的本地提交", "", "```", ahead_list, "```", ""]

    lines += [
        "## 构建 / 验证（真命令，不是记忆里的旧口径）",
        "",
        "```powershell",
        "# 编译（必须在 pwsh / powershell.exe 里跑；bash 下 dotnet build 会报 MSB3883）",
        "$env:TMP='C:\\Users\\dove\\Desktop\\测试\\.tmpbuild'; $env:TEMP=$env:TMP",
        "dotnet build ./GeZi.slnx -c Release -t:Rebuild -nodeReuse:false -m:1 -p:UseSharedCompilation=false -p:TreatWarningsAsErrors=true",
        "",
        "# 自检（零依赖控制台断言，末行 SELFTEST_OK）",
        ".\\tests\\GeZi.SelfTest\\bin\\Release\\net48\\GeZi.SelfTest.exe",
        "",
        "# 部署（绝不允许整目录覆盖，只走白名单脚本）",
        "python C:/Users/dove/GeZiTest/deploy.py Release",
        "",
        "# 打包（zip 内部必须带顶层 GeZi/ 目录）",
        "python tools/package_release.py --from-build --out artifacts",
        "```",
        "",
        "## 未验证项与下一步",
        "",
        "见 `ROUNDS.md` 最新一轮的「未验证」段。任何「编译通过」都不等于「实测通过」。",
        "",
    ]

    text = "\n".join(lines)

    if args.to_stdout:
        print(text)
        return 0

    os.makedirs(os.path.dirname(STATE_PATH), exist_ok=True)
    with open(STATE_PATH, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print(f"已写入 {os.path.relpath(STATE_PATH, REPO_ROOT)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
