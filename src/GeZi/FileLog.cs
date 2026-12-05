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

using GeZi.Core.Support;

namespace GeZi
{
    /// <summary>
    /// 落盘的**唯一入口**（文件名 <c>FileLog</c>：避开各处已有的 <c>LogSink</c> 属性）。
    ///
    /// <para>
    /// 🚨 2026-12-05：原来有 6 处绕开统一管线直接写 <c>LogStore</c>
    /// （<c>AdvisorStore</c>、<c>FavoriteStore</c>、<c>HistoryStore</c>、<c>App.LogFatal</c>、
    /// <c>H2Bench</c> 三处），其中 4 处**没有脱敏** ——
    /// 而 GeZi.log 是用户会主动发给别人求助的文件，直链查询串里带 CDN 签名
    /// （阿里 <c>Signature=</c>、夸克/UC <c>sign=</c>、迅雷 <c>auth_key=</c>），
    /// 拿到的人在有效期内能直接下别人的文件。
    /// </para>
    ///
    /// <para>
    /// 现在所有落盘都走这里：<see cref="LogLevel"/> 决定前缀（[诊]/[详]/无），
    /// <see cref="LogRedactor"/> 统一脱敏。<b>不要</b>再直接调 <c>LogStore.Append</c>；
    /// 界面那一侧（队列、去重、视图过滤）仍留在 <c>MainWindow</c>，这里只管文件。
    /// </para>
    /// </summary>
    internal static class FileLog
    {
        /// <summary>写一行到 GeZi.log（自动加级别前缀并脱敏）。</summary>
        public static void Write(LogLevel level, string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            try
            {
                LogStore.Append(LogRedactor.Redact(LogClassify.PrefixOf(level) + msg));
            }
            catch
            {
                // 写日志失败绝不能影响调用方（这条路径上有下载线程与持久化 catch）。
            }
        }
    }
}
