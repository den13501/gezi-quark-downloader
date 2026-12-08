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

// ---- 本文件是 MainWindow 的 partial 之一（2026-12-05 新增） ----
// 职责：下载策略快照（DownloadPolicy）的捕获与发布。
//
// 为什么单独一个文件：这四个捕获点少一个，就会出现「改了设置不生效」——
// 而那种 bug 用户只能靠感觉描述（「限速好像没用」），日志里也看不出来。
// 集中在这里，谁加新设置项就得先面对这份清单。

using System;
using System.Collections.Generic;
using System.Threading;
using GeZi.Core.Api;
using GeZi.DownloadEngine.Planning;

namespace GeZi
{
    public partial class MainWindow
    {
        /// <summary>
        /// 当前配置快照的持有者（字段/版本号/Volatile 读写都在它里面）。
        /// 这里只留两行转发：<see cref="UiPolicy"/> 读、<see cref="RebuildPolicy"/> 写。
        /// </summary>
        private readonly DownloadPolicyProvider _policyProvider = new DownloadPolicyProvider();

        /// <summary>
        /// 取当前策略快照。没建过就现建一次（启动早期某些路径会先于捕获点调用）。
        /// <para>
        /// 后台线程**不要**直接读它 —— 请在方法入口取一次局部变量再进后台，
        /// 这样一批任务用的是同一版策略，不会跑到一半换值。
        /// </para>
        /// </summary>
        private DownloadPolicy UiPolicy
        {
            get { return _policyProvider.Current(CapturePolicy); }
        }

        /// <summary>
        /// 重建并发布快照。**四个捕获点都调它**：
        /// <list type="number">
        /// <item>启动：<c>LoadSettingsToUi()</c> 之后（必须先跑完目录可写兜底，否则快照里是旧目录）；</item>
        /// <item><c>ApplySettings()</c>：绝大多数设置项走这里；</item>
        /// <item><c>OnMaxTotalSpeedChanged</c>：它**不**走 ApplySettings（只改内存），漏了就「限速改了不生效」；</item>
        /// <item><c>OnSpeedTierChanged</c>：它也**不**走 ApplySettings，而且会就地夹四个 per-pan 值。</item>
        /// </list>
        /// </summary>
        private void RebuildPolicy()
        {
            try
            {
                var p = _policyProvider.Rebuild(CapturePolicy);

                // 版本号进详细日志：用户报「改了没生效」时，日志里能直接看出用的是哪一版。
                // T09：全局在飞上限。标准档 = 自动（按机器资源推导，256 封顶）；
                // 输出/超载档是用户**显式**要求更高并发，全局上限跟着档位走，不覆盖用户的选择。
                // T53：h2 连接数进配置。默认 48 与引擎常量一致，改它才生效。
                GeZi.DownloadEngine.Transport.H2ChunkTransport.MaxConnections = _settings.H2MaxConnections;

                int tier = GeZi.Core.Support.SpeedTier.Normalize(p.SpeedTier);
                // 显式档位就是用户的选择（标准 512 也一样），不再转成 0 走自动推导。
                GeZi.DownloadEngine.DownloadScheduler.ExplicitTier = GeZi.Core.Support.SpeedTier.Ceiling(tier);
                GeZi.DownloadEngine.DownloadScheduler.PlannedTasks = p.ConcurrentTasks > 0 ? p.ConcurrentTasks : 3;

                LogDetail(UiText.Get("String.Code.MainWindow.Policy.0f2984a1f4") + p.Revision + UiText.Get("String.Code.MainWindow.Policy.25c68da3b4") + p.ThreadsFor(PanKind.Quark)
                    + " / UC " + p.ThreadsFor(PanKind.Uc)
                    + UiText.Get("String.Code.MainWindow.Policy.614acf56f7") + p.ThreadsFor(PanKind.Aliyun)
                    + UiText.Get("String.Code.MainWindow.Policy.7fc66ad8fc") + p.ThreadsFor(PanKind.Xunlei)
                    + UiText.Get("String.Code.MainWindow.Policy.65a7088ceb") + p.ConcurrentTasks
                    + UiText.Get("String.Code.MainWindow.Policy.771a27b783") + (p.MaxTotalSpeedKb > 0 ? p.MaxTotalSpeedKb + " KB/s" : UiText.Get("String.Code.MainWindow.Policy.2e6789ec7c"))
                    + UiText.Get("String.Code.MainWindow.Policy.cb86d0c769") + GeZi.Core.Support.SpeedTier.Name(p.SpeedTier));
            }
            catch (Exception ex)
            {
                // 快照建不出来时不能把界面拖死：保留上一版（可能为 null，UiPolicy 会再试）。
                LogDetail(UiText.Get("String.Code.MainWindow.Policy.0bcfd435c8") + ex.Message);
            }
        }

        /// <summary>把 <see cref="_settings"/> 里的**配置类**字段抄进快照。</summary>
        private DownloadPolicy CapturePolicy(int revision)
        {
            var s = _settings;
            if (s == null)
            {
                // 构造早期：给一份全零策略（并发 0 会让 ThreadsFor 走默认值，安全）
                return new DownloadPolicy(revision, 3, 0, 0, 0, 0, 0, 32, 0, 1,
                    strictVerify: false, autoClean: true, outDir: "", partsRoot: "",
                    partsDirsKnown: (IEnumerable<string>)null);
            }

            return new DownloadPolicy(
                revision,
                s.ConcurrentTasks,
                s.SpeedTier,
                s.ThreadsQuark,
                s.ThreadsUc,
                s.ThreadsAliyun,
                s.ThreadsXunlei,
                s.HddMaxConcurrency,
                s.MaxTotalSpeedKb,
                s.AltLinks,
                s.StrictVerify,
                s.AutoClean,
                s.OutDir ?? "",
                s.PartsRoot ?? "",
                s.PartsDirsKnown);
        }
    }
}
