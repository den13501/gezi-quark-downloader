#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""GeZi 发布打包（零第三方依赖，只用标准库）。

做四件事，对应优化方案里「可交付」那道门：
  1. 只打包白名单文件，绝不把源码/测试/临时产物带进发布包；
  2. 随包带 LICENSE 与 THIRD-PARTY-NOTICES.md（GPL 合规）；
  3. 生成 SHA256SUMS.txt 与 <zip>.sha256（可复核来源）；
  4. 生成 CycloneDX 1.5 的 sbom.json（组件 + 哈希）。

用法：
    python tools/package_release.py --from-build --out artifacts
    python tools/package_release.py --from-dir src/GeZi/bin/Release/net48 --out dist

退出码：0 = 成功；1 = 关键文件缺失或出错。
"""

from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import os
import re
import shutil
import sys
import time
import zipfile

# ---------------------------------------------------------------------------
# 控制台编码兜底。
# GitHub Actions 的 Windows runner 默认 stdout 是 cp1252，打一行中文日志就会
# 抛 UnicodeEncodeError 直接 exit 1（本地中文系统多为 GBK，同样可能缺字）。
# 这里统一把两个流切到 UTF-8；重定向成非 TextIOWrapper 时没有 reconfigure，
# 吞掉异常即可。
# ---------------------------------------------------------------------------
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass

# ---------------------------------------------------------------------------
# 白名单：发布包里**只允许**出现这些文件。
# 新增原生依赖时，这里必须同步（libssl/libcrypto 是 TLS 桥接用的，见 GeZi.Core.csproj）。
# ---------------------------------------------------------------------------
REQUIRED_BINARIES = [
    "GeZi-download.exe",
    "GeZi-download.exe.config",
    # 🚨 五层架构（2026-10-24 重构）之后的**全部托管程序集**。
    # 原来这里只列了 GeZi.Core.dll —— 而 GeZi.exe 现在依赖另外三个：
    #   GeZi.Application / GeZi.DownloadEngine / GeZi.Providers
    # 少任何一个都会在启动瞬间抛 FileNotFoundException，
    # 而打包脚本**不会报错**（它只检查列表里的文件在不在）。
    "GeZi.Core.dll",
    "GeZi.Application.dll",
    "GeZi.DownloadEngine.dll",
    "GeZi.Providers.dll",
]

# 🚨🚨 2026-11-21：h2 传输层依赖，**必须打进包**。
#
# 漏掉它们的后果是「包能启动、点下载就崩」：
#   分片 0 发生致命错误，未能加载文件或程序集
#   "System.Net.Http.WinHttpHandler, Version=4.0.5.0" 或它的某一个依赖项。
# 用户看到的是「写盘失败」，完全指不到真正原因。
#
# 为什么以前没在列表里：h2 是 2026-11-21 才默认开启的，之前 GEZI_H2=1 只在作者本地跑，
# bin 目录里有这些 DLL，所以「作者机上一切正常」。一旦别人拿到包、h2 走默认开启，
# 就必然踩空。四行 assemblyBinding 早就写在 exe.config 里，白名单却没人同步。
#
# ⚠️ 以后往 exe.config 加 bindingRedirect，这个列表必须同步 ——
#    下面 build_stage 里的 check_binding_targets 会硬性拦截漏配。
H2_DEPENDENCIES = [
    "System.Net.Http.WinHttpHandler.dll",
    "System.Buffers.dll",
    "System.Memory.dll",
    "System.Numerics.Vectors.dll",
    "System.Runtime.CompilerServices.Unsafe.dll",
]

OPTIONAL_BINARIES = [
    # 原生依赖（扫码登录 TLS 桥接 + VC 运行库）
    "libssl-3-x64.dll",
    "libcrypto-3-x64.dll",
    "vcruntime140.dll",
    "vcruntime140_1.dll",
    # 二维码解码（Apache-2.0，见 THIRD-PARTY-NOTICES.md）
    "zxing.dll",
    # 多网盘内嵌登录（Microsoft.Web.WebView2，MIT）。
    # 只随包带托管 DLL 与 loader，**不打包 Runtime** ——
    # 运行时缺失时程序会自动降级到手动粘贴（见 WebView2Runtime）。
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.Wpf.dll",
    "WebView2Loader.dll",
]

# 🚨🚨 2026-11-04：**发布包不再带 PDB**。
#
# 原来这里列了 PDB，理由是「便于用户回报崩溃栈」。但实测打包后审计发现：
#   PDB 里有一段 SourceLink 的 JSON：
#     {"documents":{"C:\\Users\\<用户名>\\Desktop\\...\\repo\\*":
#                    "https://raw.githubusercontent.com/..."}}
#   **它是磁盘上的真实绝对路径**，会把编译机的用户名和目录结构一起发给用户。
#
# 为什么 PathMap 挡不住：
#   PathMap 改的是「编译期写进 PDB 的文档路径」，
#   而 SourceLink 的 documents 表是**另外生成的**（键 = 源码在磁盘上的位置），
#   两者不是同一份数据。实测加了解决方案级 PathMap + 完整 Rebuild，
#   documents 表里依然是 C:\\Users\\dove\\... —— 挡不住。
#
# 权衡：不带 PDB 后，用户回报的崩溃栈会少行号。
# 但**隐私 > 调试便利** —— 用户名和目录结构属于用户信息，不该进发布包。
# 需要符号时，作者本地的 bin 目录里一直都有（.pdb 只是不打进 zip）。
SYMBOL_FILES = []

DOC_FILES = [
    "LICENSE",
    "THIRD-PARTY-NOTICES.md",
    "README.md",
    "RELEASE-2.4.5.md",
    "SECURITY-AUDIT.md",
]

# ---------------------------------------------------------------------------
# 🚨🚨 zip 内的顶层目录名（2026-11-15 用户拍板，**从今往后所有发布包都用这个结构**）。
#
# 用户原话：「写一下记忆你要记住从今以后的打包文件都要是这个结构」。
#
# 结构：解压出来是一个 **GeZi/** 文件夹，exe / dll / LICENSE 等全部在它里面。
# 之前是「散文件直接铺在 zip 根目录」—— 用户解压时会满地散开、还容易和
# 用户自己别的文件混在一起；带一层文件夹更干净、也更像正经软件包。
#
# ⚠️ 注意：**只有 zip 内部路径带前缀**，落到 out 目录的 SHA256SUMS.txt 里
#    仍然是**裸文件名**（不带 GeZi/）。这样用户进到 GeZi/ 目录后可以直接
#    `sha256sum -c SHA256SUMS.txt` 校验，与用户已经验收过的那份包保持一致。
# ---------------------------------------------------------------------------
TOP_LEVEL_DIR = "GeZi"


def log(msg: str) -> None:
    print(msg, flush=True)


def sha256_of(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def read_version(repo_root: str) -> str:
    """从 src/GeZi/GeZi.csproj 读 <Version>，保持包名与程序集版本一致（第 4 段转为 -zh-Hant.N）。"""
    csproj = os.path.join(repo_root, "src", "GeZi", "GeZi.csproj")
    try:
        with open(csproj, "r", encoding="utf-8-sig") as f:
            text = f.read()
    except OSError:
        return "0.0.0"
    m = re.search(r"<Version>\s*([^<\s]+)\s*</Version>", text)
    if not m:
        return "0.0.0"
    raw = m.group(1)
    parts = raw.split(".")
    if len(parts) == 4 and parts[3].isdigit() and int(parts[3]) > 0:
        return ".".join(parts[:3]) + "-zh-Hant." + parts[3]
    return raw


def collect(stage_files: dict[str, str], src: str, name: str, required: bool) -> bool:
    path = os.path.join(src, name)
    if os.path.isfile(path):
        stage_files[name] = path
        return True
    if required:
        log("ERROR 缺少必需文件: " + name + "  (" + src + ")")
        return False
    log("WARN  跳过可选文件（不存在）: " + name)
    return True


# .NET Framework 自带、不需要随包分发的程序集。
# 只有出现在这个集合里才会被 bindingRedirect 校验放行。
FRAMEWORK_ASSEMBLIES = {
    "System.Net.Http",
    "System.Runtime",
    "System.Runtime.Serialization",
    "System.ServiceModel",
    "mscorlib",
    "System",
    "System.Core",
    "System.Xml",
    "System.Web",
    "System.Windows.Forms",
    "PresentationFramework",
    "PresentationCore",
    "WindowsBase",
}


def check_binding_targets(config_path: str, staged_names: set[str]) -> list[str]:
    """返回「exe.config 里声明了、但包里没有」的程序集文件名列表。

    只校验 ``<assemblyBinding>`` 段内的 ``<assemblyIdentity name="...">``。
    框架自带程序集（见 ``FRAMEWORK_ASSEMBLIES``）不参与校验 ——
    它们由 .NET Framework 提供，不该进发布包。
    """
    try:
        with open(config_path, "r", encoding="utf-8-sig") as f:
            text = f.read()
    except OSError:
        return []

    marker = "<assemblyBinding"
    idx = text.find(marker)
    if idx < 0:
        return []

    missing: list[str] = []
    for m in re.finditer(r'<assemblyIdentity[^>]*\bname="([^"]+)"', text[idx:]):
        name = m.group(1).strip()
        if not name or name in FRAMEWORK_ASSEMBLIES:
            continue
        dll = name if name.lower().endswith(".dll") else name + ".dll"
        if dll not in staged_names and dll not in missing:
            missing.append(dll)
    return missing


def build_sbom(version: str, staged: list[str]) -> dict:
    """最小可用的 CycloneDX 1.5 SBOM：主程序 + 每个随包二进制。"""
    components = []
    for name in staged:
        lower = name.lower()
        if lower.endswith(".dll") or lower.endswith(".exe"):
            comp = {
                "type": "application" if lower.startswith("gezi") else "library",
                "name": name,
                "version": version if lower.startswith("gezi") else "bundled",
            }
            components.append(comp)
    return {
        "bomFormat": "CycloneDX",
        "specVersion": "1.5",
        "version": 1,
        "metadata": {
            "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "component": {
                "type": "application",
                "name": "GeZi",
                "version": version,
                "licenses": [{"license": {"id": "AGPL-3.0-or-later"}}],
            },
        },
        "components": components,
    }


def verify_zip_package(zip_path: str, stage_files: dict, prefix: str, out_dir: str) -> None:
    """包内清单与时间戳自检（2026-12-04，T01）。

    zip 是发布物，漏文件/多文件是最难发现的一类问题：用户装完以为「改了没生效」，
    实际是包里少了一个 dll。时间戳同理 —— zip 是 DOS 2 秒粒度，差 1 秒正常，
    差 20 秒说明打进去的是旧文件。

    任何一条不满足都直接失败（退出码非 0），不产出「看起来成功」的包。
    """
    expected = set(prefix + os.path.basename(p) for p in stage_files.values())
    expected.add(prefix)  # 显式目录条目
    for extra in ("SHA256SUMS.txt", "sbom.json"):
        expected.add(prefix + extra)

    with zipfile.ZipFile(zip_path) as z:
        names = set(z.namelist())
        missing = expected - names
        extra_names = names - expected
        if missing:
            raise SystemExit("包内缺少文件: " + ", ".join(sorted(missing)))
        if extra_names:
            raise SystemExit("包内多出文件: " + ", ".join(sorted(extra_names)))

        bad = []
        for name in sorted(names):
            if not name.lower().endswith((".exe", ".dll", ".config")):
                continue
            src = stage_files.get(os.path.basename(name))
            if not src or not os.path.isfile(src):
                continue
            zi = z.getinfo(name)
            # DOS 时间按本地时区解释；mktime 用结构体，末位夏令时标记留 -1 让系统判断
            zip_ts = time.mktime(zi.date_time + (0, 0, -1))
            src_ts = os.path.getmtime(src)
            if abs(zip_ts - src_ts) > 2:
                bad.append("%s（包内 %s / 源 %s）" % (
                    name,
                    time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(zip_ts)),
                    time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(src_ts))))
        if bad:
            raise SystemExit("包内时间戳与源文件相差超过 2 秒:\n" + "\n".join(bad[:10]))

    print("包内清单与时间戳自检通过（%d 项）" % len(expected))


def run_repo_health_checks(repo_root: str, strict: bool = True) -> list:
    """跑仓库自检脚本；默认**拦包**（失败即非 0 退出）。

    这两个脚本本来就能独立运行，放在打包流程里是为了**确保每次发布都被看一眼**：
    空 catch 增加了、台账引用的文件改名了 —— 这两类腐坏如果没人看，
    下次排查就会照着错的线索走。

    2026-12-05：从「只告警」改成「默认硬失败」。理由：只告警等于没检查 ——
    我从 12-04 到 12-05 出了十几个包，每次都是一边警告一边产出发布物，
    警告在滚动输出里根本看不见。确需应急出包时用 --allow-health-warnings。
    """
    import subprocess as _sp

    checks = [
        ("空 catch 门禁", "audit_empty_catch.py", ["--check"]),
        ("交接文档一致性", "check_handoff.py", []),
    ]
    failed = []
    for name, script, extra in checks:
        path = os.path.join(repo_root, "tools", script)
        if not os.path.isfile(path):
            continue
        try:
            proc = _sp.run(
                [sys.executable, path] + extra,
                cwd=repo_root, capture_output=True, text=True,
                encoding="utf-8", errors="replace", timeout=120)
            tail = ""
            if proc.stderr:
                lines = [ln for ln in proc.stderr.strip().splitlines() if ln.strip()]
                tail = lines[-1] if lines else ""
            if proc.returncode == 0:
                log("{0}：通过（{1}）".format(name, tail))
            else:
                log("{0}：未通过 —— {1}".format(name, tail))
                failed.append(name)
        except Exception as exc:  # noqa: BLE001 - 体检脚本自身崩溃也要能让发布继续（除非 strict）
            log("{0}：跑不起来（{1}）".format(name, exc))
            failed.append(name)

    if failed and strict:
        log("FAIL 仓库体检未通过：" + "、".join(failed)
            + "（确需出包请加 --allow-health-warnings，并在发布说明里写清原因）")
        raise SystemExit(1)
    return failed


def main() -> int:
    parser = argparse.ArgumentParser(description="打包 GeZi 发布产物")
    parser.add_argument("--from-build", action="store_true",
                        help="使用默认构建输出 src/GeZi/bin/Release/net48")
    parser.add_argument("--from-dir", default=None,
                        help="显式指定构建输出目录")
    parser.add_argument("--out", default="artifacts", help="输出目录（默认 artifacts）")
    parser.add_argument("--no-zip", action="store_true", help="只生成清单，不打包 zip")
    parser.add_argument("--allow-health-warnings", action="store_true",
                        help="仓库体检未通过也照常出包（应急用，发布说明里要写清原因）")
    args = parser.parse_args()

    repo_root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    src = args.from_dir or os.path.join(repo_root, "src", "GeZi", "bin", "Release", "net48")

    if not os.path.isdir(src):
        log("ERROR 构建输出目录不存在: " + src)
        log("       先执行: dotnet build GeZi.slnx -c Release")
        return 1

    stage_files: dict[str, str] = {}
    ok = True

    for name in REQUIRED_BINARIES:
        ok &= collect(stage_files, src, name, required=True)
    for name in H2_DEPENDENCIES:
        ok &= collect(stage_files, src, name, required=True)
    for name in OPTIONAL_BINARIES + SYMBOL_FILES:
        ok &= collect(stage_files, src, name, required=False)
    for name in DOC_FILES:
        ok &= collect(stage_files, repo_root, name, required=False)

    if not ok:
        return 1

    # 🚨 2026-12-03（T01）：产物必须比源码新。
    # 2026-11-21 的教训：白名单补了 h2 依赖，但打出来的包还是旧的 ——
    # 因为脚本只看「文件在不在」，不看「是不是这次构建的」。用户装到旧包，
    # 报的错和修复前一样，于是又被当成"没修好"。
    stale = []
    newest_src = 0.0
    src_tree = os.path.join(repo_root, "src")
    for root, dirs, files in os.walk(src_tree):
        low = root.replace("/", os.sep).lower()
        if os.sep + "bin" in low or os.sep + "obj" in low:
            continue
        for fn in files:
            if fn.endswith((".cs", ".xaml", ".csproj", ".config", ".manifest")):
                try:
                    newest_src = max(newest_src, os.path.getmtime(os.path.join(root, fn)))
                except OSError:
                    pass
    if newest_src > 0:
        for name, path in stage_files.items():
            low = name.lower()
            if not low.startswith("gezi"):
                continue
            if low.endswith((".pdb", ".xml", ".md")):
                continue
            try:
                if os.path.getmtime(path) + 1 < newest_src:
                    stale.append(name)
            except OSError:
                stale.append(name)
    if stale:
        log("ERROR 以下产物比源码旧，说明用的是上次构建的 bin，不是这次编译的结果：")
        for name in stale[:12]:
            log("        " + name)
        log("       先重新构建（dotnet build GeZi.slnx -c Release -t:Rebuild），再打包。")
        return 1

    # 2026-12-04（T62）：参数门禁 —— 改了并发/超时/阈值却没有对应自检改动时给出告警。
    # 只告警不拦：真正拦下来会把「先改参数、下一轮补断言」这种正常节奏也堵死；
    # CI 里用 `python tools/param_gate.py --strict` 自己升级成硬门禁。
    try:
        import subprocess as _sp
        gate = _sp.run([sys.executable, os.path.join(repo_root, "tools", "param_gate.py"), "--quiet"],
                       capture_output=True, text=True)
        if gate.returncode != 0:
            log("WARN 参数门禁：本次相对上个 tag 改了参数但没有自检改动。")
            for line in (gate.stdout or "").splitlines()[:8]:
                log("        " + line)
    except Exception as exc:  # 门禁自己出错不能拖垮打包
        log("WARN 参数门禁未执行：" + str(exc))

    # 🚨 硬校验：exe.config 里每一条 bindingRedirect，对应的 DLL 都必须在包里。
    #
    # 2026-11-21 的教训：h2 传输层（WinHttpHandler + 4 个 System.* 依赖）默认开启，
    # exe.config 里四条 assemblyBinding 早就写好了，白名单却没同步 ——
    # 打出来的包能启动、能登录、能浏览，一点下载就报
    # 「未能加载文件或程序集 System.Net.Http.WinHttpHandler, Version=4.0.5.0」，
    # 而且错误归类成了「写盘失败」，排查方向完全被带偏。
    #
    # 有了这道门，下次谁再往 exe.config 加依赖却忘了改白名单，打包会直接失败，
    # 而不是产出一个「作者能跑、用户崩溃」的包。
    config_path = stage_files.get("GeZi-download.exe.config")
    if config_path:
        missing_bindings = check_binding_targets(config_path, set(stage_files.keys()))
        if missing_bindings:
            log("ERROR exe.config 声明了绑定重定向，但包里没有对应 DLL：")
            for name in missing_bindings:
                log("        " + name)
            log("       把它们加进 tools/package_release.py 的白名单，否则用户点下载会崩。")
            return 1

    # 🚨🚨 敏感文件防线（2026-11-04 新增）。
    # 白名单机制本身就不会带上它们，但白名单是**人维护的列表** ——
    # 哪天有人往 REQUIRED/OPTIONAL 里加了一个通配或误加名字，
    # 用户的登录 Cookie / 下载历史就会被打进发布包。
    # 这里做一次**硬校验**：一旦命中就中止打包，宁可失败也不泄露。
    FORBIDDEN = [
        "GeZi.config.xml",      # 登录态（DPAPI 加密的 Cookie / 令牌）
        "GeZi.state.json",      # 下载历史 + 未完成任务
        "GeZi.cleanup.txt",     # 转存副本清理登记
        "GeZi.log",             # 运行日志（含账号昵称、直链）
        "GeZi.favorites.json",  # 收藏（含分享链接与账号路径）
        "GeZi.advisor.json",    # 风控参谋采集数据
    ]
    FORBIDDEN_PREFIX = [
        "accounts/",            # 账号档案目录
        "accounts\\",
        "webview2-data/",       # 内嵌浏览器的 Cookie/缓存
        "webview2-data\\",
        "profile-",             # 按网盘分的 WebView2 profile
        "Downloads/",           # 误落进构建目录的下载文件
        # 2026-12-05：配置写坏时会留下 .broken-时间戳 副本（里面同样有凭证），
        # 以及写盘中的 .tmp。用前缀把整个族都盖住，不靠人记得新后缀。
        "GeZi.config.xml.",
        "GeZi.state.json.",
        "GeZi.favorites.json.",
    ]
    leaked = []
    for name in stage_files.keys():
        if name in FORBIDDEN or name.endswith(".bak") or ".broken-" in name:
            leaked.append(name)
            continue
        for pref in FORBIDDEN_PREFIX:
            if name.startswith(pref):
                leaked.append(name)
                break
    if leaked:
        log("ERROR 发布包中出现了敏感文件，已中止：")
        for name in leaked:
            log("        " + name)
        log("       这些文件含登录态 / 历史 / 账号信息，绝不可打包。")
        return 1

    version = read_version(repo_root)
    package_name = "GeZi-v" + version + "-win-x64"
    out_dir = os.path.abspath(args.out)
    os.makedirs(out_dir, exist_ok=True)

    # 按文件名排序，保证每次打包顺序稳定、清单可 diff
    ordered = sorted(stage_files.keys())

    # 1) SHA256SUMS.txt
    sums_lines = []
    for name in ordered:
        sums_lines.append(sha256_of(stage_files[name]) + "  " + name)
    sums_path = os.path.join(out_dir, "SHA256SUMS.txt")
    with open(sums_path, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(sums_lines) + "\n")
    log("写出 " + sums_path + "  (" + str(len(ordered)) + " 个文件)")

    # 2) sbom.json
    sbom_path = os.path.join(out_dir, "sbom.json")
    with open(sbom_path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(build_sbom(version, ordered), f, ensure_ascii=False, indent=2)
        f.write("\n")
    log("写出 " + sbom_path)

    if args.no_zip:
        log("完成（未打包 zip）: " + package_name)
        return 0

    # 3) zip（先写临时文件再改名，避免中断留下半个包）
    #    🚨 2026-11-15：所有文件都放进顶层目录 GeZi/（用户拍板的包结构）。
    zip_path = os.path.join(out_dir, package_name + ".zip")
    tmp_zip = zip_path + ".tmp"
    prefix = TOP_LEVEL_DIR + "/"
    with zipfile.ZipFile(tmp_zip, "w", zipfile.ZIP_DEFLATED) as z:
        # 先写一条显式的目录条目，让包内结构与用户验收过的那份完全一致
        z.writestr(prefix, b"")
        for name in ordered:
            z.write(stage_files[name], arcname=prefix + name)
        for extra in ("SHA256SUMS.txt", "sbom.json"):
            full = os.path.join(out_dir, extra)
            if os.path.isfile(full):
                z.write(full, arcname=prefix + extra)
    shutil.move(tmp_zip, zip_path)

    # 2026-12-04（T01）：包内清单与时间戳自检。失败会删掉这个包，绝不产出「看起来成功」的发布物。
    try:
        verify_zip_package(zip_path, stage_files, prefix, out_dir)
    except SystemExit:
        try:
            os.remove(zip_path)
        except OSError:
            pass
        raise
    log("写出 " + zip_path)

    # 2026-12-05：两项体检改成**拦包**（见 run_repo_health_checks 说明）。
    # 它们检查的是仓库健康度：空 catch 有没有增加、交接文档引用是否失效。
    run_repo_health_checks(repo_root, strict=not args.allow_health_warnings)

    # 4) zip 自身的哈希，供发布页展示
    digest = sha256_of(zip_path)
    with open(zip_path + ".sha256", "w", encoding="utf-8", newline="\n") as f:
        f.write(digest + "  " + os.path.basename(zip_path) + "\n")
    log("zip SHA-256 = " + digest)

    # 🚨 2026-12-03（T01）：仓库里若还有别的同名包，明确提示 —— 
    # 用户装错包是"改了却没生效"的常见来源（artifacts/ 与 artifacts/test/ 各一份）。
    others = []
    for root, dirs, files in os.walk(repo_root):
        if ".git" in root.split(os.sep):
            continue
        for fn in files:
            if fn == package_name + ".zip":
                p = os.path.join(root, fn)
                if os.path.abspath(p) != os.path.abspath(zip_path):
                    others.append(p)
    if others:
        log("WARN 仓库内还有同名包（内容可能不同，发布时只上传本目录这份）：")
        for p in others[:8]:
            log("        " + os.path.relpath(p, repo_root))

    log("完成: " + package_name)
    return 0


if __name__ == "__main__":
    sys.exit(main())