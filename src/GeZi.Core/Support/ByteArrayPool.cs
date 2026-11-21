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

namespace GeZi.Core.Support
{
    /// <summary>
    /// 按长度分桶的字节数组池（2026-11-21 新增）。
    ///
    /// <para>
    /// 下载热路径上每次读取都会拿一个 64KB 缓冲，256 并发下每秒数千次分配，
    /// GC 被这些短命大数组反复触发，工作集跟着上下跳 —— 用户看到的「内存越用越高」
    /// 很大一部分是它。这里按长度分桶复用，把热路径的分配压到接近零。
    /// </para>
    ///
    /// <para>
    /// ⚠️ 语义约定：<see cref="Return"/> 之后这块数组就归池所有，调用方<b>不得再读写</b>。
    /// 池<b>不</b>清零内容 —— 需要干净缓冲的调用方自己 <c>Array.Clear</c>。
    /// </para>
    /// </summary>
    public static class ByteArrayPool
    {
        /// <summary>每种长度最多缓存多少块，超出直接丢弃（避免池本身变成内存泄漏）。</summary>
        private const int MaxPerSize = 128;

        /// <summary>单块超过这个大小就不进池 —— 大数组留在池里占内存，收益不抵风险。</summary>
        private const int MaxPooledSize = 1024 * 1024;

        private static readonly object Sync = new object();
        private static readonly Dictionary<int, Stack<byte[]>> Pools = new Dictionary<int, Stack<byte[]>>();

        /// <summary>借一块至少 <paramref name="size"/> 字节的数组。池里有就复用，没有就新分配。</summary>
        public static byte[] Rent(int size)
        {
            if (size <= 0) return new byte[0];
            if (size > MaxPooledSize) return new byte[size];

            lock (Sync)
            {
                Stack<byte[]> stack;
                if (Pools.TryGetValue(size, out stack) && stack.Count > 0)
                {
                    return stack.Pop();
                }
            }
            return new byte[size];
        }

        /// <summary>归还一块从 <see cref="Rent"/> 借出的数组。长度不在池范围内、或池已满时直接丢弃。</summary>
        public static void Return(byte[] buffer)
        {
            if (buffer == null) return;
            if (buffer.Length == 0 || buffer.Length > MaxPooledSize) return;

            lock (Sync)
            {
                Stack<byte[]> stack;
                if (!Pools.TryGetValue(buffer.Length, out stack))
                {
                    stack = new Stack<byte[]>();
                    Pools[buffer.Length] = stack;
                }
                if (stack.Count < MaxPerSize)
                {
                    stack.Push(buffer);
                }
            }
        }

        /// <summary>清空池（自检用）。</summary>
        public static void Clear()
        {
            lock (Sync)
            {
                Pools.Clear();
            }
        }

        /// <summary>当前池里一共缓存了多少块（自检用）。</summary>
        public static int Count
        {
            get
            {
                lock (Sync)
                {
                    int total = 0;
                    foreach (var kv in Pools) total += kv.Value.Count;
                    return total;
                }
            }
        }
    }
}
