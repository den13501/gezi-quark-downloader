// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 下载调度的纯计算规则（放在 Core 是为了让 GeZi.SelfTest 能直接断言边界，且不反向依赖 Providers）。
    ///
    /// <para>
    /// 🚨 本次抽取是**行为等价重构**：块大小算法此前已在 DownloadService.AdaptiveTailSliceBytes 里实现
    /// （对齐 YunX 的 TARGET_SECONDS=5 / MAX_ELASTIC_BLOCK=4MB）。本类只是把同一段算式变成可单测的纯函数，
    /// 供未来接线使用；本轮**没有**改变任何调用点的取值，也没有新增任何默认开启的能力。
    /// </para>
    ///
    /// <para>
    /// 硬约束：所有方法必须是纯函数（无 I/O、无静态可变状态、无副作用），
    /// 且「速度测不出来」时一律返回 0，调用方必须保持原值 —— 绝不把块算成 0 或极小值。
    /// </para>
    /// </summary>
    public static class DownloadSizing
    {
        /// <summary>速度自适应块的秒数支点（对齐对照来源的 TARGET_SECONDS）。</summary>
        public const double TargetSeconds = 5.0;

        /// <summary>自适应块的绝对上限（对齐对照来源的 MAX_ELASTIC_BLOCK）。</summary>
        public const long MaxSliceBytes = 4L * 1024 * 1024;

        /// <summary>缺口的默认等价上界（与现有固定并发上限一致，见 ThreadAllocator.DefaultBudget）。</summary>
        public const int DefaultInflightCap = 512;

        /// <summary>共写写合并：机械盘单批最多多少个包（现状值，逐字等价）。</summary>
        public const int HddBatchMaxCount = 512;

        /// <summary>共写写合并：机械盘单批最多多少字节（现状值，逐字等价）。</summary>
        public const long HddBatchMaxBytes = 64L * 1024 * 1024;

        /// <summary>
        /// 🚨 2026-11-14：该来源给的哈希元数据是否可信（决定收尾跑不跑全量哈希）。
        ///
        /// <para>
        /// 🚨 只有夸克(0) 命中这条：2026-10-24 全量逐字节比对坐实它的 md5 与真实内容不符
        /// （本地与服务器完全一致，但两者都不等于接口声称的 md5）。
        /// 对夸克跑全量 SHA-256 的结论恒为「元数据不可信、文件可用」，
        /// 代价却是把整个文件顺序读一遍（22GB ⇒ 110~220 秒，用户体感「卡在 99%」）。
        /// </para>
        /// <para>
        /// ⚠️ UC(1) **不在**这个名单里。2026-11-14 复查日志时发现「UC 与夸克同协议族所以
        /// 哈希一样不可信」这句话**从来没有 UC 的全量比对证据**（`记忆/4-融合引擎与落盘.md`
        /// 里那份 `api md5 1c7741… vs local md5 745515…` 是夸克的）。
        /// 而 UC 的日志里反而出现过「内容校验：MD5 校验通过」，也有过「接口没提供哈希」。
        /// 两种结论并存 ⇒ 不能拿推断当事实，UC 恢复信任（行为与加这条规则之前一致）。
        /// 真要再放宽，必须先补一份 UC 的全量逐字节比对。
        /// </para>
        /// <para>
        /// 阿里(2) / 迅雷(3) 的哈希是准的，保持信任（行为不变）。
        /// 未知值（负数、越界）一律按「可信」处理 —— 宁可多跑一次哈希，也不放过真正的损坏。
        /// </para>
        /// </summary>
        public static bool TrustsExpectedHash(int panKind)
        {
            // 0 = Quark（见 GeZi.Core.Api.PanKind）；其余一律信任
            return panKind != 0;
        }

        /// <summary>
        /// 顺序写的内存重排窗口（字节）：全局唯一公式，规划层与落盘层共用同一份。
        /// </summary>
        /// <remarks>
        /// 2026-11-22：这个值原来只长在 FusionDownloader.BuildOptions 里，分片规划完全
        /// 不知道窗口有多大 —— 512 路 + 13.8GB 时算出 3.21MB 片长，窗口只装得下 40 片，
        /// 其余 472 个 worker 全卡在背压里，实测 1.47 MB/s。抽出来是为了让
        /// 「片长 <= 窗口 / 并发」这条约束能在规划阶段就成立。
        /// </remarks>
        public static long SequentialWindowBytes(int parallel)
        {
            int eff = parallel > 0 ? parallel : 1;
            long win = (long)eff * 512L * 1024L;
            if (win < 32L * 1024 * 1024) win = 32L * 1024 * 1024;
            long cap = eff <= 512 ? 128L * 1024 * 1024
                : eff <= 1024 ? 256L * 1024 * 1024
                : 384L * 1024 * 1024;
            if (win > cap) win = cap;
            return win;
        }

        /// <summary>
        /// 🚨 2026-11-14：共写落盘的内存写缓冲上限（字节）。0 表示不限（老语义）。
        ///
        /// <para>
        /// 以前恒为 0 ⇒ <c>ConcurrentPacketBuffer.BufferSize</c> 取 <c>long.MaxValue</c> ⇒
        /// <c>StopAddingIfLimitationExceeded</c> 永不触发 ⇒ 写盘跟不上时队列无限增长。
        /// 机械盘只能写 6 MB/s 而网络能下 24 MB/s 时，差额全堆在内存里，
        /// 100 秒就是 1.8 GB —— 这是用户「越下越卡」的直接来源。
        /// </para>
        /// <para>
        /// 设限后：队列满 → 生产端等待写盘腾空间 → 下载自动降到磁盘速度。
        /// 不卡、不 OOM，且进度与磁盘真实写入一致。
        /// </para>
        /// </summary>
        /// <summary>
        /// 这个任务在磁盘上要预留多少字节。
        /// </summary>
        /// <remarks>
        /// 2026-11-22：顺序写换成分片落盘后，同一时刻磁盘上同时存在
        /// 「已合并的目标文件」和「还没合并的临时分片」，峰值是文件大小的 2 倍
        /// （合并完一片就删一片，稳态回落到 1 倍）。共写是预分配，1 倍就够。
        /// 磁盘提示按这个数算，否则用户看到「空间够」却在合并时写失败。
        /// </remarks>
        public static long RequiredDiskBytes(long fileBytes, bool sequential)
        {
            if (fileBytes <= 0) return 0;
            if (!sequential) return fileBytes;
            // 极端大文件也不至于溢出：long 上限 9.22e18，两倍到不了。
            return fileBytes * 2;
        }

        /// <param name="isHdd">目标文件所在盘是否为机械盘。</param>
        public static long MemoryBufferBytes(bool isHdd)
        {
            // 2026-11-19 改：从「每任务固定 512 / 256 MB」改成「全局预算按任务切分」。
            //
            // 原来的账：机械盘每任务 512 MB，默认 3 个任务 = 1.5 GB 的队列上限，
            // 调到 6 个任务 = 3 GB。用户报「内存占用太大」的大头就是这里 ——
            // 而成熟下载器的磁盘缓存是几十 MB 量级（aria2 默认 16 MiB，
            // qBittorrent 建议 64~128 MiB），我们比它们高一个数量级。
            //
            // 现在：全场共享 128 MB 写入队列，按同时在跑的任务数均分，
            // 机械盘单任务上限 64 MB（吸收突发仍然够：机械盘写 6 MB/s 时
            // 64 MB 相当于 10 秒的缓冲），固态 32 MB，下限 16 MB（再小会频繁背压）。
            //
            // 为什么敢砍：队列的作用只是「网络快过磁盘时先存一下」，
            // 真正决定吞吐的是磁盘顺序写速度，不是队列深度。深度翻倍换不来速度，
            // 只会把内存搬到托管堆里排队、被 GC 提升到 gen2、回收后也不还给系统 ——
            // 表现就是工作集只涨不降。
            int tasks = PlannedTasks < 1 ? 1 : PlannedTasks;
            long total = TotalMemoryBudgetBytes;
            long perTask = total / tasks;
            long cap = isHdd ? 64L * 1024 * 1024 : 32L * 1024 * 1024;
            if (perTask > cap) perTask = cap;
            if (perTask < 16L * 1024 * 1024) perTask = 16L * 1024 * 1024;
            return perTask;
        }

        /// <summary>全场写入队列的总内存预算（字节）。128 MB 是 aria2/qBittorrent 量级的上沿。</summary>
        public const long TotalMemoryBudgetBytes = 128L * 1024 * 1024;

        /// <summary>
        /// 计划同时运行的任务数，用来切分写入队列预算。默认 3（与
        /// <c>Settings.ConcurrentTasks</c> 默认值一致），由界面在开批前写入。
        /// </summary>
        public static int PlannedTasks = 3;

        /// <summary>
        /// <summary>
        /// 🚨 2026-11-07 修「单文件吃不满线程」：算连接预算的批次分母。
        /// 单文件批次按 1 算（不该被分母压到 ~170）；多任务保持原均分逻辑。
        /// 抽成纯函数便于自检钉死，避免以后又被改回去。
        /// </summary>
        public static int PlannedConcurrency(int jobCount, int maxConcurrent)
        {
            int planned = jobCount < maxConcurrent ? jobCount : maxConcurrent;
            if (planned < 1) planned = 1;
            if (jobCount == 1) planned = 1;
            return planned;
        }

        /// <summary>
        /// 🚨 2026-11-07 初版：把配置里的「落盘方式」旧值归一到共写(1)。
        /// 2026-11-19 起行为已变：0（顺序写）**原样保留**，未知值/老枚举名归一为 2（自动，
        /// 按介质选），见下方正文注释。老 GeZi.config.xml 里可能存 0 / -1 / Sequential / Auto，
        /// 无论哪种都不抛异常（这个函数存在的意义就是不让一份老配置毁掉其他字段）。
        /// 抽到 Core 是为了让自检能直接覆盖，不依赖 WPF 主程序。
        /// </summary>
        public static int NormalizeStorageMode(string raw)
        {
            // 2026-11-19 改：0 = 顺序写、1 = 共写、2 = 自动（按介质选）。
            //
            // 原来把 0（顺序）归一成 1（共写），是 2026-11-07「用户不要顺序写」那次
            // 一刀切的结果。现在用户明确要求把顺序写加回来给机械盘用，
            // 所以 0 必须原样保留；未知值/老枚举名也不再强行归到共写，而是归到「自动」——
            // 自动在机械盘上选顺序、固态上选共写，两边都拿到各自最优。
            if (string.IsNullOrWhiteSpace(raw)) return 2;
            string v = raw.Trim();

            if (v.Equals("Sequential", System.StringComparison.OrdinalIgnoreCase)
                || v.Equals("SequentialFile", System.StringComparison.OrdinalIgnoreCase)
                || v.Equals("Ordered", System.StringComparison.OrdinalIgnoreCase)) return 0;
            if (v.Equals("SharedFile", System.StringComparison.OrdinalIgnoreCase)
                || v.Equals("Shared", System.StringComparison.OrdinalIgnoreCase)) return 1;
            if (v.Equals("Auto", System.StringComparison.OrdinalIgnoreCase)) return 2;

            int n;
            if (int.TryParse(v, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out n))
            {
                if (n <= 0) return 0;
                if (n == 1) return 1;
                return 2;
            }
            return 2;
        }

        /// <summary>
        /// 把设置值 + 目标盘介质解析成最终落盘方式：0 = 顺序写，1 = 共写。
        ///
        /// <para>
        /// 顺序写给机械盘：全程按偏移递增写，磁头几乎不用跳；
        /// 共写给固态：没有寻道代价，共写还能边下边看。
        /// </para>
        /// </summary>
        public static int ResolveStorageMode(int setting, bool isHdd)
        {
            if (setting == 0) return 0;
            if (setting == 1) return 1;
            return isHdd ? 0 : 1;
        }

        /// <summary>
        /// 🚨 2026-11-07：混合网盘批次里，**某一桶**能用的连接预算。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 「继续下载」一批里可能同时有夸克、UC、阿里、迅雷的记录，
        /// 必须按网盘分桶各算一次分配（见 <c>MainWindow.AllocateThreadsByPan</c>）。
        /// </para>
        /// <para>
        /// ⚠️ 关键在于 **不能每个桶都给满 512**：<c>ThreadAllocator.Allocate</c> 在
        /// <c>n == 1</c> 时会直接返回 <c>perFileCap</c>（源码注释「单文件：保持原行为」），
        /// 四个桶各 1 个文件就是 夸克 512 + UC 256 + 阿里 64 + 迅雷 16 = 848 路，
        /// 直接绕过 512 总预算。
        /// </para>
        /// <para>
        /// ⇒ 按桶内任务数占比分摊。单桶（= 单网盘批，整批都在一家）时占比为 1、
        /// 得满额，**与改造前逐字等价**。
        /// </para>
        /// <para>
        /// ⚠️ 这里**不做** <c>⌈n/concurrency⌉</c> 的批次放大 ——
        /// <c>Allocate</c> 内部已经按同一口径放大过 <c>effBudget</c>，外部再乘就是双重放大。
        /// </para>
        /// </remarks>
        /// <param name="totalBudget">总连接预算（= <c>ThreadAllocator.DefaultBudget</c> 512）。</param>
        /// <param name="bucketCount">这一桶里有多少个任务。</param>
        /// <param name="totalCount">整批任务总数（所有桶之和）。</param>
        /// <param name="minPerFile">每文件下限，保证小批不会被算成 0。</param>
        /// <returns>该桶可用的预算，恒 ≥ <paramref name="minPerFile"/>。</returns>
        public static int PanBucketBudget(int totalBudget, int bucketCount, int totalCount, int minPerFile)
        {
            if (totalBudget <= 0) return minPerFile > 0 ? minPerFile : 1;
            if (totalCount <= 0 || bucketCount <= 0) return minPerFile > 0 ? minPerFile : 1;
            if (bucketCount > totalCount) bucketCount = totalCount;

            long b = (long)totalBudget * bucketCount / totalCount;
            int r = b > int.MaxValue ? int.MaxValue : (int)b;
            if (r < minPerFile) r = minPerFile;
            if (r > totalBudget) r = totalBudget;
            return r;
        }

        /// <summary>
        /// 速度自适应末段补片粒度：块 ≈ 单连接 5 秒能下完的量，夹在 [minBytes, MaxSliceBytes]。
        /// </summary>
        /// <param name="avgPerConnBps">平均单连接速度（字节/秒）；≤0 表示还没测出来。</param>
        /// <param name="minBytes">下限（调用方传 TailRefillMinBytes，默认 256KB）。</param>
        /// <returns>算出的块大小；0 表示「速度测不出来，调用方保持原值」。</returns>
        public static long AdaptiveSliceBytes(double avgPerConnBps, long minBytes)
        {
            if (avgPerConnBps <= 0 || minBytes <= 0)
                return 0;

            double want = avgPerConnBps * TargetSeconds;
            if (want < minBytes) want = minBytes;
            if (want > MaxSliceBytes) want = MaxSliceBytes;
            return (long)want;
        }

        /// <summary>
        /// 在飞分片配额推导（对照来源按其可用内存推导、封顶 512 的思路）。
        ///
        /// <para>
        /// 🚨 本轮**仅提供纯函数**，默认产出固定值 512，与现状逐字等价；
        ///    是否按可用内存接线属于待确认项，本轮不接。
        /// </para>
        /// </summary>
        /// <param name="availableBytes">可用内存字节数；≤0 表示拿不到，退回默认等价。</param>
        /// <param name="bytesPerInflight">单个在飞分片的内存预算（读缓冲 + 重排窗口摊销）。</param>
        /// <returns>推导出的在飞上限；恒不小于 1，且不大于 DefaultInflightCap。</returns>
        public static int InflightCap(long availableBytes, long bytesPerInflight)
        {
            // 默认等价：拿不到内存信息或预算非法时，一律返回现有固定上限。
            // 这样未接线的调用方拿到的值与改造前完全相同。
            if (availableBytes <= 0 || bytesPerInflight <= 0)
                return DefaultInflightCap;

            long byBudget = availableBytes / bytesPerInflight;
            if (byBudget < 1) byBudget = 1;
            if (byBudget > DefaultInflightCap) byBudget = DefaultInflightCap;
            return (int)byBudget;
        }

        /// <summary>尾部收缩：剩余量不足 workers×块时，把块压到 remaining/workers（下限 minBytes，上限 base）。</summary>
        public static long TailShrink(long remaining, int workers, long baseSlice, long minBytes)
        {
            if (remaining <= 0 || baseSlice <= 0 || minBytes <= 0) return 0;
            int w = workers < 1 ? 1 : workers;
            long limit = 0;
            try { limit = (long)w * baseSlice; } catch { return 0; }
            long result;
            if (remaining <= limit)
            {
                result = remaining / w;
                if (result < minBytes) result = minBytes;
                if (result > baseSlice) result = baseSlice;
            }
            else
            {
                result = baseSlice;
            }
            return result;
        }
    }
}
