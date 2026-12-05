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

namespace GeZi
{
    /// <summary>
    /// 设置对象的唯一所有者（2026-12-05 从宿主收口出来）。
    ///
    /// <para>
    /// 这一层只做一件事：把「谁持有 AppSettings」从宿主里挪出来。宿主保留一个同名的
    /// 读写属性转发到 <see cref="Current"/>，所以 393 处 <c>_settings.X</c>、
    /// 27 处 <c>SettingsStore.Save(_settings)</c> 一个字都不用改。
    /// </para>
    ///
    /// <para>
    /// 🚨 明确不做（6b 才做，需要单独一轮 + 设置项清单）：不合并 99 处 <c>_settings.X =</c>，
    /// 不改 27 处 Save 的调用时机，不引入「设置变更通知」。这里加任何逻辑都会让
    /// 「行为不变」这个前提失效。
    /// </para>
    ///
    /// <para>
    /// 唯一的坑：宿主的转发属性 setter 必须真写回来。构造函数里
    /// <c>_settings = SettingsStore.Load()</c> 一旦落空，20 个文件全 NRE、程序起不来。
    /// </para>
    /// </summary>
    internal sealed class SettingsAccess
    {
        /// <summary>当前生效的设置对象（启动时由 SettingsStore.Load 填，之后整体替换只发生在导入配置）。</summary>
        public AppSettings Current { get; set; }
    }
}
