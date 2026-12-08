// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  GeZi Contributors
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 下载目录「不可写时降级」的判据（纯函数，可自检）。
    ///
    /// <para>
    /// T03 的现场：目标目录被 Windows「受控文件夹访问」或权限拦掉时，
    /// 程序要临时换一个能写的目录，否则整批任务直接失败。
    /// 原来只判「可写」，结果可能降级到一块只剩几十 MB 的盘上 ——
    /// 降级成功、下载开始、两分钟后磁盘满，用户看到的是「下到一半失败」，
    /// 比一开始就说「目录不可写」更难排查。
    /// </para>
    ///
    /// <para>
    /// 🚨 判据优先级：
    /// ① 可写 —— 不可写的候选直接跳过；
    /// ② 剩余空间 ≥ <see cref="MinFreeBytes"/> —— 不够就跳过；
    /// ③ 空间**查不到**（网络盘未就绪、权限不足返回 0）→ **放行**。
    ///    查不到不等于没空间，因为查不到就拒绝会让用户在网络盘上永远降级不了。
    /// </para>
    ///
    /// <para>
    /// 不弹确认框（用户 2026-12-05 拍板）：降级本身是兜底，弹框会打断批量下载；
    /// 但必须写日志说清「换到了哪、原目录还在、为什么换」。
    /// </para>
    /// </summary>
    public static class OutDirFallbackRules
    {
        /// <summary>降级候选目录的最低剩余空间（1GB）：再低的盘放不下一个像样的文件。</summary>
        public const long MinFreeBytes = 1024L * 1024 * 1024;

        /// <summary>
        /// 按顺序挑第一个「可写且空间够」的候选。
        /// </summary>
        /// <param name="candidates">候选目录（按优先级）。</param>
        /// <param name="writable">判断是否可写。</param>
        /// <param name="freeOf">取剩余字节；返回 &lt;= 0 表示查不到（按放行处理）。</param>
        /// <returns>选中的目录；全部不可用时返回 null。</returns>
        public static string Pick(IEnumerable<string> candidates,
                                  Func<string, bool> writable,
                                  Func<string, long> freeOf)
        {
            if (candidates == null) return null;

            foreach (string c in candidates)
            {
                if (string.IsNullOrEmpty(c)) continue;
                if (writable == null || !writable(c)) continue;

                long free = freeOf != null ? freeOf(c) : 0;
                if (free > 0 && free < MinFreeBytes) continue;

                return c;
            }

            return null;
        }
    }
}
