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
using GeZi.DownloadEngine.Framework;

namespace GeZi.DownloadEngine.Planning
{
    /// <summary>
    /// 分片规划的不变量（T39）。
    ///
    /// <para><b>为什么要有这一层</b>：分片表一旦出现「重叠」「空洞」「总长对不上」，
    /// 后果是<b>静默的</b> —— 每条连接都报「我下满了」，进度 100%，而目标文件里
    /// 有一段是零、或者某段被另一片覆盖成了错的内容。这类 bug 在日志里完全看不出来，
    /// 只能靠完成后的内容哈希发现（而很多网盘根本不返回哈希）。</para>
    ///
    /// <para><b>为什么拆成 Validate + EnsureValid 两份</b>：</para>
    /// <list type="bullet">
    /// <item><see cref="Validate"/> <b>永远参与编译</b>，只返回违规清单、不抛异常。
    ///       这样 Release 版的自检也能测「这套判据真的能抓到错的分片表」，
    ///       而不是测一个被编译器删掉的空方法。</item>
    /// <item><see cref="EnsureValid"/> 带 <c>[Conditional("DEBUG")]</c>，
    ///       Release 版里<b>连调用点都不存在</b>，绝不可能让正式版因为断言崩掉。</item>
    /// </list>
    ///
    /// <para>⚠️ 空文件 / 未知长度（total &lt;= 0）不做覆盖校验：
    /// 两种规划器在这个边界上的历史行为就不一致（一个返回空表，一个返回一片占位），
    /// 在这里强行统一只会把开发期的断言变成噪音。</para>
    /// </summary>
    public static class ChunkPlanInvariants
    {
        /// <summary>校验一份区间表是否「升序、不重叠、首尾相接、完整覆盖 [startOffset, startOffset+total)」。</summary>
        public static List<string> Validate(long totalFileSize, long startOffset,
            IReadOnlyList<(long Start, long End)> ranges)
        {
            var errors = new List<string>();

            if (totalFileSize <= 0)
            {
                return errors;
            }

            if (ranges == null || ranges.Count == 0)
            {
                errors.Add("分片表为空，但计划长度是 " + totalFileSize);
                return errors;
            }

            if (startOffset < 0)
            {
                errors.Add("起始偏移为负：" + startOffset);
                startOffset = 0;
            }

            long sum = 0;
            long cursor = startOffset;

            for (int i = 0; i < ranges.Count; i++)
            {
                long start = ranges[i].Start;
                long end = ranges[i].End;

                if (end < start)
                {
                    errors.Add("第 " + i + " 片是空区间 [" + start + ", " + end + "]");
                    continue;
                }

                if (start != cursor)
                {
                    if (start < cursor)
                    {
                        errors.Add("第 " + i + " 片与前一片重叠：前一片到 " + (cursor - 1)
                                   + "，本片从 " + start + " 开始");
                    }
                    else
                    {
                        errors.Add("第 " + i + " 片之前有空洞：从 " + cursor + " 到 " + (start - 1)
                                   + " 没有任何分片覆盖");
                    }
                }

                sum += end - start + 1;
                cursor = end + 1;
            }

            long expectedEnd = startOffset + totalFileSize;
            if (cursor != expectedEnd)
            {
                errors.Add("分片总覆盖 [" + startOffset + ", " + (cursor - 1) + "]，应为 ["
                           + startOffset + ", " + (expectedEnd - 1) + "]");
            }

            if (sum != totalFileSize)
            {
                errors.Add("各片长度之和 " + sum + " != 计划长度 " + totalFileSize);
            }

            return errors;
        }

        /// <summary>同上，输入是规划器产出的 <see cref="Chunk"/> 数组。</summary>
        public static List<string> Validate(long totalFileSize, long startOffset, Chunk[] chunks)
        {
            if (chunks == null)
            {
                return Validate(totalFileSize, startOffset, (IReadOnlyList<(long, long)>)null);
            }

            var ranges = new List<(long Start, long End)>(chunks.Length);
            foreach (Chunk chunk in chunks)
            {
                if (chunk == null)
                {
                    ranges.Add((startOffset, startOffset - 1));
                    continue;
                }

                ranges.Add((chunk.Start, chunk.End));
            }

            return Validate(totalFileSize, startOffset, ranges);
        }

        /// <summary>
        /// 开发期断言：规划结果必须合法。
        /// <para>Release 版里这个方法连同所有调用点一起消失（<c>[Conditional("DEBUG")]</c>）。</para>
        /// </summary>
        [Conditional("DEBUG")]
        public static void EnsureValid(string where, long totalFileSize, long startOffset,
            IReadOnlyList<(long Start, long End)> ranges)
        {
            List<string> errors = Validate(totalFileSize, startOffset, ranges);
            if (errors.Count == 0)
            {
                return;
            }

            string message = "[分片不变量] " + where + " 产出了非法的分片表（total=" + totalFileSize
                             + ", start=" + startOffset + "，共 " + (ranges?.Count ?? 0) + " 片）："
                             + string.Join("；", errors);
            Debug.WriteLine(message);
            throw new InvalidOperationException(message);
        }

        /// <summary>开发期断言（<see cref="Chunk"/> 数组版本）。</summary>
        [Conditional("DEBUG")]
        public static void EnsureValid(string where, long totalFileSize, long startOffset, Chunk[] chunks)
        {
            List<string> errors = Validate(totalFileSize, startOffset, chunks);
            if (errors.Count == 0)
            {
                return;
            }

            string message = "[分片不变量] " + where + " 产出了非法的分片表（total=" + totalFileSize
                             + ", start=" + startOffset + "，共 " + (chunks?.Length ?? 0) + " 片）："
                             + string.Join("；", errors);
            Debug.WriteLine(message);
            throw new InvalidOperationException(message);
        }
    }
}
