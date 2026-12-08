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

using System.Threading;

namespace GeZi.DownloadEngine
{
    /// <summary>
    /// 按直链分别累计已读字节数。
    /// <para>
    /// 2026-11-21：多条直链分流后，总速已经说明不了问题 —— 「三条各 2 MB/s」和
    /// 「一条 6 MB/s、另两条躺平」在总速上看完全一样。用户要的是分链明细，
    /// 所以分片每读一块就往自己所属的链上记一笔，由调用方按窗口差分出速度。
    /// </para>
    /// <para>
    /// 索引 0 = 主直链，1..N = <c>AlternateUrls</c> 的第 1..N 条。固定长度数组，
    /// 不用字典：链数上限 8（取链时已夹到 5），而且这是每读 1KB 就要写一次的路径，
    /// 字典的锁和分配都不能接受。
    /// </para>
    /// </summary>
    public sealed class LinkByteCounter
    {
        /// <summary>可统计的直链上限（含主链）。</summary>
        public const int MaxLinks = 8;

        private readonly long[] _bytes = new long[MaxLinks];

        /// <summary>某条链又读到了 <paramref name="count"/> 字节。越界索引按主链记。</summary>
        public void Add(int index, int count)
        {
            if (count <= 0) return;
            if (index < 0 || index >= MaxLinks) index = 0;
            Interlocked.Add(ref _bytes[index], count);
        }

        /// <summary>把各链累计字节拷进 <paramref name="dest"/>（长度须为 <see cref="MaxLinks"/>）。</summary>
        public void Sample(long[] dest)
        {
            if (dest == null) return;
            int n = dest.Length < MaxLinks ? dest.Length : MaxLinks;
            for (int i = 0; i < n; i++)
                dest[i] = Interlocked.Read(ref _bytes[i]);
        }
    }
}
