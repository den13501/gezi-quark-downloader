#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""GeZi 空 catch 审计（零第三方依赖，只用标准库）。

扫描 src/**/*.cs，找出「空 catch」——花括号里除空白/分号外没有任何语句，
且 catch 本体与紧邻上一行都没有注释说明的块。输出 CSV：

    file,line,method,context_before,context_after,catch

同时向 stderr 打印统计：总数、按目录分组、出现最多的 N 个方法。
默认把 CSV 打到 stdout，可用 --out 写文件；脚本只读源码，不修改任何 .cs，
可重复运行，正常结束始终返回 0。

用法：
    python tools/audit_empty_catch.py
    python tools/audit_empty_catch.py --out empty-catch.csv
    python tools/audit_empty_catch.py --root . --context 1 --top 10
"""

from __future__ import annotations

import argparse
import csv
import json
import os
import re
import sys
from collections import Counter
from dataclasses import dataclass

# 控制台编码兜底：Windows 的 cp936 打中文会乱码，统一切 UTF-8。
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass

CONTROL_KEYWORDS = {
    "if", "for", "foreach", "while", "switch", "using", "lock", "catch",
    "try", "else", "do", "checked", "unchecked", "fixed", "when", "finally",
    "namespace", "class", "struct", "interface", "record", "enum",
}

CATCH_RE = re.compile(r"\bcatch\b")
TYPE_RE = re.compile(r"\b(class|struct|interface|record|enum|namespace)\s+([A-Za-z_]\w*)")
METHOD_RE = re.compile(
    r"([A-Za-z_]\w*)\s*(?:<[^<>{}]*>)?\s*\([^;{}]*\)\s*$"
)
PROPERTY_RE = re.compile(r"([A-Za-z_]\w*)\s*$")


@dataclass
class Scope:
    kind: str          # method / type / property / block
    name: str
    start: int         # '{' 的偏移
    end: int = -1      # '}' 的偏移
    depth: int = 0


def strip_comments_and_strings(text: str) -> str:
    """把注释与字符串/字符字面量内容替换成空格，保留换行与字符偏移。

    这样后续的括号匹配不会被字符串里的 { } 或注释里的 catch 干扰。
    """
    out = list(text)
    i, n = 0, len(text)
    state = "code"
    verbatim = False

    def blank(pos: int) -> None:
        if 0 <= pos < n and text[pos] != "\n":
            out[pos] = " "

    while i < n:
        c = text[i]
        if state == "code":
            if c == "/" and i + 1 < n and text[i + 1] == "/":
                state = "line_comment"
                blank(i)
                blank(i + 1)
                i += 2
                continue
            if c == "/" and i + 1 < n and text[i + 1] == "*":
                state = "block_comment"
                blank(i)
                blank(i + 1)
                i += 2
                continue
            if c == "@" and i + 1 < n and text[i + 1] == '"':
                state = "string"
                verbatim = True
                blank(i)
                blank(i + 1)
                i += 2
                continue
            if c == '"':
                state = "string"
                verbatim = False
                blank(i)
                i += 1
                continue
            if c == "'":
                state = "char"
                blank(i)
                i += 1
                continue
            i += 1
            continue

        if state == "line_comment":
            if c == "\n":
                state = "code"
            else:
                blank(i)
            i += 1
            continue

        if state == "block_comment":
            if c == "*" and i + 1 < n and text[i + 1] == "/":
                blank(i)
                blank(i + 1)
                state = "code"
                i += 2
                continue
            blank(i)
            i += 1
            continue

        if state == "char":
            if c == "\\":
                blank(i)
                if i + 1 < n:
                    blank(i + 1)
                    i += 2
                else:
                    i += 1
                continue
            if c == "'":
                state = "code"
            blank(i)
            i += 1
            continue

        # state == "string"
        if verbatim:
            if c == '"' and i + 1 < n and text[i + 1] == '"':
                blank(i)
                blank(i + 1)
                i += 2
                continue
            if c == '"':
                state = "code"
                blank(i)
                i += 1
                continue
        else:
            if c == "\\":
                blank(i)
                if i + 1 < n:
                    blank(i + 1)
                    i += 2
                else:
                    i += 1
                continue
            if c == '"':
                state = "code"
                blank(i)
                i += 1
                continue
        blank(i)
        i += 1

    return "".join(out)


def classify_header(header: str) -> tuple[str, str]:
    """根据 '{' 前面的声明头判断作用域类型与名字。"""
    h = " ".join(header.split())
    if not h:
        return ("block", "")

    # 去掉特性 [JsonIgnore] 之类的前缀
    h = re.sub(r"^(?:\[[^\]]*\]\s*)+", "", h)

    # 去掉 where 约束（约束里可能有 new()，会被误认成方法）
    where = re.search(r"\bwhere\b", h)
    if where:
        h = h[:where.start()].rstrip()

    # 去掉构造函数初始化器 : base(...) / : this(...)
    h = re.sub(r":\s*(?:base|this)\s*\([^)]*\)\s*$", "", h).rstrip()

    # 类型/命名空间：先判断，避免 "class Foo" 里的 Foo 被当成属性
    m_type = TYPE_RE.search(h)
    if m_type:
        return ("type", m_type.group(2))

    first = re.match(r"([A-Za-z_]\w*)", h)
    first_word = first.group(1) if first else ""

    # 控制流 / 访问器 / using 等：不是方法
    if first_word in CONTROL_KEYWORDS:
        return ("block", "")
    if first_word in ("get", "set", "add", "remove", "init"):
        return ("block", "")

    # 方法/构造函数：最后一个标识符紧跟 (...)（可有泛型参数）
    if "(" in h:
        m_method = METHOD_RE.search(h)
        if m_method:
            name = m_method.group(1)
            if name not in ("base", "this", "new"):
                return ("method", name)
        return ("block", "")

    # 属性/事件：没有圆括号，取最后一个标识符
    m_prop = PROPERTY_RE.search(h)
    if m_prop:
        name = m_prop.group(1)
        if name not in ("get", "set", "add", "remove", "init", "new"):
            return ("property", name)
    return ("block", "")


def build_scopes(clean: str) -> list[Scope]:
    """扫描清洗后的文本，记录每个花括号块的作用域类型、名字与范围。"""
    scopes: list[Scope] = []
    stack: list[int] = []
    header_start = 0

    for i, ch in enumerate(clean):
        if ch == "{":
            kind, name = classify_header(clean[header_start:i])
            scopes.append(Scope(kind=kind, name=name, start=i, depth=len(stack)))
            stack.append(len(scopes) - 1)
            header_start = i + 1
        elif ch == "}":
            if stack:
                scopes[stack.pop()].end = i
            header_start = i + 1
        elif ch == ";":
            header_start = i + 1

    return scopes


def scope_name_for(scopes: list[Scope], offset: int) -> str:
    """找包含 offset 的最内层方法；没有方法就退到属性/类型。"""
    best_method: Scope | None = None
    best_other: Scope | None = None
    for sc in scopes:
        if sc.start >= offset or (sc.end != -1 and sc.end <= offset):
            continue
        if sc.kind == "method":
            if best_method is None or sc.start > best_method.start:
                best_method = sc
        elif sc.kind in ("property", "type"):
            if best_other is None or sc.start > best_other.start:
                best_other = sc
    if best_method is not None:
        return best_method.name
    if best_other is not None:
        return best_other.name
    return "(top-level)"


def has_comment(text: str, start: int, end: int) -> bool:
    """catch 本体里是否有注释（此时 body_clean 为空，// 只可能是注释）。"""
    body = text[start:end]
    return "//" in body or "/*" in body


def previous_line_is_comment(lines: list[str], line_no: int) -> bool:
    """line_no 是 1-based 的 catch 行；检查它上面最近的非空行是不是注释。"""
    i = line_no - 2
    while i >= 0:
        stripped = lines[i].strip()
        if not stripped:
            i -= 1
            continue
        return stripped.startswith("//") or stripped.startswith("/*") or stripped.startswith("*")
    return False


def match_paren(clean: str, open_pos: int) -> int:
    """返回与 open_pos 处 '(' 匹配的 ')' 位置，找不到返回 -1。"""
    depth = 0
    for i in range(open_pos, len(clean)):
        if clean[i] == "(":
            depth += 1
        elif clean[i] == ")":
            depth -= 1
            if depth == 0:
                return i
    return -1


def find_catch_block(clean: str, pos: int) -> tuple[int, int] | None:
    """从 catch 关键字之后找到块的 '{' 与匹配的 '}'，返回 (open, close)。"""
    i = pos
    n = len(clean)

    def skip_ws(j: int) -> int:
        while j < n and clean[j].isspace():
            j += 1
        return j

    i = skip_ws(i)
    if i < n and clean[i] == "(":
        close_paren = match_paren(clean, i)
        if close_paren < 0:
            return None
        i = skip_ws(close_paren + 1)

    # 异常过滤器 catch (...) when (...)
    while re.match(r"when\b", clean[i:]):
        i = skip_ws(i + 4)
        if i < n and clean[i] == "(":
            close_paren = match_paren(clean, i)
            if close_paren < 0:
                return None
            i = skip_ws(close_paren + 1)
        else:
            break

    if i >= n or clean[i] != "{":
        return None
    open_pos = i

    depth = 0
    for j in range(open_pos, n):
        if clean[j] == "{":
            depth += 1
        elif clean[j] == "}":
            depth -= 1
            if depth == 0:
                return (open_pos, j)
    return None


def line_of(text: str, offset: int) -> int:
    return text.count("\n", 0, offset) + 1


def clip(line: str, limit: int = 300) -> str:
    line = line.rstrip("\r\n")
    if len(line) > limit:
        return line[:limit] + "…"
    return line


def audit_file(path: str, rel: str, context: int) -> list[dict[str, str]]:
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        text = f.read()

    clean = strip_comments_and_strings(text)
    lines = text.splitlines()
    scopes = build_scopes(clean)
    rows: list[dict[str, str]] = []

    for m in CATCH_RE.finditer(clean):
        pos = m.start()
        block = find_catch_block(clean, m.end())
        if block is None:
            continue
        open_pos, close_pos = block

        body_clean = clean[open_pos + 1:close_pos]
        if body_clean.strip(" \t\r\n;") != "":
            continue  # 有语句：不是空 catch

        if has_comment(text, open_pos + 1, close_pos):
            continue  # 块内有注释：视为已说明

        line_no = line_of(text, pos)
        if previous_line_is_comment(lines, line_no):
            continue  # 紧邻上一行是注释：视为已说明

        end_line = line_of(text, close_pos)
        context = max(1, context)
        before_lines = lines[max(0, line_no - 1 - context):line_no - 1]
        after_lines = lines[end_line:end_line + context]
        before = " / ".join(clip(x) for x in before_lines)
        after = " / ".join(clip(x) for x in after_lines)

        # catch 头部原文（从 catch 到 '{'），多行压成一行
        head = " ".join(text[pos:open_pos].split())

        rows.append({
            "file": rel,
            "line": str(line_no),
            "method": scope_name_for(scopes, pos),
            "context_before": before,
            "context_after": after,
            "catch": head,
        })

    return rows


def collect_files(root: str) -> list[str]:
    files: list[str] = []
    src = os.path.join(root, "src")
    for base, dirs, names in os.walk(src):
        dirs[:] = sorted(d for d in dirs if d not in ("bin", "obj", ".vs"))
        for name in sorted(names):
            if name.endswith(".cs"):
                files.append(os.path.join(base, name))
    return files


def main() -> int:
    parser = argparse.ArgumentParser(description="扫描 src/**/*.cs 的空 catch")
    parser.add_argument("--root", default=None,
                        help="仓库根目录（默认取脚本所在目录的上一级）")
    parser.add_argument("--out", default=None,
                        help="CSV 输出路径（默认写 stdout）")
    parser.add_argument("--context", type=int, default=1,
                        help="前后各保留多少行上下文（默认 1；取值 >1 时用 \" / \" 连接）")
    parser.add_argument("--top", type=int, default=10,
                        help="统计出现最多的 N 个方法（默认 10）")
    # 2026-12-04：门禁模式。空 catch 是「静默失败」的源头，但批到 400 多处时
    # 一次性全改既不可能也不安全。折中：**冻结基线，只禁止新增**。
    parser.add_argument("--check", action="store_true",
                        help="与基线比较；总数变多就返回 1（用于打包/提交前门禁）")
    parser.add_argument("--update-baseline", action="store_true",
                        help="把当前统计写成新基线（只在确实清理了空 catch 后手动跑）")
    parser.add_argument("--baseline", default=None,
                        help="基线文件路径（默认 tools/empty_catch_baseline.json）")
    args = parser.parse_args()

    root = args.root or os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    files = collect_files(root)
    if not files:
        print("ERROR 没找到任何 .cs 文件: " + os.path.join(root, "src"), file=sys.stderr)
        return 0

    rows: list[dict[str, str]] = []
    for path in files:
        rel = os.path.relpath(path, root).replace("\\", "/")
        rows.extend(audit_file(path, rel, max(0, args.context)))

    rows.sort(key=lambda r: (r["file"], int(r["line"])))

    fieldnames = ["file", "line", "method", "context_before", "context_after", "catch"]
    if args.out:
        out_path = os.path.abspath(args.out)
        os.makedirs(os.path.dirname(out_path) or ".", exist_ok=True)
        with open(out_path, "w", encoding="utf-8-sig", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=fieldnames)
            writer.writeheader()
            writer.writerows(rows)
    else:
        try:
            sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        except (AttributeError, ValueError):
            pass
        writer = csv.DictWriter(sys.stdout, fieldnames=fieldnames, lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)

    by_dir = Counter()
    for r in rows:
        parts = r["file"].split("/")
        key = "/".join(parts[:2]) if len(parts) >= 2 else r["file"]
        by_dir[key] += 1

    by_method = Counter(r["method"] for r in rows)

    print("扫描文件: {0}".format(len(files)), file=sys.stderr)
    print("空 catch（无日志、无注释说明）: {0}".format(len(rows)), file=sys.stderr)
    print("按目录:", file=sys.stderr)
    for key, count in by_dir.most_common():
        print("  {0}\t{1}".format(key, count), file=sys.stderr)
    print("出现最多的 {0} 个方法:".format(args.top), file=sys.stderr)
    for name, count in by_method.most_common(args.top):
        print("  {0}\t{1}".format(name, count), file=sys.stderr)
    if args.out:
        print("CSV: " + os.path.abspath(args.out), file=sys.stderr)

    # ---------- 基线门禁 ----------
    baseline_path = os.path.abspath(args.baseline or os.path.join(
        os.path.dirname(os.path.abspath(__file__)), "empty_catch_baseline.json"))
    current_by_file: dict[str, int] = {}
    for r in rows:
        current_by_file[r["file"]] = current_by_file.get(r["file"], 0) + 1
    current = {"total": len(rows), "by_file": current_by_file}

    if args.update_baseline:
        with open(baseline_path, "w", encoding="utf-8", newline="") as f:
            json.dump(current, f, ensure_ascii=False, indent=1, sort_keys=True)
            f.write("\n")
        print("基线已更新: {0}（空 catch {1} 处）".format(baseline_path, len(rows)),
              file=sys.stderr)
        return 0

    if args.check:
        try:
            with open(baseline_path, encoding="utf-8") as f:
                base = json.load(f)
        except Exception as exc:
            print("WARN 读不到基线（{0}），跳过门禁；用 --update-baseline 生成".format(exc),
                  file=sys.stderr)
            return 0

        base_total = int(base.get("total", 0))
        base_by_file = base.get("by_file", {}) or {}
        new_spots = []
        for path, count in sorted(current_by_file.items()):
            grew = count - int(base_by_file.get(path, 0))
            if grew > 0:
                new_spots.append((path, grew, count, int(base_by_file.get(path, 0))))

        if len(rows) > base_total or new_spots:
            print("FAIL 空 catch 增加：基线 {0} 处，现在 {1} 处".format(base_total, len(rows)),
                  file=sys.stderr)
            for path, grew, count, before in new_spots[:20]:
                print("  +{0}  {1}  （{2} → {3}）".format(grew, path, before, count),
                      file=sys.stderr)
            print("请给新 catch 加日志或一句「为什么可以静默」的注释；"
                  "确实要接受就先跑 --update-baseline。", file=sys.stderr)
            return 1

        print("OK 空 catch {0} 处，未超过基线 {1} 处".format(len(rows), base_total),
              file=sys.stderr)
        return 0

    return 0


if __name__ == "__main__":
    sys.exit(main())
