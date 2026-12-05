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

namespace GeZi.Core.Support
{
    /// <summary>一条日志该出现在哪里。</summary>
    public enum LogLevel
    {
        /// <summary>日常级：用户操作结果、任务结果（「简单」视图可见）。</summary>
        Daily = 0,

        /// <summary>专业级：过程细节（只有「详细」视图可见）。</summary>
        Detail = 1,

        /// <summary>诊断级：只进 GeZi.log 与诊断包，界面上两个视图都不显示。</summary>
        Trace = 2,
    }

    /// <summary>
    /// 日志分级判据。
    ///
    /// <para>
    /// 🚨 为什么单独搬出来：原来这套规则埋在 <c>MainWindow</c> 里（<c>IsDiagnosticOnly</c>
    /// 的 9 条前缀匹配 + <c>EnqueueLog</c> 里的 trace 计算 + 落盘前缀三处各写一遍），
    /// 而 <c>MainWindow</c> 是 WPF 类，<c>tests/GeZi.SelfTest</c> 根本引用不到 ——
    /// 于是「哪一行进哪个视图」这条规则**从来没有被任何断言覆盖过**。
    /// 前缀写错一个字符，日志就静默换档，用户看到的是「详细日志里没有我需要的行」。
    /// </para>
    ///
    /// <para>
    /// 判据落在**文本前缀**上，因为引擎日志进来时只有字符串（级别在
    /// <c>ActionLogger</c> 那侧已经折进 <c>[警告]</c>/<c>[调试]</c> 标签里）。
    /// </para>
    /// </summary>
    public static class LogClassify
    {
        /// <summary>这几类前缀只进诊断包，不上面向用户的「简单」「详细」两个视图。</summary>
        private static readonly string[] TracePrefixes =
        {
            "[调试]", "[警告]", "[h2]", "[诊断]",
            "[信息] 续传命中", "[信息] 收尾",
            "[卡顿]", "[慢操作]", "[资源]",
        };

        /// <summary>这句是不是「诊断级」—— 只看前缀，与前缀出现的规模无关。</summary>
        public static bool IsDiagnosticOnly(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;

            foreach (string p in TracePrefixes)
            {
                if (msg.StartsWith(p, StringComparison.Ordinal)) return true;
            }

            // 「连接租约」不在前缀上，是引擎句子里带的词（实测最吵的一类之一）
            return msg.IndexOf("连接租约", StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 一条日志最终落在哪一级。
        /// <para>
        /// 规则与改造前一致：诊断前缀**无论调用方说它是日常级还是专业级**都降到 Trace；
        /// 其余按调用方给的 <paramref name="detail"/> 走 Detail / Daily。
        /// </para>
        /// </summary>
        public static LogLevel Of(string msg, bool detail)
        {
            if (detail && IsDiagnosticOnly(msg)) return LogLevel.Trace;
            return detail ? LogLevel.Detail : LogLevel.Daily;
        }

        /// <summary>落盘前缀（GeZi.log 里用来区分全量日志的档次）。</summary>
        public static string PrefixOf(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace: return "[诊] ";
                case LogLevel.Detail: return "[详] ";
                default: return "";
            }
        }
    }
}
