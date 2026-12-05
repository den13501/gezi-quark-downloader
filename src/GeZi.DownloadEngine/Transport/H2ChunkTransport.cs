// GeZi 鸽子下载器
// Copyright (C) 2026 GeZi contributors
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// 取流实现：HTTP/2 多路复用（WinHTTP + WinHttpHandler）。
//
// 为什么要有它：
//   原来的 h1 实现每个分片占一条 TCP。512 路并发 = 512 条连接到 CDN，
//   启动瞬间要打 512 次 TLS 握手，代理/路由器/网卡全在这里排队，
//   用户体感就是「一开始卡住、速度曲线一蹦一蹦」。
//   夸克下载 CDN 实测支持 h2：ALPN 协商到 h2，服务端给 128 条并发流/连接、
//   16MB 最大帧。少几条 TCP 就能承载几百路分片。
//
// 为什么是 8 条连接 × 96 条流：
//   · 服务端每连接上限 128 条流，96 只用到 75%，留出余量 ——
//     顶满上限时任何一个探测/重试请求都会让瞬时流数超限，服务端直接
//     GOAWAY 关掉整条连接，那条连接上所有分片同时失败（实测日志里那句
//     `An error occurred while sending the request` 就是这么来的）。
//   · 8 × 96 = 768 个槽，对 512 路并发留 50% 余量，抢占和重试都塞得下。
//   · 连接数越多，故障域越小：一条连接挂掉最多带走 96 个分片，而不是 128。
//   · 拥塞窗口是每条 TCP 独立的。8 条连接 = 8 个独立窗口，
//     丢包只影响其中一条，不会像 4 条时那样一次收缩带走四分之一带宽。
//   · 顺带绕开 WinHTTP 的 h2 连接级窗口不可调的问题：窗口不够大时，
//     分片摊到多条连接上照样能跑满。
//   · 8 次握手的代价对比原来 512 次，可以忽略。
//
// ⚠️ 这是**可选**通道，默认不启用（见 FusionDownloader 里 job.UseH2 的判断）。
//    环境变量 GEZI_H2=1 才切过来，为的是能和 h1 直接对比、出问题一键退回。

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Support;
using GeZi.DownloadEngine.Framework;

namespace GeZi.DownloadEngine.Transport
{
    /// <summary>
    /// 基于 <see cref="WinHttpHandler"/> 的 HTTP/2 取流实现。
    /// </summary>
    public sealed class H2ChunkTransport : IChunkTransport
    {
        /// <summary>共享单例。</summary>
        public static readonly H2ChunkTransport Instance = new H2ChunkTransport();

        /// <summary>
        /// 池子的**兜底**初建条数（回调 <see cref="DesiredConnections"/> 时用不到它了）。
        ///
        /// <para>
        /// 🚨 2026-11-21 的两次实验：
        /// </para>
        /// <list type="number">
        /// <item>先试固定 16 条 —— **无效**。日志 <c>连接数=16 在途分布 96/96/96/96/96/32/0×10</c>：
        /// 512 路 ÷ 96 = 5.33，填满优先只碰前 6 条，另 10 条一次 WINDOW_UPDATE 都没发过，
        /// 窗口总量等于没加，还多付了 10 次握手（同轮出现 <c>退役=3</c>）。</item>
        /// <item>再改回固定 8，然后改成**按并发档位算**（见 <see cref="DesiredConnections"/>）——
        /// 这才是对的：连接数必须由「这次要跑多少路」决定，既不能多建空转，也不能少建让请求排队。</item>
        /// </list>
        /// <para>
        /// 这个常量保留作兜底与文档用途，正常路径不再读它。
        /// </para>
        /// </summary>
        public const int InitialConnections = 8;

        /// <summary>
        /// 每个 host 最多开几条 h2 连接（默认 48，够 48×96=4608 路流）。
        /// <para>
        /// 🚨 T53：从常量改成可配置（配置项 <c>H2MaxConnections</c>）。默认值不动，
        /// 行为与改造前逐字等价；给低配机器/受控网络留一个不用改代码就能收窄的旋钮。
        /// 范围夹在 [2, 64]：低于 2 连探测都没法做，高于 64 只会让服务端更快踢连接。
        /// </para>
        /// </summary>
        public static int MaxConnections
        {
            get { return _maxConnections; }
            set { _maxConnections = value < 2 ? 2 : (value > 64 ? 64 : value); }
        }

        private static int _maxConnections = 48;

        /// <summary>
        /// 单条连接允许的在途流数，96 = 服务端上限（128）的 75%。
        /// <para>
        /// 🚨 2026-11-21 实测修正：上两版把它设成 48，等于把并发上限砍掉一半
        /// （32 条 × 48 = 1536 路封顶），永远追不上 h1 开 3000 线程的 3000 路。
        /// 而服务端给每个并发请求的速率，h1 与 h2 几乎相同（10 KB/s vs 7.7 KB/s）——
        /// 也就是说总速 ≈ 并发路数 × 每路速率，并发不够就是慢。
        /// 放到 96 后 32 × 96 = 3072 路，才和 h1 的 3000 线程对等，
        /// 而 TCP 只要 32 条（h1 要 3000 条）。
        /// </para>
        /// <para>
        /// 为什么不到 128：顶满上限时任何探测/重试都会让瞬时流数超限，
        /// 服务端直接 GOAWAY 关掉整条连接，那条连接上的分片一起失败
        /// （2026-11-21 上午 4 条 × 128 流就是这么崩的）。96 留 25% 余量。
        /// </para>
        /// </summary>
        public const int MaxStreamsPerConnection = 96;

        /// <summary>连续失败几次就判定这条连接坏了、换一条新建的。</summary>
        private const int FailuresBeforeRetire = 3;

        /// <summary>
        /// 当前每条连接允许的在途流数（自适应）。
        /// <para>
        /// 实测（2026-11-21）：满速 96 流 × 8 连接能把夸克 CDN 冲到 40.55 MB/s，
        /// 但服务端随即逐条关连接（40.55 → 27.62 → 8.48 → 失败），
        /// 而引擎的重试是「原样再来一次」，于是每次重试都再被按下去，三次用完文件就失败。
        /// </para>
        /// <para>
        /// 所以这里做一档刹车：一旦有连接因故障退役，就把在途上限降一档
        /// （96 → 72 → 54 → 40 → 30 → 24），让重试以更低强度恢复；
        /// 之后每成功打开若干请求就慢慢升回去。目标不是「永远最快」，
        /// 而是「稳定在服务端愿意给的那一档」。
        /// </para>
        /// </summary>
        private static int _limitPerConn = MaxStreamsPerConnection;

        /// <summary>刹车下限：再低就吃不满带宽了。</summary>
        private const int MinStreamsPerConnection = 24;

        /// <summary>升档判据：连续成功打开这么多个请求且期间没有连接退役，就升一档。</summary>
        private const int SuccessesPerStepUp = 400;

        private static int _successSinceRetire;

        /// <summary>诊断日志出口（由 FusionDownloader 注入）。只在档位变化时写，不刷屏。</summary>
        public static Action<string> Log;

        private static long _lastStepDownTicks;

        /// <summary>探测式回升的间隔：每这么长时间无条件试升一档。</summary>
        private const int ProbeUpMs = 10_000;

        private static long _lastPoolReportTicks;

        /// <summary>
        /// 每 20 秒打一次「在途分布」。
        /// <para>
        /// 用来分辨两种完全不同的低俗现象 —— 没有这行日志只能靠猜：
        /// · 8 条连接都在跑、每条只分到 0.6MB/s → 服务端按 IP 限总速，认了；
        /// · 只有 1 条连接在跑、其余 7 条是 0        → 连接池出问题，要修。
        /// </para>
        /// </summary>
        private static void MaybeReportPool(string host, List<Conn> pool, bool force = false)
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _lastPoolReportTicks);
            if (!force && last != 0 && now - last < 20 * TimeSpan.TicksPerMillisecond * 1000) return;
            Interlocked.Exchange(ref _lastPoolReportTicks, now);

            int retired = 0;
            // 枚举副本：ReviveAll 会在 _gate 内替换池元素，直接枚举原 List
            // 会抛「集合已修改」—— 连打日志都可能把下载炸掉。
            List<Conn> snapshot;
            try { lock (Instance._gate) snapshot = new List<Conn>(pool); }
            catch { return; }
            var parts = new List<string>(snapshot.Count);
            foreach (var c in snapshot)
            {
                if (c.Retired) { retired++; parts.Add("退"); continue; }
                parts.Add(Volatile.Read(ref c.InFlight).ToString());
            }
            WriteLog("[h2] " + host + " 连接数=" + pool.Count + " 在途分布 " + string.Join("/", parts)
                + " 上限=" + Volatile.Read(ref _limitPerConn) + " 退役=" + retired);
        }

        private static void WriteLog(string msg)
        {
            var h = Log;
            if (h == null) return;
            try { h(msg); } catch { /* 日志回调是外部注入的：写日志失败不能反过来打断连接池或请求。 */ }
        }

        /// <summary>
        /// 连接因故障退役时的钩子。
        /// <para>
        /// 2026-11-21 复盘：**这里原来会降档，而这就是 40MB/s 掉到 5MB/s 的元凶。**
        /// 13:37 的 edb0981（只有 8 连接 × 96 流、没有任何刹车）跑出 40.55 MB/s；
        /// 13:43 加上自适应刹车之后，13:45 那轮 24.43 撑了 20 秒就崩到 4.15 并且再没回来。
        /// 原因很直接：服务端限流一旦触发，把客户端并发从 96 流降到 24 流并不会让它解除，
        /// 反而在服务端恢复之后把速度也一起钉死在低位 —— 回升要等 10 秒一次、
        /// 每次 8 流，追回来时这一轮早就过去了。
        /// </para>
        /// <para>
        /// 所以这里只记录、不降档。坏连接照样退役重建（那部分是必要的），
        /// 但不再让单条连接的故障拖累全局上限。
        /// </para>
        /// </summary>
        private static void StepDown()
        {
            Interlocked.Exchange(ref _successSinceRetire, 0);
            Interlocked.Exchange(ref _lastStepDownTicks, DateTime.UtcNow.Ticks);
        }

        // ---------------- AIMD 动态并发（目标速度闭环） ----------------
        //
        // 服务端给的总带宽有限，且**按并发摊薄**：并发翻倍，单流速率接近腰斩，
        // 总速只是缓慢爬（实测 512 路 79KB/s → 1024 路 16KB/s → 976 路 7.7KB/s）。
        // 所以"开多少路"没有固定正确答案，必须闭环去追：
        //   速度低于目标 → 加并发（试探服务端还能不能给更多）
        //   速度高于目标 → 减并发（主动收，别等触发风控）
        //   连接故障     → 大幅减（StepDown，已经踩线了）
        // 这就是 TCP 拥塞控制的 AIMD，只不过旋钮是"并发流数"。
        //
        // 目标取自全局限速值：用户设"限速 20MB/s"，这里就以 20MB/s 为目标，
        // 既不会超过 20 去惹风控，又能在服务端只给 10 时自动加并发去够。

        private static long _lastReviveTicks;
        private static long _aimdBytes;
        private static long _aimdLastTicks;
        private static bool _aimdOn;

        /// <summary>开关 AIMD（目标速度 &gt; 0 时才真正生效）。</summary>
        public static void EnableAimd(bool on)
        {
            _aimdOn = on;
        }

        /// <summary>
        /// 当前任务期望的总流数（并发档位），由 <c>FusionDownloader</c> 在任务开始时设置。
        ///
        /// <para>
        /// 🚨 2026-11-21 新增。h2 的吞吐几乎完全由连接数决定：
        /// <c>吞吐 ≈ 连接数 × 连接窗口 ÷ RTT</c>（窗口实测接近默认的 64 KB）。
        /// 而连接数是按「96 流/连接填满」出来的 —— 也就是说并发档位直接决定该开几条连接。
        /// </para>
        /// <para>
        /// 不告诉它这个数，池子就永远按固定的 8 条来：1024 路时 8 × 96 = 768 是容量上限，
        /// 剩下的 256 路全卡在 <c>Slots.WaitAsync</c> 上排队，档位形同虚设。
        /// 128 路时反过来 —— 8 条只用了 2 条，另外 6 条白建了 6 次 TCP+TLS 握手。
        /// </para>
        /// <para>
        /// ⚠️ 静态字段，多任务并发时会互相覆盖。目前调度器一次只跑一个融合任务，
        /// 且同一块盘只允许一个任务写入；真要多任务并行，这个值要改成按 host 或按任务存。
        /// </para>
        /// </summary>
        private static int _targetStreams = 512;

        /// <summary>设置本次任务的并发档位（分片流总数），决定了池子该开几条连接。</summary>
        public static void SetTargetStreams(int streams)
        {
            if (streams < 1) streams = 1;
            if (streams > GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency)
                streams = GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency;
            Volatile.Write(ref _targetStreams, streams);
        }

        /// <summary>
        /// 按当前目标流数算出该开几条连接。多留一条余量：
        /// 探测 / 重试 / moov 这类临时请求不占分片名额，但会抢流槽。
        /// </summary>
        private static int DesiredConnections()
        {
            return ConnectionsFor(Volatile.Read(ref _targetStreams));
        }

        /// <summary>
        /// 给定分片流总数，该开几条 h2 连接（纯函数，T56 用自检钉住）。
        /// <para>
        /// 规则：每条连接最多承载 <see cref="MaxStreamsPerConnection"/> 条流，向上取整后
        /// 多留一条给探测/重试/moov；下限 2、上限 <see cref="MaxConnections"/>（可配置，默认 48）。
        /// 这条公式决定「512 路只有几 MB/s」还是「能吃满带宽」，改错自检能立刻发现。
        /// </para>
        /// </summary>
        public static int ConnectionsFor(int streams)
        {
            if (streams < 1) streams = 1;

            int need = (streams + MaxStreamsPerConnection - 1) / MaxStreamsPerConnection + 1;
            if (need < 2) need = 2;
            if (need > MaxConnections) need = MaxConnections;
            return need;
        }

        /// <summary>
        /// 每秒最多一次，把所有「退役且无在途」的连接重建回池子。
        /// <para>
        /// 这一条不能挂在 AIMD 里。AIMD 只在用户设了限速时才开，而连接全退役
        /// 恰恰是不设限速那几轮出的——16:35 那次 32 条全退役后一条都回不来，
        /// 每个分片都拿到「连接池已满且全部占用」，整个任务直接失败。
        /// 恢复是基础设施，不能依赖可选功能。
        /// </para>
        /// </summary>
        private static void MaybeReviveAll()
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _lastReviveTicks);
            if (now - last < TimeSpan.TicksPerSecond) return;
            if (Interlocked.CompareExchange(ref _lastReviveTicks, now, last) != last) return;
            WatchConnectionThroughput();
            ReviveAll();
        }

        private static void AddSample(int bytes)
        {
            if (_aimdOn) Interlocked.Add(ref _aimdBytes, bytes);
        }

        /// <summary>每秒评估一次：速度与目标差多少，就调一档并发。</summary>
        private static void AimdTick()
        {
            if (!_aimdOn) return;

            long target = 0;
            try { target = GlobalRateLimiter.Instance.Rate; } catch { /* 读全局限速失败就当作不限速（target<=0 直接返回），只影响自适应并发档位，不影响下载。 */ }
            if (target <= 0) return;   // 没设限速 = 没有目标，不干预

            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _aimdLastTicks);
            if (last != 0 && now - last < TimeSpan.TicksPerSecond) return;
            long bytes = Interlocked.Exchange(ref _aimdBytes, 0);
            Interlocked.Exchange(ref _aimdLastTicks, now);
            if (last == 0) return;     // 第一个采样点只做基准

            double speed = bytes;      // 1 秒窗口，字节数即 B/s


            if (speed < target * 0.9)
            {
                // 没吃满：加并发（每次 +4 流/连接，最多到上限）
                int cur = Volatile.Read(ref _limitPerConn);
                if (cur < MaxStreamsPerConnection)
                {
                    int next = cur + 4;
                    if (next > MaxStreamsPerConnection) next = MaxStreamsPerConnection;
                    Volatile.Write(ref _limitPerConn, next);
                    WriteLog("[h2] AIMD 加并发 → " + next + " 流/连接（实测 "
                        + (bytes / 1024) + " KB/s，目标 " + (target / 1024) + " KB/s）");
                }
                Interlocked.Exchange(ref _aimdLastTicks, now);
            }
            else if (speed > target * 1.05)
            {
                // 温和收一档（12.5%）。这里不能用 StepDown —— 那是「连接被服务端
                // 掐了」的语义，一步砍 25% 还会打「连接故障」日志，把真实故障淹没。
                int cur = Volatile.Read(ref _limitPerConn);
                int next = cur * 7 / 8;
                if (next < MinStreamsPerConnection) next = MinStreamsPerConnection;
                if (next < cur)
                {
                    Volatile.Write(ref _limitPerConn, next);
                    WriteLog("[h2] AIMD 收一档 → " + next + " 流/连接（实测 "
                        + (bytes / 1024) + " KB/s，目标 " + (target / 1024) + " KB/s）");
                }
            }
        }

        /// <summary>
        /// 探测式回升：降档之后每隔 <see cref="ProbeUpMs"/> 无条件试升一档。
        /// <para>
        /// 为什么必须「无条件」试：
        /// 只靠「连续成功 N 次」回升，一旦进入低速稳定态，成功次数攒得很慢，
        /// 就永远卡在最低档 —— 实测用户看到速度断崖跌到 4.15MB/s 后一路平稳不回升，
        /// 正是这个原因。试升一档被服务端按下去就再降回来，
        /// 最终会自己收敛到服务端愿意给的那一档。
        /// </para>
        /// </summary>
        private static void MaybeProbeUp()
        {
            int cur = Volatile.Read(ref _limitPerConn);
            if (cur >= MaxStreamsPerConnection) return;
            long last = Interlocked.Read(ref _lastStepDownTicks);
            if (last == 0) return;
            if (DateTime.UtcNow.Ticks - last < ProbeUpMs * TimeSpan.TicksPerMillisecond) return;
            Interlocked.Exchange(ref _lastStepDownTicks, DateTime.UtcNow.Ticks);
            int next = cur + 8;
            if (next > MaxStreamsPerConnection) next = MaxStreamsPerConnection;
            Volatile.Write(ref _limitPerConn, next);
            WriteLog("[h2] 探测回升，在途上限升到 " + next + " 流/连接");
        }

        /// <summary>成功打开一个请求后调用；攒够就升一档。</summary>
        private static void NoteSuccess()
        {
            if (Interlocked.Increment(ref _successSinceRetire) < SuccessesPerStepUp) return;
            Interlocked.Exchange(ref _successSinceRetire, 0);
            int cur = Volatile.Read(ref _limitPerConn);
            int next = cur + 8;
            if (next > MaxStreamsPerConnection) next = MaxStreamsPerConnection;
            if (next > cur) Volatile.Write(ref _limitPerConn, next);
        }

        /// <summary>一条 h2 连接，带在途计数、槽位和健康状态。</summary>
        private sealed class Conn
        {
            public HttpClient Client;
            public readonly SemaphoreSlim Slots = new SemaphoreSlim(MaxStreamsPerConnection, MaxStreamsPerConnection);
            public int InFlight;
            public int Failures;
            public volatile bool Retired;

            /// <summary>本秒内这条连接收到的字节数（看门狗采样，每秒清零）。</summary>
            public long BytesIn;

            /// <summary>连续多少秒吞吐低于该连接应得的量。</summary>
            public int LowSec;

            /// <summary>
            /// 真正释放。**只能在在途请求归零之后调用**。
            /// <para>
            /// 🚨 2026-11-21 实测事故：原来失败 3 次就地 Dispose，而此时这条连接上
            /// 还有几十个分片在飞，HttpClient 一关，它们全部抛
            /// 「连接被对方关闭或强取，已关闭 Safe handle」——
            /// 一个本来只该影响单个分片的抖动，被放大成整条连接崩溃。
            /// </para>
            /// <para>
            /// Slots 故意不 Dispose：SemaphoreSlim.Dispose 会让正在等待的请求抛异常，
            /// 而它没有任何非托管资源，交给 GC 就好。
            /// </para>
            /// </summary>
            public void Dispose()
            {
                try { Client.Dispose(); } catch { /* 连接退役时才走到这里：HttpClient 释放失败没有补救动作（句柄交给 GC），Dispose 不应抛。 */ }
            }
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, List<Conn>> _pools =
            new Dictionary<string, List<Conn>>(StringComparer.OrdinalIgnoreCase);

        /// <inheritdoc />
        public string Name
        {
            get { return "h2"; }
        }

        /// <summary>
        /// 把所有「已退役且无在途」的连接原地重建。
        /// <para>
        /// 必须在 <c>_gate</c> 内做，而且只能对原池操作：之前返回的是池的**引用**，
        /// 调用方在锁外 <c>pool[i] = fresh</c>，同时 AcquireAsync 正在 <c>foreach</c>
        /// 枚举同一个 List —— List 的索引器赋值会递增版本号，于是抛
        /// 「集合已修改；可能无法执行枚举操作」，1024 个分片一起炸掉。
        /// </para>
        /// </summary>
        private static void ReviveAll()
        {
            var inst = Instance;
            lock (inst._gate)
            {
                foreach (var kv in inst._pools)
                {
                    List<Conn> pool = kv.Value;
                    for (int i = 0; i < pool.Count; i++)
                    {
                        Conn old = pool[i];
                        if (!old.Retired) continue;
                        // 在途请求还没跑完的先别动它，避免「已关闭 Safe handle」。
                        if (Volatile.Read(ref old.InFlight) > 0) continue;
                        pool[i] = Create();
                        old.Dispose();
                    }

                    TrimIdle(pool);
                }
            }
        }

        /// <summary>
        /// 收缩：把用不上的空闲连接还回去。
        /// <para>
        /// 为什么需要：<c>Grow</c> 只会增不会减。1024 路跑过一次扩到 11 条之后，
        /// 再切成 512 路，那 11 条会全部留着 —— 日志里「连接数=16 在途分布
        /// 93/96/96/96/96/32/0/0/0/…」就是 6 条在跑、10 条常年读数为 0。
        /// 闲置连接不占带宽，但占着服务端的「每 IP 连接数」配额，
        /// 而夸克的额度是**按连接发**的（记忆 64:1326 实测单连接稳定 8~12KB/s），
        /// 一堆空连接只会让服务端更早认定这是个异常客户端。
        /// </para>
        /// <para>
        /// 判据用「在途为 0 的连接数」而不是总连接数：留一条富余，
        /// 只在多出 3 条以上空闲时才收，避免在临界点反复增删。
        /// </para>
        /// </summary>
        /// <summary>
        /// 连接级慢判定：一条 TCP 的**总吞吐**低于它那几路应得的量，才认为这条连接落了坏节点。
        /// <para>
        /// 为什么必须按连接而不是按流：h2 下一条连接扛几十条流，单流 8KB/s 在这条连接里
        /// 完全正常，按流判定会把它们全判死（512 路日志里「低于下限 16253 B/s」成片出现
        /// 就是这个原因）。但一条连接的**总吞吐**低是另一回事 —— 记忆 64:1326 实测
        /// 夸克单连接稳定在 8~12KB/s 量级，一条扛 60 路的连接却只有 200KB/s，
        /// 说明这条 TCP 本身有问题，换掉才有效。这正是 h1 时代
        /// 「慢速重连 126.6s → 22.5s」的收益来源，只是度量单位从流换成了连接。
        /// </para>
        /// <para>阈值按该连接实际在途流数折算：每流 8KB/s，下限 64KB/s；连续 10 秒不达标才退役。</para>
        /// </summary>
        private static void WatchConnectionThroughput()
        {
            var inst = Instance;
            lock (inst._gate)
            {
                foreach (var kv in inst._pools)
                {
                    List<Conn> pool = kv.Value;
                    for (int i = 0; i < pool.Count; i++)
                    {
                        Conn c = pool[i];
                        long got = Interlocked.Exchange(ref c.BytesIn, 0);
                        if (c.Retired) { c.LowSec = 0; continue; }

                        int inflight = Volatile.Read(ref c.InFlight);
                        if (inflight <= 0) { c.LowSec = 0; continue; }

                        long expect = (long)inflight * 8L * 1024;
                        if (expect < 64L * 1024) expect = 64L * 1024;

                        if (got < expect)
                        {
                            c.LowSec++;
                            if (c.LowSec >= 10)
                            {
                                c.Retired = true;
                                c.LowSec = 0;
                                WriteLog("[h2] 连接吞吐长期偏低（" + (got / 1024) + " KB/s，"
                                    + inflight + " 路，期望 " + (expect / 1024) + " KB/s），退役重建");
                            }
                        }
                        else
                        {
                            c.LowSec = 0;
                        }
                    }
                }
            }
        }

        private static void TrimIdle(List<Conn> pool)
        {
            // 2026-11-21：下限改成「当前并发档位需要的条数」，不再是固定 8 条。
            // 否则 1024 路跑完切回 128 路时，10 条空连接一直挂着占服务端连接名额。
            int floor = DesiredConnections();
            if (pool.Count <= floor) return;

            int idle = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                Conn c = pool[i];
                if (!c.Retired && Volatile.Read(ref c.InFlight) == 0) idle++;
            }
            // 只保留 3 条空闲做余量，其余收回。
            while (idle > 3 && pool.Count > floor)
            {
                int victim = -1;
                for (int i = pool.Count - 1; i >= 0; i--)
                {
                    Conn c = pool[i];
                    if (c.Retired || Volatile.Read(ref c.InFlight) > 0) continue;
                    victim = i;
                    break;
                }
                if (victim < 0) break;
                Conn dead = pool[victim];
                pool.RemoveAt(victim);
                try { dead.Dispose(); } catch { /* TrimIdle 收回空闲连接：对象已从池里移除，释放失败不影响池的正确性。 */ }
                idle--;
            }
        }

        private List<Conn> PoolOf(string host)
        {
            lock (_gate)
            {
                List<Conn> pool;
                if (!_pools.TryGetValue(host, out pool))
                {
                    pool = new List<Conn>(MaxConnections);
                    // 2026-11-21：初建数量跟着并发档位走，不再固定 8 条。
                    // 128 路只建 3 条（省掉 5 次无谓握手），1024 路一次建满 12 条。
                    int initial = DesiredConnections();
                    for (int i = 0; i < initial; i++)
                        pool.Add(Create());
                    _pools[host] = pool;
                }
                return pool;
            }
        }

        private static Conn Create()
        {
            var handler = new WinHttpHandler();
            // 不解压：量的是原始载荷，与 h1 通道行为一致。
            handler.AutomaticDecompression = DecompressionMethods.None;
            handler.SendTimeout = TimeSpan.FromSeconds(30);
            handler.ReceiveHeadersTimeout = TimeSpan.FromSeconds(30);
            // 读数据超时给足：大分片在弱网下慢是正常的，由分片看门狗判定卡死，
            // 这里只防「连接彻底没响应」。
            // 8 秒：h2 下一条流卡住会一直占着窗口和槽位，
            // 而日志里那些「实测 0 B/s」的僵尸流，1024 路时能拖掉一成有效并发，
            // 3000 路时能拖掉两三成。60→20→8 秒，是逐轮实测压下来的。
            // 注意这是"两次数据到达之间"的超时，不是"读完一片"的超时：
            // 慢速流每读到一块就重置，不会被误杀。
            handler.ReceiveDataTimeout = TimeSpan.FromSeconds(60);

            var client = new HttpClient(handler);
            // 请求级超时交给 handler 的四个超时；HttpClient 自己的超时会把
            // 长时间传输的请求整体掐掉。
            client.Timeout = Timeout.InfiniteTimeSpan;

            return new Conn { Client = client };
        }

        /// <summary>
        /// 取一条连接并占用一个流槽。
        /// <para>
        /// 优先挑在途最少的健康连接：分片会自然摊到 8 条连接上，
        /// 不会出现「一条连接扛 96 个、其余闲着」。
        /// 全部槽位占满时排队等待（背压），而不是硬塞给服务端导致 GOAWAY。
        /// </para>
        /// </summary>
        private async Task<Conn> AcquireAsync(string host, CancellationToken cancel)
        {
            List<Conn> pool = PoolOf(host);

            while (true)
            {
                MaybeProbeUp();
                MaybeReviveAll();
                AimdTick();
                MaybeReportPool(host, pool);
                int limit = Volatile.Read(ref _limitPerConn);
                // 枚举副本：ReviveAll 会在 _gate 内替换池元素，直接枚举原 List
                // 会抛「集合已修改」。
                List<Conn> scan;
                lock (_gate) scan = new List<Conn>(pool);

                // 填满优先：从第一条开始，谁还有槽就塞谁，塞满再往后。
                //
                // 2026-11-21 实测（同一份 3.74GB 文件、同样 512 路）：
                //   7 条连接 × 73 路 = 15.14 MB/s
                //  24 条连接 × 21 路 =  5.12 MB/s
                //  96 条连接 × 21 路 = 13.45 MB/s（2048 路时）
                // 同样的路数，摊到更多 TCP 连接上反而慢三倍：每条连接要各自
                // 走一遍 TCP 慢启动，路数被摊薄后每条连接的数据密度不够，
                // 窗口根本长不起来。h2 的价值就在「少连接、多路复用」，
                // 摊开等于把这个优势扔掉。所以这里继续填满优先，不追求均衡。
                Conn pick = null;
                int bestInFlight = int.MaxValue;
                foreach (var c in scan)
                {
                    if (c.Retired) continue;
                    // 超过当前自适应上限的连接不再分派（刹车就是在这里生效的）。
                    if (Volatile.Read(ref c.InFlight) >= limit) continue;
                    // 有空槽就立刻用，不跨连接均衡。
                    if (c.Slots.Wait(0))
                    {
                        Interlocked.Increment(ref c.InFlight);
                        return c;
                    }
                    int n = Volatile.Read(ref c.InFlight);
                    if (n < bestInFlight)
                    {
                        bestInFlight = n;
                        pick = c;
                    }
                }

                // 🚨🚨 2026-11-21：槽全满时**先扩连接，再谈排队**。
                //
                // 原来这里只有 pick == null（连接全退役）才 Grow，而「连接还活着但槽位用光」
                // 直接落到下面的 Slots.WaitAsync 排队等。后果是并发档位被硬性封顶：
                // 8 条 × 96 流 = 768，1024 / 2048 / 3000 / 4096 档全部卡在 768 路，
                // 多出来的分片干等前一批跑完 —— 用户看到的「开了 1024 还是那个速度」。
                //
                // h2 的吞吐 = 连接数 × 窗口 ÷ RTT，连接数不足就是窗口总量不足，
                // 靠排队永远等不出来，只能加连接。
                if (pick != null)
                {
                    int desired = DesiredConnections();
                    bool grown = false;
                    lock (_gate)
                    {
                        while (pool.Count < desired && pool.Count < MaxConnections)
                        {
                            pool.Add(Create());
                            grown = true;
                        }
                    }
                    if (grown)
                    {
                        MaybeReportPool(host, pool, true);
                        continue;   // 重新扫描：新连接还有空槽，直接领
                    }
                }

                if (pick == null)
                {
                    // 全都被标记退役：重建一条顶上，别让下载卡死。
                    lock (_gate) pick = ReviveOne(pool);
                    if (pick == null)
                    {
                        // 没有可复用的退役连接 —— 说明是「并发比池子大」，
                        // 按需扩容（上限 MaxConnections），而不是让请求排队干等。
                        if (Grow(pool, host)) continue;

                        // 扩容也到顶了，那只能是刹车把单连接上限压得装不下当前并发：
                        // 3000 并发 ÷ 32 条 = 94 流/连接才是够的，降到 24 就只剩 768 容量，
                        // 剩下 2200 多个分片只能报「池满」直接失败 —— 这就是 16:34:49
                        // 和 16:35:16 两轮整任务炸掉的直接原因。
                        // 容量不够时以「跑得动」优先，把上限兜底顶回满。
                        if (Volatile.Read(ref _limitPerConn) < MaxStreamsPerConnection)
                        {
                            Volatile.Write(ref _limitPerConn, MaxStreamsPerConnection);
                            WriteLog("[h2] 池已满，在途上限兜底顶回 " + MaxStreamsPerConnection + " 流/连接");
                            continue;
                        }

                        // 顶到满了还是没槽：退化成排队（背压），而不是抛异常。
                        // 抛异常会让整个任务以「写盘失败」收场，用户看到的是下载失败；
                        // 排队最坏只是慢，而慢是能接受的。真正一条活连接都没有时才会落到下面。
                        Conn fallback = null;
                        int fewest = int.MaxValue;
                        foreach (var c in scan)
                        {
                            if (c.Retired) continue;
                            int n = Volatile.Read(ref c.InFlight);
                            if (n < fewest) { fewest = n; fallback = c; }
                        }
                        if (fallback != null)
                        {
                            await fallback.Slots.WaitAsync(cancel).ConfigureAwait(false);
                            Interlocked.Increment(ref fallback.InFlight);
                            return fallback;
                        }
                        throw new IOException("h2 连接池已满且全部占用");
                    }
                    continue;
                }

                await pick.Slots.WaitAsync(cancel).ConfigureAwait(false);
                Interlocked.Increment(ref pick.InFlight);
                return pick;
            }
        }

        private static Conn ReviveOne(List<Conn> pool)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                Conn old = pool[i];
                if (!old.Retired) continue;
                // 在途请求还没跑完的先别动它，避免又出现「已关闭 Safe handle」。
                if (Volatile.Read(ref old.InFlight) > 0) continue;
                Conn fresh = Create();
                pool[i] = fresh;
                old.Dispose();
                return fresh;
            }
            return null;
        }

        /// <summary>
        /// 池子不够用（并发大于现有连接能承载的流数）时扩容一条，返回是否成功。
        /// <para>
        /// 为什么不在开始就开满：连接数是按并发需求长的。512 路只要 11 条，
        /// 开满 32 条纯属浪费；而 1024 路时又必须能长到 22 条以上。
        /// </para>
        /// </summary>
        private bool Grow(List<Conn> pool, string host)
        {
            lock (_gate)
            {
                if (pool.Count >= MaxConnections) return false;
                pool.Add(Create());
                MaybeReportPool(host, pool, true);
                return true;
            }
        }

        private static void Release(Conn conn)
        {
            if (conn == null) return;
            Interlocked.Decrement(ref conn.InFlight);
            try { conn.Slots.Release(); } catch (ObjectDisposedException) { /* Slots 按设计从不 Dispose（见上面 Conn.Dispose 的说明），这里只是防将来加了 Dispose 后 Release 抛；正常路径不会进。 */ }
        }

        /// <summary>请求成功：清掉失败计数，让这条连接继续服役。</summary>
        private static void MarkGood(Conn conn)
        {
            if (conn == null || conn.Retired) return;
            Interlocked.Exchange(ref conn.Failures, 0);
        }

        /// <summary>
        /// 请求失败：累计到阈值就把这条连接退役。
        /// <para>
        /// 必须真的换掉它 —— WinHTTP 对失败的 h2 请求不会自动重放，
        /// 而坏连接还留在池子里被反复挑中，就是日志里「每隔 15 秒失败一次、
        /// 连试三次全败」的成因。
        /// </para>
        /// </summary>
        private static void MarkBad(Conn conn)
        {
            if (conn == null || conn.Retired) return;
            // 只做「软退役」：标记之后不再分派新分片，在途的继续跑完。
            // 真正 Dispose 交给 ReviveOne —— 那里确认在途为 0 才动手。
            if (Interlocked.Increment(ref conn.Failures) >= FailuresBeforeRetire)
            {
                conn.Retired = true;
                StepDown();
            }
        }

        /// <inheritdoc />
        public async Task<ChunkResponse> OpenAsync(ChunkRequest request, CancellationToken cancel)
        {
            if (request == null) throw new ArgumentNullException("request");

            // 多直链按链分池；单链走原来的 host 池，行为逐字不变。
            string poolKey = string.IsNullOrEmpty(request.PoolKey) ? request.Host : request.PoolKey;
            Conn conn = await AcquireAsync(poolKey, cancel).ConfigureAwait(false);
            HttpResponseMessage resp = null;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, request.Url);
                // 只有显式要 2.0，WinHTTP 才会去谈 ALPN；服务端不支持时它会自动退 1.1。
                req.Version = new Version(2, 0);

                if (request.End >= request.Start)
                    req.Headers.TryAddWithoutValidation("Range", "bytes=" + request.Start + "-" + request.End);
                else if (request.Start > 0)
                    req.Headers.TryAddWithoutValidation("Range", "bytes=" + request.Start + "-");

                if (!string.IsNullOrEmpty(request.UserAgent))
                    req.Headers.TryAddWithoutValidation("User-Agent", request.UserAgent);
                if (!string.IsNullOrEmpty(request.Referer))
                    req.Headers.TryAddWithoutValidation("Referer", request.Referer);
                if (!string.IsNullOrEmpty(request.Origin))
                    req.Headers.TryAddWithoutValidation("Origin", request.Origin);
                if (!string.IsNullOrEmpty(request.Cookie))
                    req.Headers.TryAddWithoutValidation("Cookie", request.Cookie);
                if (!string.IsNullOrEmpty(request.IfRange))
                    req.Headers.TryAddWithoutValidation("If-Range", request.IfRange);

                // h1 通道由 HttpWebRequest 补这个头，h2 这边要自己写。
                req.Headers.TryAddWithoutValidation("Accept", "*/*");

                if (request.ExtraHeaders != null)
                {
                    foreach (var kv in request.ExtraHeaders)
                    {
                        if (string.IsNullOrEmpty(kv.Key)) continue;
                        if (string.Equals(kv.Key, "Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "Host", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "Range", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "If-Range", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "Accept", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.Equals(kv.Key, "Origin", StringComparison.OrdinalIgnoreCase)) continue;
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                }

                resp = await conn.Client
                    .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel)
                    .ConfigureAwait(false);

                Stream body = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);

                // 头必须在把 resp 交给 H2BodyStream 之前读出来。
                string etag = HeaderOrNull(resp, "ETag");
                string lastModified = HeaderOrNull(resp, "Last-Modified");
                string range = HeaderOrNull(resp, "Content-Range");

                var result = new ChunkResponse();
                result.StatusCode = (int)resp.StatusCode;
                result.Stream = new H2BodyStream(resp, body, conn);
                // 交出去了，下面的 catch 不要再动 resp
                resp = null;

                result.ETag = etag;
                result.LastModified = lastModified;

                if (!string.IsNullOrEmpty(range))
                {
                    // bytes 0-1023/186678707
                    int slash = range.IndexOf('/');
                    int dash = range.IndexOf('-');
                    if (dash > 0)
                    {
                        string startTxt = range.Substring(0, dash).Trim();
                        int sp = startTxt.IndexOf(' ');
                        if (sp >= 0) startTxt = startTxt.Substring(sp + 1).Trim();
                        long v;
                        if (long.TryParse(startTxt, out v)) result.ContentRangeStart = v;
                    }
                    if (slash > 0 && slash + 1 < range.Length)
                    {
                        long v;
                        if (long.TryParse(range.Substring(slash + 1).Trim(), out v))
                            result.ContentRangeTotal = v;
                    }
                }

                MarkGood(conn);
                NoteSuccess();
                ConnectionCounter.OnOpened();
                result.Counted = true;
                return result;
            }
            catch
            {
                // 交给 H2BodyStream 之前失败，属于「这条连接自己出了问题」，
                // 累计到阈值就退役，下次换一条新的。
                MarkBad(conn);
                if (resp != null) { try { resp.Dispose(); } catch { /* 响应还没交给调用方就失败：先释放再原样抛出，释放失败不能盖住真正的错误。 */ } }
                Release(conn);
                throw;
            }
        }

        private static string HeaderOrNull(HttpResponseMessage resp, string name)
        {
            IEnumerable<string> values;
            if (resp.Headers.TryGetValues(name, out values))
            {
                foreach (var v in values) return v;
            }
            return null;
        }

        /// <summary>给 <see cref="H2BodyStream"/> 上报读取字节数（AIMD 采样 + 连接级看门狗）。</summary>
        internal static void NoteRead(object conn, int bytes)
        {
            AddSample(bytes);
            var c = conn as Conn;
            if (c != null) Interlocked.Add(ref c.BytesIn, bytes);
        }

        /// <summary>给 <see cref="H2BodyStream"/> 归还流槽用（响应体释放时调用）。</summary>
        internal static void ReleaseSlot(object conn)
        {
            var c = conn as Conn;
            if (c != null) Release(c);
        }
    }

    /// <summary>
    /// 把 h2 响应体包一层，保证 <c>Dispose</c> 时连响应和流槽一起放掉。
    /// <para>
    /// 只用 <c>ReadAsStreamAsync</c> 拿到的流、不释放 <see cref="HttpResponseMessage"/>，
    /// 会让这条流在连接上一直挂着不 reset —— 512 路并发下很快就把流槽占满，
    /// 表现是「下到一半所有分片一起停住」。释放流槽同理，漏一个就少一个。
    /// </para>
    /// </summary>
    internal sealed class H2BodyStream : Stream
    {
        private readonly HttpResponseMessage _resp;
        private readonly Stream _inner;
        private readonly object _conn;
        private int _disposed;

        public H2BodyStream(HttpResponseMessage resp, Stream inner, object conn)
        {
            _resp = resp;
            _inner = inner;
            _conn = conn;
        }

        public HttpResponseMessage Response
        {
            get { return _resp; }
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = _inner.Read(buffer, offset, count);
            if (n > 0) H2ChunkTransport.NoteRead(_conn, n);
            return n;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            int n = await _inner.ReadAsync(buffer, offset, count, ct).ConfigureAwait(false);
            if (n > 0) H2ChunkTransport.NoteRead(_conn, n);
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { _inner.Dispose(); } catch { /* H2BodyStream 释放：底层流释放失败无法再报告（已在 Dispose 路径），槽位归还必须继续执行。 */ }
                try { _resp.Dispose(); } catch { /* 同上：响应对象释放失败无补救。 */ }
                // 归还流槽：漏掉一次，这条连接就永久少一个槽。
                H2ChunkTransport.ReleaseSlot(_conn);
            }
            base.Dispose(disposing);
        }
    }
}
