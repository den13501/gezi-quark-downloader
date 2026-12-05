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

using System.Collections.Generic;
using System.Text;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 「续传一条」里那三个纯判据（2026-12-05 从 MainWindow.ResumePendingBatchAsync 挖出来）。
    ///
    /// <para>
    /// 为什么单独抽：这三个判断藏在 600 多行方法里，既没法断言，改一行也没人看得出影响面。
    /// 它们各自对应过一次真机症状 ——
    /// 跳过的原因说出来是「没登录」其实只是超时、线程没重排导致「Size=0 的任务永远 4 路」、
    /// 失败原因超过 3 条就把整句撑爆。抽成纯函数后每条都能钉住。
    /// </para>
    ///
    /// <para>
    /// 🚨 语义必须与抽出前逐字一致：<c>failWhy</c> 为 null 才用默认文案（空串不回落）、
    /// 原因列表保留原顺序 + 去重 + 取前 3 + 中文分号连接。
    /// </para>
    /// </summary>
    public static class ResumeBatchRules
    {
        /// <summary>
        /// 续传完这批之后要不要按真实大小重排线程。
        /// 条件：有任务成功（<paramref name="jobCount"/> &gt; 0）且（不是每个任务都成功，或拿到了新的真实大小）。
        /// </summary>
        public static bool ShouldReallocateThreads(int jobCount, int taskCount, int knownSizeCount)
        {
            return jobCount > 0 && (jobCount != taskCount || knownSizeCount > 0);
        }

        /// <summary>取链失败时给用户看的跳过原因：默认文案 + 可选的账号提示。</summary>
        public static string SkipReasonForFetchFailure(string failWhy, string accountHint)
        {
            string head = failWhy ?? "没重新取到直链（分享可能已失效或链接过期）";
            if (string.IsNullOrEmpty(accountHint))
                return head;
            return head + "（另外：" + accountHint + "）";
        }

        /// <summary>
        /// 把多条跳过原因拼成一句话：保序、去重、丢空、最多 <paramref name="max"/> 条，用中文分号连接。
        /// </summary>
        public static string JoinDistinctReasons(IEnumerable<string> reasons, int max)
        {
            if (reasons == null) return "";
            var seen = new HashSet<string>();
            var picked = new List<string>();
            foreach (var r in reasons)
            {
                if (string.IsNullOrEmpty(r)) continue;
                if (!seen.Add(r)) continue;
                picked.Add(r);
                if (max > 0 && picked.Count >= max) break;
            }
            var sb = new StringBuilder();
            for (int i = 0; i < picked.Count; i++)
            {
                if (i > 0) sb.Append("；");
                sb.Append(picked[i]);
            }
            return sb.ToString();
        }
    }
}
