// GeZi —— 多网盘下载器 (WPF/net48)
// Copyright (C) 2026  GeZi Contributors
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
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;

namespace GeZi.Providers.Shared
{
    /// <summary>
    /// 「一批文件逐个取直链」的有限并发执行器。
    ///
    /// <para>
    /// 🚨 2026-12-04（优化）：阿里与迅雷的 <c>GetOwnDownloadLinksAsync</c> 原来都是
    /// <c>foreach + await</c> 串行 —— 20 个文件就是 20 次 RTT，最坏几十秒，
    /// 而夸克/UC 同一批只发一个请求。这两家**没有**批量取直链的接口
    /// （<c>get_download_url</c> / <c>files/{id}</c> 都只收一个文件 id），
    /// 所以能做的只有并发化，不能合并成一个请求 —— 这一点必须写清楚，
    /// 否则后来人会以为「再优化一次就能变成 1 个请求」。
    /// </para>
    ///
    /// <para>
    /// 并发度取 <see cref="DefaultConcurrency"/> = 4：串行 20 个 ≈ 4 秒、4 路 ≈ 1 秒，
    /// 而 4 路对「单 IP 有风控」的这两家仍属保守（真正拉数据时的并发是几十路，
    /// 取链只是短请求）。别调大：这两家一旦判定异常，惩罚是整段时间的全局限流。
    /// </para>
    ///
    /// <para>
    /// 顺带修掉一个更严重的问题：原来**一个文件失败整批作废** ——
    /// <c>PostJsonAsync</c> 一抛，foreach 就中断，20 个文件一个直链都拿不到。
    /// 现在每个文件独立 <c>try</c>，失败只记进 <c>onError</c>，其余照常返回。
    /// </para>
    /// </summary>
    internal static class LinkFetchFanout
    {
        /// <summary>默认并发路数（理由见类型注释，勿随意调大）。</summary>
        public const int DefaultConcurrency = 4;

        /// <summary>上限：无论调用方传多少，都不超过它。</summary>
        public const int MaxConcurrency = 8;

        /// <summary>
        /// 逐个取，最多 <paramref name="concurrency"/> 路并行。
        /// 返回**按输入顺序**排列的成功结果（失败项跳过），一个失败不影响其余。
        /// </summary>
        public static async Task<List<T>> RunAsync<T>(
            IList<PanFileEntry> files,
            Func<PanFileEntry, Task<T>> fetch,
            Action<PanFileEntry, Exception> onError,
            CancellationToken cancel,
            int concurrency = DefaultConcurrency) where T : class
        {
            var items = new List<T>();
            if (files == null || files.Count == 0 || fetch == null)
                return items;

            int limit = concurrency < 1 ? 1 : (concurrency > MaxConcurrency ? MaxConcurrency : concurrency);

            var slots = new T[files.Count];
            var gate = new SemaphoreSlim(limit, limit);
            try
            {
                var tasks = new Task[files.Count];
                for (int i = 0; i < files.Count; i++)
                {
                    int index = i;
                    PanFileEntry file = files[i];
                    tasks[i] = FetchOneAsync(slots, index, file, fetch, onError, gate, cancel);
                }

                // 取消时这里会抛 TaskCanceledException，由调用方按「取消」处理；
                // 其余在飞的任务各自 finally 归还信号量，不会卡死。
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            finally
            {
                // 故意不 Dispose 信号量：取消/异常时可能还有任务在 finally 里 Release，
                // 提前 Dispose 会让它们抛 ObjectDisposedException，把真正的取消原因盖掉。
                // SemaphoreSlim 不持有内核句柄时不需要释放。
            }

            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] != null)
                    items.Add(slots[i]);
            }
            return items;
        }

        private static async Task FetchOneAsync<T>(T[] slots, int index, PanFileEntry file,
            Func<PanFileEntry, Task<T>> fetch, Action<PanFileEntry, Exception> onError,
            SemaphoreSlim gate, CancellationToken cancel) where T : class
        {
            await gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                slots[index] = await fetch(file).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    if (onError != null)
                        onError(file, ex);
                }
                catch
                {
                    // 记错的回调自己出问题，不能连累其他文件
                }
            }
            finally
            {
                try { gate.Release(); } catch { /* 并发闸门：Release 失败（已满 / 已释放）不能盖住这一个文件的成功 / 失败结果。 */ }
            }
        }
    }
}
