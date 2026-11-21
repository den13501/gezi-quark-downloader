// GeZi 鸽子下载器
// Copyright (C) 2026 GeZi contributors
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// 全局限速器：所有分片共享同一个令牌桶。
//
// 为什么需要它（2026-11-21 实测）：
//   原来的限速是「每片均分」——总限速 ÷ 并发数，每个分片各自一个令牌桶，
//   额度**互不借用**（DownloadConfiguration.MaximumSpeedPerChunk）。
//   用户设 20MB/s、512 并发时，等于每片限 40KB/s：
//     · 网络给不了 40KB/s 的分片，它那份额度就白白浪费；
//     · 跑得快的分片也用不了别人的额度；
//   于是总速永远低于设定值。实测：设 10MB/s → 稳跑 10（网络正好能给）；
//   设 20MB/s → 只有 5~6；设 50MB/s → 只有 7~8。设定值形同虚设。
//
//   改成全局令牌桶后，设定值是真正意义上的**总速率**：跑得快的分片会把
//   慢分片闲置的额度吃掉，总速贴着设定值走。
//
// 突发容量取 1.5 秒的额度：太小会让 1024 并发下的每次读都排队，
// 太大则开头会先冲一段，容易把服务端的风控惹出来。

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Framework
{
    /// <summary>
    /// 全局限速器（令牌桶）。所有分片共享一个实例。
    /// </summary>
    internal sealed class GlobalRateLimiter
    {
        private static readonly GlobalRateLimiter _instance = new GlobalRateLimiter();

        /// <summary>全局单例。</summary>
        public static GlobalRateLimiter Instance
        {
            get { return _instance; }
        }

        private readonly object _gate = new object();

        /// <summary>字节/秒；0 或负数表示不限速。</summary>
        private long _rate;

        /// <summary>当前可用令牌（字节）。</summary>
        private double _tokens;

        /// <summary>令牌桶容量（字节）。</summary>
        private double _capacity;

        private long _lastTicks;

        private GlobalRateLimiter()
        {
            _lastTicks = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// 设置总速率。<paramref name="bytesPerSecond"/> ≤ 0 表示不限速。
        /// </summary>
        public void SetRate(long bytesPerSecond)
        {
            lock (_gate)
            {
                _rate = bytesPerSecond > 0 ? bytesPerSecond : 0;
                // 1.5 秒的突发额度：既不会让开头冲太猛，也够吸收调度抖动。
                _capacity = _rate * 1.5;
                if (_tokens > _capacity) _tokens = _capacity;
                _lastTicks = Stopwatch.GetTimestamp();
            }
        }

        /// <summary>当前设定的总速率（字节/秒），0 = 不限速。</summary>
        public long Rate
        {
            get { lock (_gate) return _rate; }
        }

        /// <summary>
        /// 为 <paramref name="bytes"/> 字节申请许可。不限速时直接返回。
        /// </summary>
        public async Task AcquireAsync(int bytes, CancellationToken cancel)
        {
            if (bytes <= 0) return;

            while (true)
            {
                int waitMs;
                lock (_gate)
                {
                    if (_rate <= 0) return;

                    long now = Stopwatch.GetTimestamp();
                    double elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
                    if (elapsed > 0)
                    {
                        _tokens += elapsed * _rate;
                        if (_tokens > _capacity) _tokens = _capacity;
                        _lastTicks = now;
                    }

                    if (_tokens >= bytes)
                    {
                        _tokens -= bytes;
                        return;
                    }

                    double need = bytes - _tokens;
                    double ms = need * 1000.0 / _rate;
                    waitMs = ms < 1 ? 1 : (int)ms;
                    // 单次最多等 50ms：期间可能有别的分片归还额度，
                    // 长睡会让 1024 并发下的响应变钝。
                    if (waitMs > 50) waitMs = 50;
                }

                await Task.Delay(waitMs, cancel).ConfigureAwait(false);
            }
        }
    }
}
