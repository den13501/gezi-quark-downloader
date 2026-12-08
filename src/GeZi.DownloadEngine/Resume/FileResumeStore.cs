// GeZi - 鸽子下载器
// Copyright (C) 2026 Yi Yuan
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
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Resume;

/// <summary>
/// 把续传状态存成目标文件旁边的一个文本文件（<c>&lt;key&gt;.geziresume</c>）。
///
/// 为什么用手写文本格式而不是 JSON：
/// net48 下可用的 JSON 序列化（<c>JavaScriptSerializer</c> / <c>DataContractJsonSerializer</c>）
/// 要么要额外程序集引用、要么要给每个类打 <c>[DataContract]</c>，而这里的结构极简单
/// （一个总长 + 一个标识 + 一串三元组）。手写格式零依赖、解析快、出问题时能直接肉眼查，
/// 也避免了「反序列化异常导致续传整份失效」这种连锁故障。
///
/// 写入用「先写临时文件再原子替换」：进程在写状态时被杀不会留下半截文件。
/// </summary>
public sealed class FileResumeStore : IResumeStore
{
    /// <summary>无状态单例（行为只取决于传入的 key 路径）。</summary>
    public static readonly FileResumeStore Instance = new FileResumeStore();

    private const string Magic = "GZRESUME";
    private const string Extension = ".geziresume";

    /// <summary>
    /// 可选的日志出口（与 <c>HistoryStore.LogSink</c> 同一套，由 MainWindow 启动时挂上）。
    /// <para>
    /// 🚨 2026-12-04：原来这里的读、写失败全是裸 <c>catch {}</c> ——
    /// 用户报「续传文件消失 / 续传没接上」时，日志里一个字都没有，
    /// 只能靠猜是磁盘满、权限、还是盘掉线。现在两类失败都留痕。
    /// </para>
    /// </summary>
    public static Action<string> LogSink { get; set; }

    private static void Report(string msg)
    {
        try
        {
            Action<string> sink = LogSink;
            if (sink != null)
                sink(msg);
        }
        catch
        {
            // 日志通道坏了也不能影响续传读写
        }
    }

    public string Name => "file";

    /// <summary>由目标文件路径推导状态文件路径。</summary>
    public static string StatePathOf(string key)
    {
        return key + Extension;
    }

    public Task<ResumeState> LoadAsync(string key, CancellationToken cancel)
    {
        return Task.Run(() => LoadCore(key, cancel), cancel);
    }

    public Task SaveAsync(string key, ResumeState state, CancellationToken cancel)
    {
        return Task.Run(() => SaveCore(key, state, cancel), cancel);
    }

    public Task ClearAsync(string key, CancellationToken cancel)
    {
        return Task.Run(
            () =>
            {
                cancel.ThrowIfCancellationRequested();
                TryDelete(StatePathOf(key));
            },
            cancel);
    }

    private static ResumeState LoadCore(string key, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();

        string path = StatePathOf(key);
        if (!File.Exists(path))
        {
            return null;
        }

        string text;
        try
        {
            // 用整份文本而不是 ReadAllLines：末尾的 crc 行要按**字节**校验，
            // 拆行再拼回去就丢了「原样」这个前提。
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            // 读不出来就当没有续传，绝不让状态文件的问题挡住下载本身。
            // 但必须留痕：这正是「续传凭空消失」最可能的原因（权限/占用/坏盘）。
            Report("续传文件读不动，按重新下载处理：" + ex.GetType().Name + " " + ex.Message);
            return null;
        }

        // 末尾的 crc 行（2026-12-04）：旧文件没有这一行，跳过校验保持兼容。
        string crcExpected;
        int crcStart = FindTrailingCrc(text, out crcExpected);
        if (crcStart >= 0)
        {
            byte[] bodyBytes = new UTF8Encoding(false).GetBytes(text.Substring(0, crcStart));
            string actual = Crc32.Of(bodyBytes, bodyBytes.Length);
            if (!string.Equals(actual, crcExpected, StringComparison.OrdinalIgnoreCase))
            {
                // 表看起来完全合法、但内容被改过（坏块 / 手工编辑 / 半截写入后又被追加）：
                // 拿它续传会产出「长度对、内容坏」的文件，必须当场作废。
                Report("续传文件校验不通过（内容已损坏），按重新下载处理");
                return null;
            }
        }

        string[] lines = (crcStart >= 0 ? text.Substring(0, crcStart) : text).Split('\n');
        if (lines.Length < 3)
        {
            return null;
        }

        string[] head = lines[0].Trim().Split(' ');
        if (head.Length < 2 || head[0] != Magic)
        {
            return null;
        }

        int version;
        if (!int.TryParse(head[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out version) ||
            version != ResumeState.CurrentVersion)
        {
            return null;
        }

        var state = new ResumeState { Version = version };
        var chunks = new List<ResumeChunk>(Math.Max(16, lines.Length - 3));

        for (int i = 1; i < lines.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();

            string line = lines[i];
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            int sp = line.IndexOf(' ');
            if (sp <= 0)
            {
                return null;
            }

            string tag = line.Substring(0, sp);
            string rest = line.Substring(sp + 1).Trim();

            switch (tag)
            {
                case "total":
                    if (!long.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out long total))
                    {
                        return null;
                    }

                    state.TotalBytes = total;
                    break;

                case "validator":
                    state.Validator = Decode(rest);
                    break;

                // 2026-11-04：源文件指纹（本地算的，必然存在）。
                // 旧状态没有这一行 → SourceKey 保持空串 → 退回按 TotalBytes 判，向后兼容。
                case "sourcekey":
                    state.SourceKey = Decode(rest);
                    break;

                // 2026-12-04：保存现场摘要，只给人看，不参与可用性判定。
                case "diag":
                    state.Diagnostics = Decode(rest);
                    break;

                // crc 行在进入循环前已经用掉（校验的是「它前面那一整段」），这里跳过。
                case "crc":
                    break;

                case "saved":
                    if (long.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
                    {
                        try
                        {
                            state.SavedAtUtc = new DateTime(ticks, DateTimeKind.Utc);
                        }
                        catch
                        {
                            state.SavedAtUtc = DateTime.UtcNow;
                        }
                    }

                    break;

                case "chunk":
                    ResumeChunk chunk = ParseChunk(rest);
                    if (chunk == null)
                    {
                        return null;
                    }

                    chunks.Add(chunk);
                    break;
            }
        }

        state.Chunks = chunks.ToArray();
        // 表不可用（不连续 / 长度对不上 / Position 越界）一律当没有续传 ——
        // 宁可整份重下，也不能拿坏表拼出「长度对、内容坏」的文件。
        return state.IsUsable() ? state : null;
    }

    private static ResumeChunk ParseChunk(string text)
    {
        string[] parts = text.Split(' ');
        if (parts.Length < 3)
        {
            return null;
        }

        if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long start) ||
            !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long end) ||
            !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long position))
        {
            return null;
        }

        return new ResumeChunk { Start = start, End = end, Position = position };
    }

    private static void SaveCore(string key, ResumeState state, CancellationToken cancel)
    {
        if (state == null || state.Chunks == null || state.Chunks.Length == 0)
        {
            return;
        }

        cancel.ThrowIfCancellationRequested();

        var sb = new StringBuilder(64 + state.Chunks.Length * 40);
        sb.Append(Magic).Append(' ').Append(state.Version).Append('\n');
        sb.Append("total ").Append(state.TotalBytes.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("validator ").Append(Encode(state.Validator)).Append('\n');
        // 2026-11-04：写入源文件指纹，供 LoadResumeAsync 判断「是不是同一个源文件」。
        sb.Append("sourcekey ").Append(Encode(state.SourceKey)).Append('\n');
        sb.Append("saved ").Append(state.SavedAtUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        // 2026-12-04：现场摘要。空值也写一行，免得「有没有这一行」变成第二种语义。
        sb.Append("diag ").Append(Encode(state.Diagnostics)).Append('\n');

        foreach (ResumeChunk c in state.Chunks)
        {
            if (c == null)
            {
                continue;
            }

            sb.Append("chunk ")
              .Append(c.Start.ToString(CultureInfo.InvariantCulture)).Append(' ')
              .Append(c.End.ToString(CultureInfo.InvariantCulture)).Append(' ')
              .Append(c.Position.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        string path = StatePathOf(key);
        // tmp 名带 GUID：原来固定 ".tmp" 后缀，两个下载线程同时保存同一个 key 时
        // 会互相踩对方的临时文件（一个正在写、另一个 TryDelete 掉再 Move）。
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            // 先落盘再替换：WriteAllText 不带 Flush(true)，
            // 断电时可能出现「文件名换好了、内容是空的」。
            var encoding = new UTF8Encoding(false);

            // crc 覆盖「它前面那一整段」的字节。算完再追加，所以写入内容 = 被校验内容 + crc 行。
            byte[] body = encoding.GetBytes(sb.ToString());
            sb.Append("crc ").Append(Crc32.Of(body, body.Length)).Append('\n');

            byte[] bytes = encoding.GetBytes(sb.ToString());
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write,
                       FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }

            // 🚨 真原子替换。原来的写法是「TryDelete(path) 然后 File.Move(tmp, path)」，
            // 那两步之间被杀 / 断电 = 新旧两份都没了（旧已删、新还没改名），
            // 续传快照凭空消失，用户重开软件就只能从头下。
            // File.Replace 在 NTFS 上是单次事务性改名，要么旧要么新，不会出现空档。
            if (File.Exists(path))
            {
                File.Replace(tmp, path, null);
            }
            else
            {
                File.Move(tmp, path);
            }
        }
        catch (Exception ex)
        {
            TryDelete(tmp);
            // 静默失败会让「续传消失了」变成无法定位的谜：磁盘满？权限？盘掉线？
            Report("续传状态保存失败（本次进度没能落盘）：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>
    /// 找到文件末尾的 <c>crc &lt;hex&gt;</c> 行，返回该行在字符串里的起点；没有则返回 -1。
    /// </summary>
    private static int FindTrailingCrc(string text, out string value)
    {
        value = "";
        if (string.IsNullOrEmpty(text))
            return -1;

        int end = text.Length;
        while (end > 0 && (text[end - 1] == '\n' || text[end - 1] == '\r'))
            end--;
        if (end == 0)
            return -1;

        int lineStart = text.LastIndexOf('\n', end - 1) + 1;
        if (lineStart < 0 || lineStart >= end)
            return -1;

        string last = text.Substring(lineStart, end - lineStart).Trim();
        if (!last.StartsWith("crc ", StringComparison.Ordinal))
            return -1;

        value = last.Substring(4).Trim();
        return lineStart;
    }

    /// <summary>
    /// 续传文件的内容校验（CRC-32/ISO-HDLC，与 zip 同款多项式）。
    /// <para>
    /// 只解决一个问题：分辨「文件不存在」和「文件在、但内容坏了」。
    /// 被磁盘坏块改掉几位数字的续传表**恰好能解析成功** —— 于是按错误偏移续传，
    /// 产出「长度对、内容坏」的成品，而校验和比对要等到下载结束才发现，白下一整遍。
    /// </para>
    /// </summary>
    private static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        public static string Of(byte[] data, int count)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < count; i++)
                crc = Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return (crc ^ 0xFFFFFFFFu).ToString("x8", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// 校验器可能是带引号、带空格的 ETag（例如 <c>"abc 123"</c>），
    /// 用 base64 编码避免解析歧义。
    /// </summary>
    private static string Encode(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
    }

    private static string Decode(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
        catch
        {
            return "";
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 状态文件删不掉不影响下载结果，忽略
        }
    }
}
