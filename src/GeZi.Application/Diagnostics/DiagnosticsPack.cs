// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;

namespace GeZi.Services
{
    /// <summary>
    /// 诊断包：把「用户遇到问题时要提供的信息」一次性打成 zip，
    /// 免去让用户自己找日志、报环境、截图设置页。
    ///
    /// <para><b>明确不包含</b>：账号 Cookie、登录票据（ticket）、下载直链与分享口令。
    /// 这些要么在调用方就已经脱敏，要么根本不采集 —— 诊断包是给外人看的，
    /// 不能把"能不能登我账号"的东西一起发出去。</para>
    /// </summary>
    public static class DiagnosticsPack
    {
        /// <summary>
        /// 生成诊断包，返回实际写出的 zip 路径。
        /// </summary>
        /// <param name="outZipPath">目标 zip 路径（目录不存在会自动创建）。</param>
        /// <param name="runtimeLog">运行日志文本（UI 的日志框内容即可）。</param>
        /// <param name="extraInfo">额外的键值信息（设置摘要等），调用方负责脱敏。</param>
        public static string Create(string outZipPath, string appName, string appVersion,
            string runtimeLog = null, IEnumerable<KeyValuePair<string, string>> extraInfo = null)
        {
            if (string.IsNullOrWhiteSpace(outZipPath))
                throw new ArgumentException("诊断包输出路径为空。", nameof(outZipPath));

            string full = Path.GetFullPath(outZipPath);
            string dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            // 先写临时文件再改名：中断也不会留下一个"看起来正常但打不开"的 zip。
            string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    // 2026-12-04（T48）：所有文本在**写进包之前**统一走深度脱敏。
                    // 调用方已经脱敏过一次，这里是最后一道防线：路径中间层、邮箱、
                    // 手机号、IPv4 一律抹掉，诊断包才敢让用户贴到 issue 里。
                    var entries = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("info.txt", BuildInfo(appName, appVersion, extraInfo)),
                        new KeyValuePair<string, string>("runtime.log",
                            string.IsNullOrEmpty(runtimeLog) ? "(无运行日志)" : runtimeLog),
                    };
                    entries.Add(new KeyValuePair<string, string>("summary.txt",
                        BuildSummary(appName, appVersion, extraInfo, entries)));

                    var manifest = new StringBuilder();
                    manifest.Append("{\"app\":\"").Append(JsonEscape(appName ?? "GeZi")).Append("\",");
                    manifest.Append("\"version\":\"").Append(JsonEscape(appVersion ?? "")).Append("\",");
                    manifest.Append("\"createdUtc\":\"").Append(
                        DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("\",");
                    manifest.Append("\"entries\":[");

                    bool firstEntry = true;
                    foreach (var kv in entries)
                    {
                        string text = PackRedactor.Redact(kv.Value ?? "");
                        WriteText(zip, kv.Key, text);
                        if (!firstEntry) manifest.Append(",");
                        firstEntry = false;
                        manifest.Append("{\"name\":\"").Append(JsonEscape(kv.Key)).Append("\",");
                        manifest.Append("\"bytes\":").Append(Encoding.UTF8.GetByteCount(text)).Append(",");
                        manifest.Append("\"sha256\":\"").Append(Sha256Hex(text)).Append("\"}");
                    }
                    manifest.Append("]}");

                    WriteText(zip, "manifest.json", manifest.ToString());
                    WriteText(zip, "README.txt",
                        "GeZi 诊断包" + Environment.NewLine +
                        "本包包含：summary.txt（一屏摘要）、info.txt（环境与设置）、runtime.log（运行日志）、" +
                        "manifest.json（每个文件的 SHA-256，用于校验是否被改过）。" + Environment.NewLine +
                        "本包不包含：账号 Cookie、登录票据、下载直链、分享口令；" +
                        "路径中间层、邮箱、手机号、IP 已脱敏。" + Environment.NewLine);
                }

                if (File.Exists(full))
                    File.Delete(full);
                File.Move(tmp, full);
                return full;
            }
            catch
            {
                // 清理诊断包临时文件失败不能掩盖原始异常：把异常原样抛给调用方（生成失败原因由上一层提示）
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }


        /// <summary>
        /// 一屏摘要：打开 zip 先看这一份，不用在 info.txt 里翻。
        /// </summary>
        private static string BuildSummary(string appName, string appVersion,
            IEnumerable<KeyValuePair<string, string>> extraInfo,
            List<KeyValuePair<string, string>> entries)
        {
            var sb = new StringBuilder();
            sb.Append(appName ?? "GeZi").Append(' ').Append(appVersion ?? "").Append('\n');
            sb.Append("生成: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("OS: ").Append(Environment.OSVersion).Append(" · 64 位系统 ").Append(Environment.Is64BitOperatingSystem)
              .Append(" · 核心 ").Append(Environment.ProcessorCount).Append('\n');
            sb.Append('\n').Append("--- 关键项 ---\n");
            if (extraInfo != null)
            {
                foreach (var kv in extraInfo)
                {
                    if (kv.Key.StartsWith("下载目录", StringComparison.Ordinal)
                        || kv.Key.StartsWith("落盘方式", StringComparison.Ordinal)
                        || kv.Key.StartsWith("并发连接数", StringComparison.Ordinal)
                        || kv.Key.StartsWith("全局连接预算", StringComparison.Ordinal)
                        || kv.Key.StartsWith("当前网盘", StringComparison.Ordinal)
                        // 2026-12-04：资源快照放摘要第一屏 —— 用户报「内存高/卡」时，
                        // 打开包就该看到工作集、句柄、线程这几个数，不用去 info.txt 里翻。
                        || kv.Key.StartsWith("资源快照", StringComparison.Ordinal)
                        || kv.Key.StartsWith("最近慢操作", StringComparison.Ordinal))
                    {
                        sb.Append(kv.Key).Append(": ").Append(kv.Value ?? "").Append('\n');
                    }
                }
            }
            sb.Append('\n').Append("--- 包内文件 ---\n");
            foreach (var kv in entries)
                sb.Append(kv.Key).Append('\n');
            sb.Append("manifest.json").Append('\n');
            return sb.ToString();
        }

        private static string Sha256Hex(string text)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        /// <summary>最小 JSON 字符串转义（只处理会破坏结构的字符）。</summary>
        private static string JsonEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private static void WriteText(ZipArchive zip, string entryName, string content)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var s = entry.Open())
            using (var w = new StreamWriter(s, new UTF8Encoding(false)))
            {
                w.Write(content ?? "");
            }
        }

        private static string BuildInfo(string appName, string appVersion,
            IEnumerable<KeyValuePair<string, string>> extraInfo)
        {
            var sb = new StringBuilder();
            sb.Append("应用: ").Append(appName ?? "GeZi").Append('\n');
            sb.Append("版本: ").Append(appVersion ?? "unknown").Append('\n');
            sb.Append("生成时间: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
              .Append(" (本地) / ")
              .Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
              .Append(" (UTC)\n");
            sb.Append('\n');

            sb.Append("--- 运行环境 ---\n");
            sb.Append("OS: ").Append(Environment.OSVersion).Append('\n');
            sb.Append("64 位系统: ").Append(Environment.Is64BitOperatingSystem).Append('\n');
            sb.Append("64 位进程: ").Append(Environment.Is64BitProcess).Append('\n');
            sb.Append("CLR: ").Append(Environment.Version).Append('\n');
            sb.Append("CPU 逻辑核心: ").Append(Environment.ProcessorCount).Append('\n');
            sb.Append("长路径(Early-longPaths): ").Append(IsLongPathEnabled() ? "已启用" : "未启用").Append('\n');
            sb.Append("当前目录: ").Append(SafeCurrentDirectory()).Append('\n');

            try
            {
                using (var p = Process.GetCurrentProcess())
                {
                    sb.Append("工作集: ").Append(p.WorkingSet64 / (1024 * 1024)).Append(" MB\n");
                    sb.Append("私有内存: ").Append(p.PrivateMemorySize64 / (1024 * 1024)).Append(" MB\n");
                    sb.Append("线程数: ").Append(p.Threads.Count).Append('\n');
                }
            }
            // 取进程内存信息失败就跳过这几行：诊断包其它段落（GC/线程池/连接）照常生成，缺项不影响排查
            catch { }
            sb.Append("GC 已用托管内存: ").Append(GC.GetTotalMemory(false) / (1024 * 1024)).Append(" MB\n");
            AppendMemorySection(sb);
            AppendConnectionSection(sb);

            if (extraInfo != null)
            {
                sb.Append('\n').Append("--- 设置摘要（已脱敏） ---\n");
                var list = new List<KeyValuePair<string, string>>(extraInfo);
                list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                foreach (var kv in list)
                    sb.Append(kv.Key).Append(": ").Append(kv.Value ?? "").Append('\n');
            }

            return sb.ToString();
        }

        /// <summary>
        /// 内存分项（2026-11-19 新增，只读诊断，不改变任何行为）。
        ///
        /// <para>
        /// 用户报「内存占用太大」时，原来的诊断只有「工作集 + 托管已用」两个数，
        /// 分不清是写队列堆着、是 LOH 碎片没归还、还是 WebView2 子进程背锅，
        /// 于是每次调参都只能靠猜。这里补三项能直接定性的指标：
        /// </para>
        /// <list type="bullet">
        /// <item><b>累计分配 vs 存活托管</b>：累计分配很高而存活很低 = 分配速率大（热路径在狂 new），
        /// 不是泄漏；两者都高才是真占着不放。</item>
        /// <item><b>GC 回收次数与模式</b>：gen2 次数暴涨说明有长命对象被反复提升；
        /// 模式一项用来确认 Server GC 没有被重新打开（那会按核数建堆，内存 ×核数）。</item>
        /// <item><b>线程池活跃/上限</b>：下载线程是池里借的，池子榨干时表现成「开了 512 但只跑十几路」，
        /// 这一项能一眼看出来。</item>
        /// <item><b>WebView2 子进程</b>：内嵌登录开过之后它是独立进程，任务管理器里算在「这个软件」名下，
        /// 但不在主进程工作集里 —— 最常见的一次误判。</item>
        /// </list>
        /// </summary>
        private static void AppendMemorySection(StringBuilder sb)
        {
            try
            {
                if (!AppDomain.MonitoringIsEnabled)
                    AppDomain.MonitoringIsEnabled = true;

                sb.Append("累计分配: ").Append(AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize / (1024 * 1024)).Append(" MB\n");
                sb.Append("存活托管: ").Append(AppDomain.CurrentDomain.MonitoringSurvivedMemorySize / (1024 * 1024)).Append(" MB\n");
            }
            // AppDomain 分配统计需要宿主允许 MonitoringIsEnabled，取不到就跳过这两行，其余诊断项继续
            catch { }

            try
            {
                sb.Append("GC 回收次数: gen0=").Append(GC.CollectionCount(0))
                  .Append(" gen1=").Append(GC.CollectionCount(1))
                  .Append(" gen2=").Append(GC.CollectionCount(2)).Append('\n');
                sb.Append("GC 模式: ").Append(System.Runtime.GCSettings.IsServerGC ? "Server（按核数建堆，内存 ×核数）" : "Workstation").Append('\n');
            }
            // GC 次数/模式读取失败就跳过这两行：它只用于解释内存占用，不影响下载与其它诊断段
            catch { }

            try
            {
                int minW, minIo, maxW, maxIo, availW, availIo;
                ThreadPool.GetMinThreads(out minW, out minIo);
                ThreadPool.GetMaxThreads(out maxW, out maxIo);
                ThreadPool.GetAvailableThreads(out availW, out availIo);
                sb.Append("线程池: 活跃 worker≈").Append(maxW - availW).Append('/').Append(maxW)
                  .Append("，最小保留 ").Append(minW).Append('\n');
            }
            // 线程池查询失败就跳过这一行：线程池数值只是参考，缺了不影响其它段落
            catch { }

            try
            {
                int count = 0;
                long total = 0;
                foreach (var wp in Process.GetProcessesByName("msedgewebview2"))
                {
                    try { count++; total += wp.WorkingSet64; }
                    // 单个 WebView2 子进程取不到工作集（进程刚好退出/权限不足）就跳过它，计数与合计仍按其余进程给出
                    catch { }
                    finally { wp.Dispose(); }
                }
                sb.Append("WebView2 子进程: ").Append(count).Append(" 个，合计 ")
                  .Append(total / (1024 * 1024)).Append(" MB（可能含其他应用的 WebView2）\n");
            }
            catch
            {
                // 枚举子进程可能被沙箱拒绝；失败也要留一行，否则自检与用户都会以为这一节没实现
                sb.Append("WebView2 子进程: 查询失败（枚举进程被拒绝）\n");
            }

            sb.Append("说明: 工作集含 GC 未归还的页与碎片；累计分配高、存活托管低 = 分配速率大，不是泄漏。\n");
        }

        /// <summary>
        /// 连接分项（2026-11-21 新增，只读诊断，不改变任何行为）。
        ///
        /// <para>
        /// 用户报「开高线程时全家网络都卡」时，光看内存看不出问题出在网络上。
        /// 这一节把两件对网络影响完全不同的事分开：
        /// </para>
        /// <list type="bullet">
        /// <item><b>活跃连接数</b>高 = 同时占着路由器 NAT 表的 TCP 连接多，直接挤占全家带宽。</item>
        /// <item><b>每秒新建连接数</b>高 = 连接在反复重建（握手风暴），
        /// 即使活跃数不高也会把路由器打爆 —— 这是「越换越慢」的量化证据。</item>
        /// </list>
        /// </summary>
        private static void AppendConnectionSection(StringBuilder sb)
        {
            try
            {
                sb.Append("活跃连接: ").Append(ConnectionCounter.Active).Append(" 条\n");
                sb.Append("累计新建连接: ").Append(ConnectionCounter.TotalOpened).Append(" 条\n");
                sb.Append("每秒新建连接: ").Append(ConnectionCounter.ConnectionsPerSecond().ToString("F1", CultureInfo.InvariantCulture)).Append(" 条/秒\n");
                sb.Append("说明: 活跃连接高 = 占满路由器 NAT 表；每秒新建高 = 连接在反复重建（握手风暴）。\n");
            }
            catch
            {
                sb.Append("活跃连接: 查询失败\n");
            }
        }

        private static string SafeCurrentDirectory()
        {
            try { return Environment.CurrentDirectory; }
            catch { return "(不可用)"; }
        }

        private static bool IsLongPathEnabled()
        {
            try
            {
                object v = Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\FileSystem",
                    "LongPathsEnabled", 0);
                return v is int && (int)v != 0;
            }
            catch
            {
                return false;
            }
        }
    }
}