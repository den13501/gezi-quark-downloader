#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""参数门禁（T62）：改了并发/超时/阈值这类数字，却没动自检，就不许打包。

为什么要有它：43 轮历史里 24 轮停在「只声称未验证」，其中大多数改的就是参数。
参数改动没有断言守护时，回归只能靠用户再发一个诊断包。

用法：
    python tools/param_gate.py                 # 对比 HEAD 与上一个 tag（或 HEAD~1）
    python tools/param_gate.py --base origin/main
    python tools/param_gate.py --strict        # 有命中就 exit 1（CI 用）
    python tools/param_gate.py --quiet

判定：
- 只扫 `src/**/*.cs` 的新增行；
- 命中「参数模式」：`const int/long/double ... = 数字`、`= 数字;` 出现在已知参数文件里、
  或行内含 并发/超时/阈值/Timeout/Concurrency/Seconds/Bytes 且带数字；
- 若同一次对比里 `tests/` 有改动 → 视为带了断言，放行；
- 否则列出命中行；默认只告警（exit 0），`--strict` 时 exit 1。
"""

import argparse
import re
import subprocess
import sys

PARAM_FILES = (
    "DownloadSizing.cs",
    "ChunkSplitter.cs",
    "Settings.cs",
    "FusionDownloader.cs",
    "ConcurrentStream.cs",
    "DownloadService.cs",
    "ThreadAllocator.cs",
    "LinkLifetime.cs",
)

PARAM_WORDS = re.compile(
    r"(并发|超时|阈值|重试|冷却|Timeout|Concurrency|Seconds|Millis|Bytes|Interval|Threshold|Retry|Cap)",
    re.IGNORECASE,
)
NUMBER = re.compile(r"\b\d+(?:\.\d+)?\b")
CONST_DECL = re.compile(r"\bconst\s+(?:int|long|double|float)\b")


def git(*args):
    return subprocess.run(
        ["git"] + list(args), capture_output=True, text=True, encoding="utf-8", errors="replace"
    )


def pick_base(explicit):
    if explicit:
        return explicit
    tag = git("describe", "--tags", "--abbrev=0")
    if tag.returncode == 0 and tag.stdout.strip():
        return tag.stdout.strip()
    return "HEAD~1"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default=None)
    ap.add_argument("--strict", action="store_true")
    ap.add_argument("--quiet", action="store_true")
    ns = ap.parse_args()

    base = pick_base(ns.base)
    diff = git("diff", "--unified=0", base, "HEAD", "--", "src", "tests")
    if diff.returncode != 0:
        print("param_gate: git diff 失败，跳过（%s）" % diff.stderr.strip()[:200])
        return 0

    hits, tests_touched, current = [], False, None
    for line in diff.stdout.splitlines():
        if line.startswith("+++ b/"):
            current = line[6:].strip()
            if current.startswith("tests/"):
                tests_touched = True
            continue
        if not line.startswith("+") or line.startswith("+++"):
            continue
        if not current or not current.endswith(".cs"):
            continue
        body = line[1:].strip()
        if not body or body.startswith("//") or body.startswith("///"):
            continue

        name = current.rsplit("/", 1)[-1]
        looks_param = bool(CONST_DECL.search(body)) or (
            name in PARAM_FILES and PARAM_WORDS.search(body) and NUMBER.search(body)
        )
        if looks_param and NUMBER.search(body):
            hits.append((current, body[:140]))

    if ns.quiet and not hits:
        return 0

    if not hits:
        print("param_gate: %s..HEAD 没有参数改动。" % base)
        return 0

    if tests_touched:
        print("param_gate: %s..HEAD 有参数改动，且 tests/ 同时有改动 —— 视为带断言，放行。" % base)
        for path, text in hits:
            print("  · %s: %s" % (path, text))
        return 0

    print("param_gate: %s..HEAD 改了参数但没有对应自检改动（%d 处）：" % (base, len(hits)))
    for path, text in hits:
        print("  · %s: %s" % (path, text))
    print("  规矩：改并发/超时/阈值必须带断言或对照数据（LEDGER T62）。")
    return 1 if ns.strict else 0


if __name__ == "__main__":
    sys.exit(main())
