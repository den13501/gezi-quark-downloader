#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""GeZi 交接文档一致性校验（零第三方依赖）。

为什么需要：`docs/handoff/LEDGER.md` 是**唯一权威**，但它没人校验。
最常见、也最坑的腐坏方式是「台账里引用的文件已经改名/删除」——
后来人按台账去找 `src/.../Foo.cs`，找不到，只能猜。

本脚本做三件事：
1. 统计台账的四类计数（✅ 完成 / ◐ 部分 / ❌ 未做 / 其它），打印出来；
2. 校验台账与 `docs/handoff/*.md` 里出现的 `src|tests|tools` 路径**是否存在**；
3. 校验 `docs/handoff/` 的核心文件是否齐全。

只读，不修改任何文件。发现问题返回 1（便于挂到打包/提交前），检查通过返回 0。

用法：
    python tools/check_handoff.py
    python tools/check_handoff.py --root .
"""

from __future__ import annotations

import argparse
import os
import re
import sys

for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass

# 台账里出现的路径引用：只校验带已知后缀的，避免把「src/GeZi.Core/Support」这种目录散文当路径。
PATH_RE = re.compile(r"(?<![\w/.-])((?:src|tests|tools)/[\w./\-]+\.(?:cs|py|md|csproj|json))")

REQUIRED_DOCS = ["LEDGER.md", "TASKS.md", "ACCEPTANCE.md", "REDLINES.md", "MEMORY-INDEX.md"]

# 这些行是在**描述历史/提案**（「已迁移到 X」「已不存在」「计划收进 tools/x」），
# 里面出现的旧路径本来就不该存在 —— 不能当成失效引用，否则校验只会刷假警报。
# 判据只能靠上下文关键字：台账是给人读的散文，不是机器格式。
HISTORICAL_MARKERS = ("已迁", "已不存在", "收进", "计划", "提案", "拟", "废弃", "并入", "撤销")


def main() -> int:
    parser = argparse.ArgumentParser(description="交接文档一致性校验")
    parser.add_argument("--root", default=None, help="仓库根目录（默认脚本上一级）")
    args = parser.parse_args()

    root = os.path.abspath(args.root or os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    handoff = os.path.join(root, "docs", "handoff")
    ledger = os.path.join(handoff, "LEDGER.md")

    problems: list[str] = []

    if not os.path.isfile(ledger):
        print("FAIL 找不到台账: " + ledger, file=sys.stderr)
        return 1

    # ---------- 1. 计数 ----------
    text = open(ledger, encoding="utf-8", errors="replace").read()
    rows = re.findall(r"^\|\s*T(\d+)\s*\|(.*)\|\s*$", text, re.MULTILINE)
    counts = {"✅": 0, "◐": 0, "❌": 0, "其它": 0}
    for _num, rest in rows:
        hit = None
        for mark in ("✅", "◐", "❌"):
            if mark in rest:
                hit = mark
                break
        counts[hit or "其它"] += 1

    # 「其它」那 6 条是并入/撤销的历史行（没有状态图标），不算待办。
    open_items = counts["◐"] + counts["❌"]
    print("台账任务行: {0} 条".format(len(rows)), file=sys.stderr)
    print("  完成 ✅ {0} / 部分 ◐ {1} / 未做 ❌ {2} / 其它 {3}".format(
        counts["✅"], counts["◐"], counts["❌"], counts["其它"]), file=sys.stderr)
    print("  仍在待办: {0} 条".format(open_items), file=sys.stderr)

    # ---------- 2. 路径引用 ----------
    md_files = [ledger]
    if os.path.isdir(handoff):
        for name in sorted(os.listdir(handoff)):
            if name.endswith(".md"):
                full = os.path.join(handoff, name)
                if full != ledger:
                    md_files.append(full)

    checked = 0
    missing: dict[str, list[str]] = {}
    for md in md_files:
        body = open(md, encoding="utf-8", errors="replace").read()
        for match in PATH_RE.finditer(body):
            rel = match.group(1).replace("\\", "/")
            # 命中历史/提案关键字的那一行不校验（见 HISTORICAL_MARKERS）
            line_start = body.rfind("\n", 0, match.start()) + 1
            line_end = body.find("\n", match.end())
            if line_end < 0:
                line_end = len(body)
            line = body[line_start:line_end]
            if any(marker in line for marker in HISTORICAL_MARKERS):
                continue
            checked += 1
            full = os.path.join(root, rel.replace("/", os.sep))
            if not os.path.exists(full):
                missing.setdefault(rel, [])
                src = os.path.basename(md)
                if src not in missing[rel]:
                    missing[rel].append(src)

    print("路径引用: 检查 {0} 处，失效 {1} 处".format(checked, len(missing)), file=sys.stderr)
    for rel, where in sorted(missing.items())[:20]:
        problems.append("失效路径 {0}（出现在 {1}）".format(rel, "、".join(where)))
        print("  ✗ " + rel + "  ← " + "、".join(where), file=sys.stderr)

    # ---------- 3. 核心文档 ----------
    for name in REQUIRED_DOCS:
        if not os.path.isfile(os.path.join(handoff, name)):
            problems.append("缺少核心文档 docs/handoff/" + name)
            print("  ✗ 缺少 docs/handoff/" + name, file=sys.stderr)

    if problems:
        print("FAIL 交接文档有 {0} 处问题（见上）".format(len(problems)), file=sys.stderr)
        return 1

    print("OK 交接文档一致（{0} 个文档，{1} 处路径引用全部存在）".format(len(md_files), checked),
          file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
