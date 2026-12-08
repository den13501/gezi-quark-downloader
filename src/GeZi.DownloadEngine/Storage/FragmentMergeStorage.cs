// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using GeZi.DownloadEngine.Framework;

namespace GeZi.DownloadEngine.Storage;

/// <summary>
/// 顺序写的第二种落盘实现：**分片独立落盘 + 流式按序合并**。
/// </summary>
/// <remarks>
/// <para>
/// 为什么要有它（2026-11-22 用户实测后的结论）：
/// <see cref="SequentialFileStorage"/> 用「内存重排窗口 + 严格按序追加」把乱序数据摆正，
/// 窗口大小 = 并发 × 片长，512 路时注定被填满 —— 头部任何一片慢，全部连接一起阻塞。
/// 之后为了救这个阻塞又叠了三个机制（慢判定、限速抑制、换链全断），四层互相耦合，
/// 每修一处就在另一处冒问题（日志证据：一秒 350 次换连接、换链断掉 4088 片却只换到
/// 同主机一条链、40 MB/s 突发后被打回 2.3 MB/s）。
/// </para>
/// <para>
/// 换成「每片自己一个临时文件 + 后台按序合并」之后，这条耦合链整个消失：
/// 没有重排窗口、没有背压、没有队头阻塞；<see cref="Length"/> 仍是「磁盘上连续已合并的
/// 前缀」，边下边看与续传点语义不变；换链不用再全断所有分片；删除是秒级的。
/// </para>
/// <para>
/// 代价：磁盘 I/O 约 2×（写临时片 + 读回合并），SSD 无感；临时目录峰值由
/// <see cref="UnmergedBytes"/> 的上限兜住；续传只信任已合并前缀（与原来语义一致）。
/// </para>
/// <para>
/// 🚨 2026-12-03（P3-12）：**产品当前不调用这个类** —— 顺序写已于 2026-11-22 下架，
/// 落盘方式恒为共写（见 <see cref="DiskMedia.StorageModeForPath"/>）。
/// 实现与自检里的 11 条断言全部保留，作为将来恢复顺序写时的护栏；
/// 谁能重新启用：把 <c>StorageModeForPath</c> 改回 <c>AutoModeForPath(path)</c> 即可。
/// </para>
/// </remarks>
public sealed class FragmentMergeStorage : IChunkStorage
{
    /// <summary>临时片目录后缀（跟在目标文件名后面）。</summary>
    public const string PartsDirSuffix = ".geziparts";

    private readonly object _gate = new object();
    private readonly string _path;
    private readonly string _partsDir;
    private readonly long _total;
    private readonly long _partBytes;

    /// <summary>未合并字节上限：超过就拦住跑得太靠前的写入方（只拦那几路，不冻全队）。</summary>
    private readonly long _unmergedCapBytes;

    private readonly Dictionary<int, Part> _parts = new Dictionary<int, Part>();
    private readonly ManualResetEventSlim _mergeWake = new ManualResetEventSlim(false);
    private readonly Thread _mergeThread;

    private FileStream _target;
    private long _mergedOffset;
    private Exception _fault;
    private volatile bool _stop;
    private volatile bool _disposed;

    /// <summary>一个临时片。</summary>
    private sealed class Part
    {
        public FileStream Stream;

        /// <summary>
        /// 已写入区间（按起点升序、互不相接）。用区间而不是字节计数：
        /// 重试重写同一段不会算重，删除任务时也不会因为重复计数以为「写完了」。
        /// </summary>
        public readonly List<(long S, long E)> Coverage = new List<(long S, long E)>(4);

        public bool Closed;

        /// <summary>这一片已经完整（可能来自磁盘恢复，Stream 为 null）。</summary>
        public bool Complete;
    }

    /// <summary>创建分片合并落盘。</summary>
    /// <param name="filename">目标文件路径（临时片放在它旁边的 <c>.geziparts</c> 目录）。</param>
    /// <param name="totalBytes">文件总长度。</param>
    /// <param name="preserveExisting">续传命中时为 true。</param>
    /// <param name="preserveFromOffset">已可信的连续前缀长度（第一个未完成分片的起点）；-1 表示用文件长度。</param>
    public FragmentMergeStorage(string filename, long totalBytes,
        bool preserveExisting = false, long preserveFromOffset = -1)
    {
        if (string.IsNullOrWhiteSpace(filename))
            throw new ArgumentException("分片落盘必须给目标文件路径", nameof(filename));

        _path = filename;
        _partsDir = filename + PartsDirSuffix;
        _total = totalBytes > 0 ? totalBytes : 0;
        _partBytes = ComputePartBytes(_total);

        long cap = _total > 0 ? _total / 2 : 512L * 1024 * 1024;
        if (cap < 512L * 1024 * 1024) cap = 512L * 1024 * 1024;
        if (cap > 2L * 1024 * 1024 * 1024) cap = 2L * 1024 * 1024 * 1024;
        _unmergedCapBytes = cap;

        long merged = 0;
        if (preserveExisting)
        {
            try
            {
                if (File.Exists(filename))
                {
                    merged = new FileInfo(filename).Length;
                    if (_total > 0 && merged > _total) merged = _total;
                }
            }
            catch (Exception ex)
            {
                merged = 0;
                _fault = ex;
            }

            if (preserveFromOffset >= 0 && preserveFromOffset < merged)
                merged = preserveFromOffset;

            // 只信任「完整的临时片边界」：最后那个不足一片的尾巴没有保证。
            if (_partBytes > 0)
                merged -= merged % _partBytes;

            try
            {
                if (File.Exists(filename))
                {
                    using (var fs = SafeFileStream.Open(filename, FileMode.Open, FileAccess.Write,
                               FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.None))
                    {
                        if (fs.Length != merged) fs.SetLength(merged);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[分片落盘] 续传截断失败：" + ex.Message);
            }
        }
        else
        {
            try { if (File.Exists(filename)) File.Delete(filename); } catch { /* 非续传模式要丢掉旧目标文件：删不掉也没关系，后面首次追加时会按 _mergedOffset=0 截断重写。 */ }
        }

        _mergedOffset = merged;

        // 🚨 2026-11-22 修「重试/重启后又从头下」：
        //   原来这里无条件清空临时片目录 —— 于是引擎记着「这片下到 900KB」，
        //   磁盘上那 900KB 却被删了，写进去就是空洞；而且中断一次就把几 GB 白下的数据丢掉。
        //   现在：续传时**保留完整的临时片**（文件长度够一整片），只删不完整的那些；
        //   并把「已合并前缀 + 连续完整片」算成可信前缀交给引擎夹取分片位置（见 TrustedPrefix）。
        if (preserveExisting) AdoptExistingParts();
        else ClearPartsDir();

        _mergeThread = new Thread(MergeLoop)
        {
            IsBackground = true,
            Name = "gezi-fragment-merge"
        };
        _mergeThread.Start();
    }

    public string Name => "fragment";

    public bool CanWrite => !_disposed && _fault == null;

    /// <summary>已连续合并到目标文件的偏移 —— 可以直接当续传点、也等于「可播放长度」。</summary>
    public long Length => Volatile.Read(ref _mergedOffset);

    /// <summary>
    /// 落盘层**敢保证**的数据边界：已合并前缀 + 其后连续的完整临时片。
    /// 引擎必须把每个分片的续传位置夹到这个边界以内，否则会写出空洞（那片永远不完整、永不合并）。
    /// </summary>
    public long TrustedPrefix { get; private set; }

    /// <summary>已接收但还没合并进目标文件的字节（诊断用）。</summary>
    public long UnmergedBytes
    {
        get
        {
            long sum = 0;
            lock (_gate)
            {
                foreach (var kv in _parts)
                    lock (kv.Value)
                        foreach (var iv in kv.Value.Coverage) sum += iv.E - iv.S + 1;
            }
            return sum;
        }
    }

    public Task WriteAsync(long position, byte[] bytes, int length, bool fireAndForget = true)
    {
        if (length <= 0 || _disposed) return Task.CompletedTask;

        // 背压只拦「跑得太靠前」的写入方：等的是合并推进，不是等别人下完 ——
        // 所以不会像重排窗口那样「头部一片慢、512 路全停」。
        long waited = 0;
        while (!_disposed && _fault == null)
        {
            long merged = Volatile.Read(ref _mergedOffset);
            if (position <= merged + _unmergedCapBytes) break;
            _mergeWake.Wait(200);
            waited += 200;
            if (waited >= 600000) break;   // 兜底：真卡住也不能把 worker 永久挂在这里
        }

        WriteToPart(position, bytes, length);
        return Task.CompletedTask;
    }

    public void WriteBypass(long position, byte[] bytes, int length)
    {
        if (length <= 0 || _disposed) return;
        WriteToPart(position, bytes, length);
    }

    public Task<bool> FlushAsync(bool force = false)
    {
        // 先把临时片的写缓冲落下去，合并线程才能安全读回。
        lock (_gate)
        {
            foreach (var kv in _parts)
            {
                lock (kv.Value)
                {
                    if (kv.Value.Closed || kv.Value.Stream == null) continue;
                    try { kv.Value.Stream.Flush(); } catch { /* 只是让合并线程尽早看到临时的片数据；真刷不下去时 AppendToTarget 会按文件长度复核并放弃这一片。 */ }
                }
            }
        }

        if (force)
        {
            _mergeWake.Set();
            // 尽力把当前能合并的都合并掉（还有片没下完时它自然会停）。
            for (int i = 0; i < 100 && !_disposed; i++)
            {
                long before = Volatile.Read(ref _mergedOffset);
                Thread.Sleep(20);
                if (Volatile.Read(ref _mergedOffset) == before) break;
            }
        }

        // 分片合并写是「旁路写 + 合并线程」，Flush 只把临时片的写缓冲推下去；
        // 真正能否当成「已落盘」由合并偏移兜底（见 _mergedOffset 的裁剪）。
        // 这里返回 true 表示「推缓冲都成功了」，force=false 时本来就不承诺合并完成。
        return Task.FromResult(true);
    }

    public Stream OpenRead()
    {
        if (string.IsNullOrWhiteSpace(_path) || !File.Exists(_path))
            return new MemoryStream(Array.Empty<byte>(), false);

        return SafeFileStream.Open(_path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan);
    }

    /// <summary>分片落盘不需要预分配（合并只追加），这里保持空实现。</summary>
    public void EnsureLength(long totalBytes)
    {
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop = true;
        _mergeWake.Set();

        try { _mergeThread?.Join(3000); } catch { /* 最多等 3 秒；合并没有完成也不影响正确性（未合并部分续传会重下），Join 超时 / 中断不能让 Dispose 抛。 */ }

        lock (_gate)
        {
            foreach (var kv in _parts)
            {
                lock (kv.Value)
                {
                    if (kv.Value.Closed) continue;
                    kv.Value.Closed = true;
                    if (kv.Value.Stream != null)
                    {
                        try { kv.Value.Stream.Flush(); } catch { /* Dispose 收尾：片流的 Flush 失败已无法上报，数据由长度 + 哈希校验兜底。 */ }
                        try { kv.Value.Stream.Dispose(); } catch { /* 同上：片流释放失败没有第二种处理方式。 */ }
                    }
                }
            }
            _parts.Clear();
        }

        if (_target != null)
        {
            try { _target.Flush(); } catch { /* 任务已结束 / 已取消，这里尽力把目标文件缓冲刷下去；失败只能交给长度与哈希校验，Dispose 不能抛。 */ }
            try { _target.Dispose(); } catch { /* 同上：目标文件句柄释放失败无补救。 */ }
            _target = null;
        }

        // 全部合并完 → 临时目录没有存在意义，立刻清掉（删除任务时也走这条路）。
        if (_total > 0 && Volatile.Read(ref _mergedOffset) >= _total)
            ClearPartsDir();
    }

    // ==================== 内部 ====================

    /// <summary>
    /// 续传：认领磁盘上已经写完的临时片，删掉写了一半的，并算出可信前缀。
    /// </summary>
    private void AdoptExistingParts()
    {
        long merged = _mergedOffset;
        TrustedPrefix = merged;

        if (!Directory.Exists(_partsDir))
            return;

        var complete = new HashSet<int>();
        foreach (var file in Directory.GetFiles(_partsDir, "*.part"))
        {
            int idx;
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out idx) || idx < 0)
            {
                try { File.Delete(file); } catch { /* 片名不是数字的残留文件：删不掉就留着，下次续传还会再清一遍。 */ }
                continue;
            }

            long len = PartLength(idx);
            long actual = 0;
            try { actual = new FileInfo(file).Length; } catch { /* 读不到临时片长度就当作「不完整」整片重下，宁可多下一次也不拼进不可信的数据。 */ }

            if (actual >= len)
            {
                complete.Add(idx);
            }
            else
            {
                // 写了一半：内容边界不可信（崩溃时缓冲可能丢尾部），整片作废重下。
                try { File.Delete(file); } catch { }
            }
        }

        // 从已合并前缀开始，把连续的完整片计入可信范围。
        long cursor = merged;
        while (true)
        {
            int idx = (int)(cursor / _partBytes);
            if (!complete.Contains(idx)) break;
            long len = PartLength(idx);
            if (len <= 0) break;

            var p = new Part { Complete = true };
            p.Coverage.Add((0, len - 1));
            lock (_gate) _parts[idx] = p;

            cursor += len;
            if (_total > 0 && cursor >= _total) break;
        }

        TrustedPrefix = cursor;
    }

    private static long ComputePartBytes(long total)
    {
        if (total <= 0) return 4L * 1024 * 1024;
        long p = total / 1024;
        if (p < 1L * 1024 * 1024) p = 1L * 1024 * 1024;
        if (p > 16L * 1024 * 1024) p = 16L * 1024 * 1024;
        return p;
    }

    private void WriteToPart(long position, byte[] bytes, int length)
    {
        // 🚨🚨 2026-11-22 修：一次写入**可能跨临时片边界**。
        //
        //   临时片长（1~16MB，按文件大小定）与引擎分片长（几十 KB ~ 十几 MB，按并发算）
        //   没有任何对齐关系。原来这里只按起点算一次片号就把整段写进去：
        //   超出片长的部分被写到了片文件末尾之外，该片的覆盖区间变成 [off, 越界)，
        //   永远不可能等于 [0, 片长-1] —— 于是**合并一次都不会启动**。
        //   用户实测现场：122,985,358 字节 / 片长 130,975 / 已下 98.5%，
        //   「换链全断：已刷盘 0.0 MB」= 目标文件一个字节都没长出来，
        //   最后长度核对拿到 -1（文件根本不存在）→ 整份重下。
        //   现在按片边界切开，逐段写进各自所属的临时片。
        long written = 0;
        while (written < length && !_disposed)
        {
            long pos = position + written;
            int idx = (int)(pos / _partBytes);
            long off = pos - (long)idx * _partBytes;
            int n = (int)Math.Min(length - written, _partBytes - off);

            Part part = GetOrOpenPart(idx);
            if (part == null) return;

            bool complete;
            lock (part)
            {
                if (part.Closed || part.Complete) { written += n; continue; }
                try
                {
                    part.Stream.Seek(off, SeekOrigin.Begin);
                    part.Stream.Write(bytes, (int)written, n);
                }
                catch (Exception ex)
                {
                    _fault = ex;
                    System.Diagnostics.Debug.WriteLine("[分片落盘] 写临时片失败：" + ex.Message);
                    return;
                }
                AddCoverage(part.Coverage, off, off + n - 1);   // 闭区间
                complete = IsPartComplete(part, idx);
            }

            if (complete) _mergeWake.Set();
            written += n;
        }
    }

    private Part GetOrOpenPart(int idx)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            Part p;
            if (_parts.TryGetValue(idx, out p)) return p;

            try
            {
                Directory.CreateDirectory(_partsDir);
                // ⚠️ 缓冲只用 64 KB：跑 512 路时同时打开的临时片可能上百个，
                //    1 MB 缓冲就是几百 MB 常驻，GC 与内存压力会直接把速度拖死。
                var fs = SafeFileStream.Open(PartPath(idx), FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.None);
                p = new Part { Stream = fs };
                _parts[idx] = p;
                return p;
            }
            catch (Exception ex)
            {
                _fault = ex;
                System.Diagnostics.Debug.WriteLine("[分片落盘] 打开临时片失败：" + ex.Message);
                return null;
            }
        }
    }

    private string PartPath(int idx)
    {
        return Path.Combine(_partsDir, idx.ToString("D8") + ".part");
    }

    private long PartLength(int idx)
    {
        long start = (long)idx * _partBytes;
        long end = Math.Min(start + _partBytes, _total > 0 ? _total : long.MaxValue);
        return end - start;
    }

    private bool IsPartComplete(Part part, int idx)
    {
        long len = PartLength(idx);
        if (len <= 0) return true;
        return part.Coverage.Count == 1 && part.Coverage[0].S == 0 && part.Coverage[0].E == len - 1;
    }

    /// <summary>把新区间并进已覆盖区间表（区间数很少，线性扫描足够）。</summary>
    private static void AddCoverage(List<(long S, long E)> coverage, long start, long end)
    {
        if (end < start) return;

        int i = 0;
        while (i < coverage.Count && coverage[i].E + 1 < start) i++;

        long s = start, e = end;
        while (i < coverage.Count && coverage[i].S <= e + 1)
        {
            if (coverage[i].S < s) s = coverage[i].S;
            if (coverage[i].E > e) e = coverage[i].E;
            coverage.RemoveAt(i);
        }
        coverage.Insert(i, (s, e));
    }

    private void MergeLoop()
    {
        while (!_stop)
        {
            try
            {
                if (_fault != null) { _mergeWake.Wait(500); continue; }

                long merged = Volatile.Read(ref _mergedOffset);
                if (_total > 0 && merged >= _total) break;

                int idx = (int)(merged / _partBytes);
                Part part = PeekPart(idx);
                if (part == null || !IsCompleteLocked(part, idx))
                {
                    _mergeWake.Wait(200);
                    _mergeWake.Reset();
                    continue;
                }

                long len = PartLength(idx);
                if (!AppendToTarget(part, idx, len))
                {
                    _mergeWake.Wait(200);
                    continue;
                }

                Volatile.Write(ref _mergedOffset, merged + len);
                CloseAndDropPart(idx);

                // 合并完一片 → 唤醒可能正等背压的写入方。
                _mergeWake.Set();
            }
            catch (Exception ex)
            {
                _fault = ex;
                System.Diagnostics.Debug.WriteLine("[分片落盘] 合并失败：" + ex.Message);
                _mergeWake.Wait(500);
            }
        }
    }

    private Part PeekPart(int idx)
    {
        lock (_gate)
        {
            Part p;
            return _parts.TryGetValue(idx, out p) ? p : null;
        }
    }

    private bool IsCompleteLocked(Part part, int idx)
    {
        lock (part) return !part.Closed && IsPartComplete(part, idx);
    }

    private bool AppendToTarget(Part part, int idx, long len)
    {
        // 先关掉写句柄：保证临时片的数据真的落到文件里，且合并读的时候没人再写它。
        lock (part)
        {
            if (part.Closed) return false;
            if (part.Stream != null)
            {
                try { part.Stream.Flush(); } catch { /* 合并前先关写句柄：Flush 失败由下面 src.Length < len 的长度复核兜住（不满足就不合并）。 */ }
                try { part.Stream.Dispose(); } catch { /* 同上：释放失败后仍会按长度复核，短了就不合并、留待重下。 */ }
            }
            part.Closed = true;
        }

        if (_target == null)
        {
            _target = SafeFileStream.Open(_path, FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.Read | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan);
            long mergedNow = Volatile.Read(ref _mergedOffset);
            if (_target.Length != mergedNow) _target.SetLength(mergedNow);
        }

        string file = PartPath(idx);
        if (!File.Exists(file)) return false;

        using (var src = SafeFileStream.Open(file, FileMode.Open, FileAccess.Read,
                   FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan))
        {
            if (src.Length < len) return false;

            var buffer = new byte[1024 * 1024];
            long left = len;
            while (left > 0)
            {
                int want = (int)Math.Min(buffer.Length, left);
                int read = src.Read(buffer, 0, want);
                if (read <= 0) return false;
                _target.Write(buffer, 0, read);
                left -= read;
            }
        }

        _target.Flush();
        return true;
    }

    private void CloseAndDropPart(int idx)
    {
        lock (_gate)
        {
            Part p;
            if (_parts.TryGetValue(idx, out p))
            {
                lock (p)
                {
                    if (!p.Closed)
                    {
                        if (p.Stream != null)
                        {
                            try { p.Stream.Flush(); } catch { /* 丢弃这一片的收尾：Flush / Dispose 失败不影响接下来按覆盖表重下该片。 */ }
                            try { p.Stream.Dispose(); } catch { /* 同上：片流释放失败无补救。 */ }
                        }
                        p.Closed = true;
                    }
                }
                _parts.Remove(idx);
            }
        }

        try
        {
            string file = PartPath(idx);
            if (File.Exists(file)) File.Delete(file);
        }
        catch
        {
            // 删不掉不影响正确性：下次续传会清空整个临时目录。
        }
    }

    private void ClearPartsDir()
    {
        try
        {
            if (!Directory.Exists(_partsDir)) return;
            foreach (var f in Directory.GetFiles(_partsDir, "*.part"))
            {
                try { File.Delete(f); } catch { /* 临时片删不掉不影响正确性：目录留着，下次续传会再清一遍。 */ }
            }
            try { Directory.Delete(_partsDir); } catch { /* 同上：目录非空或有句柄时删不掉，留着无害。 */ }
        }
        catch
        {
            // 最外层兜底：清临时目录是尽力而为，失败最多留点残片，下次续传再清。
        }
    }
}
