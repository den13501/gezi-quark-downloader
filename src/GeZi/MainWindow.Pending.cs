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

// ---- 本文件是 MainWindow 的 partial 之一（代码规范化拆分，2026-10-24） ----
// 成员按功能归组，全部成员声明在同一 partial 类里，作用域与拆分前完全一致。
// 职责：未完成任务（续传）询问与恢复

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // ToggleButton（续传列表的真复选框）
using System.Windows.Data;                  // Binding（同上）
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;   // RenderTargetBitmap（主题切换的双快照）
using System.Windows.Threading;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.DownloadEngine.Planning;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Services;
using System.Text.RegularExpressions;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using SelectionMode = System.Windows.Controls.SelectionMode;
using MessageBox = System.Windows.MessageBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Run = System.Windows.Documents.Run;
using TextTrimming = System.Windows.TextTrimming;
using DiagClock = System.Diagnostics.Stopwatch;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;
using ShapePath = System.Windows.Shapes.Path;   // 避免与 System.IO.Path 撞名

namespace GeZi
{
    public partial class MainWindow : Window
    {
        /// <summary>
        /// 🚨🚨 2026-11-07 修「下载途中右键删除并移除，未完成记录还在、续传文件没删掉」：
        ///   删除时任务行被 RemoveTaskRow 从 _tasks 移除，SyncPending 的第 ③ 段
        ///   「保留磁盘上有、但这一轮没进 list 的记录」会把磁盘上那条旧记录**无条件捡回来**
        ///   → state.json 里永远留着一条「已暂停」→ 右上角「未完成 1」不消失；
        ///   而取消流程随后又按这份记录写一次 .geziresume。
        ///
        ///   这个集合记录「用户明确删除并移除过的 Dest」，SyncPending 的 ③ 段遇到就跳过。
        ///   带过期时间（60 秒），避免一个永远不清理的黑名单把将来**同名新建任务**也误杀。
        /// </summary>
        private static readonly Dictionary<string, DateTime> _deletedPendingDests =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>标记某条记录的 Dest 已被用户删除并移除，SyncPending 不再保留它。</summary>
        private static void MarkPendingDeleted(string dest)
        {
            if (string.IsNullOrEmpty(dest)) return;
            lock (_deletedPendingDests)
            {
                // 顺手清掉过期项，集合不会随使用时长无限增长。
                var now = DateTime.UtcNow;
                var expired = _deletedPendingDests
                    .Where(kv => (now - kv.Value).TotalSeconds > 60)
                    .Select(kv => kv.Key).ToList();
                foreach (var k in expired) _deletedPendingDests.Remove(k);
                _deletedPendingDests[dest] = now;
            }
        }

        /// <summary>判断某条磁盘记录是否属于「已被删除并移除」的任务。</summary>
        private static bool WasPendingDeleted(string dest)
        {
            if (string.IsNullOrEmpty(dest)) return false;
            lock (_deletedPendingDests)
            {
                DateTime at;
                if (!_deletedPendingDests.TryGetValue(dest, out at)) return false;
                // 超期后不再拦截：用户可能重新下载同一个路径，那是一条全新任务。
                return (DateTime.UtcNow - at).TotalSeconds <= 60;
            }
        }

        /// <summary>
        /// 把当前"未完成"的任务（排队/下载/暂停）写进持久化记录，
        /// 已完成的从记录里移除。供下次启动提示"有 N 个未完成任务"。
        /// 节流：只有"未完成任务的名字 + 状态 + 落盘路径"组合变了才真正写盘 ——
        /// OnJobUpdate 每 500ms 就来一次，无条件写盘等于持续小额 IO。
        /// </summary>
        /// <remarks>
        /// 🚨 2026-10-28：这里**必须合并，不能整体覆盖**。
        /// <para>
        /// 原来只遍历 <c>_tasks</c> 就 <c>SetPending(list)</c>，而 <c>_tasks</c> 里**没有**
        /// 那些「启动时弹续传框、用户点了稍后再说」的任务 —— 它们只存在于磁盘记录里。
        /// 于是只要列表发生任何一次增删（<c>_tasks.CollectionChanged</c> 直接挂在这里），
        /// 整份记录就被只含当前可见任务的列表覆盖掉：未完成任务入口消失、
        /// 分片全部变成永远没人回收的孤儿。
        /// </para>
        /// <para>
        /// 现在的语义是「**以 _tasks 为准做增量**」：
        /// ① <c>_tasks</c> 里非终态的任务 → 写入/更新；
        /// ② <c>_tasks</c> 里已经到终态的任务 → 不再写入（等于从记录里删掉）；
        /// ③ 记录里存在、但 <c>_tasks</c> 里**根本没有对应行**的 → 原样保留。
        /// </para>
        /// <para>
        /// ③ 是这次修复的关键：没有对应行不代表任务没了，只代表它这一轮没被载入。
        /// 用 <c>Dest</c> 做键（下载路径由 <c>UniquePath</c> 保证唯一），
        /// 不用 Name —— 同名不同路径的任务是合法的。
        /// </para>
        /// <para>
        /// ⚠️ <c>Cancelling</c> 必须算「非终态」：用户点取消后引擎正在
        /// <c>ClearPartial</c> 清分片，此时强杀进程 → 记录被丢掉、分片却没清完 →
        /// 那几 GB 分片和半截目标文件从此没有任何入口能看到、也永远不会被回收。
        /// </para>
        /// </remarks>
        private void SyncPending()
        {
            // 2026-12-04：包一层计时。它是 UI 线程上最重的一段（遍历任务 + 读写 state.json），
            // 超过 150ms 会记 [慢操作]，卡顿时看门狗会把它带进 [卡顿] 那一行里。
            DiagProbe.Measure("SyncPending", SyncPendingCore);
        }

        private void SyncPendingCore()
        {
            try
            {
                // 🚨 先算「状态分布」轻量指纹，没变就直接返回。
                // 进度帧（每秒上百次）绝不可能改变 pending 内容，但下面那段会
                // 遍历全部任务拼字符串 + 调 HistoryStore.GetPending()（读盘 + 反序列化 +
                // DPAPI 解密）。2000 个任务时那就是每秒上百次全量读盘 → 界面彻底卡死。
                // 这个循环只读 State 枚举，2000 个任务也就几微秒。
                int nQueued = 0, nDown = 0, nPaused = 0, nCancel = 0;
                foreach (var t in _tasks)
                {
                    switch (t.State)
                    {
                        case JobState.Queued: nQueued++; break;
                        case JobState.Downloading: nDown++; break;
                        case JobState.Paused: nPaused++; break;
                        case JobState.Cancelling: nCancel++; break;
                    }
                }
                // 任务总数也要进去：删任务/加任务可能不改变上面四个计数
                // 🚨 Queued 与 Downloading 合并计数：pending 记录里两者的**内容完全相同**
                //    （都写 Name|State|Dest，State 变化只影响这一个字段），
                //    但 30 路并发每秒会有几十个任务 Queued→Downloading，
                //    分开计数就等于每秒触发几十次全量读写。合并后这条迁移不再触发。
                int light = _tasks.Count * 100000 + (nQueued + nDown) * 1000 + nPaused * 10 + nCancel;
                if (light == _pendingLightSig)
                    return;
                _pendingLightSig = light;

                // 🚨 顺次取链期间：每块 30 个入队都会让 _tasks.Count 变一次 →
                // 上面那个指纹失效 → 走到下面「读整个 state.json + 8000 次 DPAPI 解密
                // + 加密写盘」。2000 个文件 = 67 块 = 67 次全量往返，UI 线程直接冻死。
                // 这里改成「每跳过 10 次才真落一次」，取链期间的开销降到 1/10。
                if (_pendingSuppress > 0 && ++_pendingSkipped < _pendingSkipLimit)
                    return;
                _pendingSkipped = 0;

                var sb = new StringBuilder();
                var list = new List<PendingTask>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 2026-11-05：先读一次磁盘上的旧记录，建立 Dest → 创建时刻 映射。
                // ⚠️ 必须在重建列表**之前**读：SyncPending 每轮都会 new PendingTask，
                //    若这里无条件写 DateTime.Now，昨天的任务每次刷新都会被刷成"今天"。
                //    只有磁盘上确实没有这条记录（= 本次会话新建）才用当前时间。
                List<PendingTask> existing = null;
                try { existing = HistoryStore.GetPending(); }
                catch
                {
                    // HistoryStore.GetPending 读失败会隔离坏文件并返回空表、不会抛；existing 为 null 时创建时间回退为「本次会话新建」，账号指纹由本轮扫描补。
                }
                var createdAtOf = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                // 同一 Dest 已记录的账号指纹（任务归属一经确定就不再变）
                var accountTagOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (existing != null)
                {
                    foreach (var old in existing)
                    {
                        if (old == null || string.IsNullOrEmpty(old.Dest)) continue;
                        if (old.CreatedAtTicks > 0 && !createdAtOf.ContainsKey(old.Dest))
                            createdAtOf[old.Dest] = old.CreatedAtTicks;
                        if (!string.IsNullOrEmpty(old.AccountTag) && !accountTagOf.ContainsKey(old.Dest))
                            accountTagOf[old.Dest] = old.AccountTag;
                    }
                }
                long nowTicks = DateTime.Now.Ticks;

                foreach (var t in _tasks)
                {
                    // 更新包下载不持久化：跨重启续传没有意义，且避免 Pending 信息残缺
                    if (t.Job.SkipPersist)
                        continue;
                    // 🚨🚨 2026-11-14 改：把 Failed 也纳入持久化。
                    //   原来只存 Queued/Downloading/Paused/Cancelling，失败任务**完全不入库**，
                    //   于是「下载失败 → 关掉软件 → 再打开」任务就彻底消失了：
                    //   用户既看不到它、也没有任何入口把它接着下（.geziresume 明明还在盘上）。
                    //   现在失败也算「未完成」——它确实没完成，而且续传点完好，
                    //   用户点「重试下载」就能从断点继续，一个字节都不白下。
                    //   ⚠️ 只加 Failed，不动 Cancelled：用户主动取消的语义是「不要了」。
                    if (t.State == JobState.Queued || t.State == JobState.Downloading
                        || t.State == JobState.Paused || t.State == JobState.Cancelling
                        || t.State == JobState.Failed)
                    {
                        // 签名里带 Dest：原来只有 Name|State，导致同一任务换了落盘路径
                        // （用户改下载目录后重新入队）时签名不变、新路径永远不落盘，
                        // 重启后 Size/Stoken 全是旧的。
                        sb.Append(t.Name).Append('|').Append(t.State)
                          .Append('|').Append(t.Job.Dest).Append(';');
                        var pi = t.Job.Pending;
                        list.Add(new PendingTask
                        {
                            Name = t.Name,
                            Dest = t.Job.Dest,
                            Url = t.Job.Url,
                            Fid = pi?.Fid,
                            Token = pi?.Token,
                            FromShare = pi?.FromShare ?? false,
                            // 🚨🚨 2026-11-02 修「重启后续传只有 4 条线程」的**真正根因**。
                            //   原来这里写死 Size = t.Total，而 t.Total 来自**进度回调** ——
                            //   任务还没开始下（或刚入队就重启）时它是 0，于是把取链时
                            //   PendingInfo.Size 里本来就正确的真实大小**覆盖成 0** 落盘。
                            //   重启后 ThreadAllocator 对 size<=0 只给 minPerFile=4，
                            //   水位填充又明确跳过 size<=0 的项 → 永远钉死在 4 路。
                            //   正解：进度回调给过真值就用它（下载中可能比取链更准），
                            //   否则回落到 PendingInfo.Size（取链时拿到的真实大小）。
                            Size = t.Total > 0 ? t.Total : (pi != null ? pi.Size : 0),
                            StreamPlay = true,      // 共写模式已删除，恒可边下边播
                            StreamPlayMode = true,
                            Status = t.StatusText,
                            // 🚨 2026-11-22：失败原因也要落盘。
                            //   原来只写「失败」两个字，用户重开软件只能看到「这条不能续传」，
                            //   完全不知道上次是怎么断的 —— 而 ResumeHint 这个字段早就为这件事
                            //   设计好了（见 PendingTask.ResumeHint 的注释），却一直没人写。
                            //   t.Error 是 ErrorText.DescribeDownloadError 翻好的人话，直接用。
                            ResumeHint = t.State == JobState.Failed ? (t.Error ?? "") : "",
                            // 直链 + 请求头（加密）：断网/取链失败时的兜底，见 LinkSnapshot 的注释。
                            LinkSnapshot = GeZi.Core.Support.LinkSnapshot.Pack(
                                t.Job.Url, t.Job.Cookie, t.Job.Referer,
                                t.Job.UserAgent, t.Job.Origin),
                            // ---- 续传所需（重启后重取链）----
                            PwdId = pi?.PwdId,
                            Stoken = pi?.Stoken,
                            Passcode = pi?.Passcode,
                            RelDir = pi?.RelDir,
                            // 自动重解析分享的上下文（stoken 过期自愈用）
                            StartFid = pi?.StartFid,
                            ShareRelDir = pi?.ShareRelDir,
                            Md5 = pi?.Md5,
                            Sha1 = pi?.Sha1,
                            Sha256 = pi?.Sha256,
                            // 来源网盘：0=夸克。续传时据此选客户端，不能丢。
                            PanKindValue = pi?.PanKind ?? 0,
                            // ==================== 2026-11-03：续传信息补全 ====================
                            // 这三个字段是「百分百能续传」的核心：
                            //   Source   —— 明确是「我的网盘 / 免转存 / 已转存 / provider 分享」，
                            //               取代 FromShare 一个 bool 表达三种语义的旧做法；
                            //   ShareUrl —— 原始分享链接，PwdId/stoken 都失效时的**唯一兜底**；
                            //   SavedFid —— 转存后的 fid（取链要用它，不是分享里的原 fid）。
                            // ⚠️ FromShare 仍然照常赋值（上面已有），它是「旧代码读新记录」的桥梁。
                            Source = (int)ResolvePendingSource(pi),
                            ShareUrl = pi?.ShareUrl,
                            SavedFid = pi?.SavedFid,
                            // 2026-11-05：沿用磁盘上的原始创建时刻，只有全新任务才用现在。
                            // ⚠️ 不能用内联 out 声明（老语言版本不支持），先查再取。
                            CreatedAtTicks = CreatedAtFor(createdAtOf, t.Job.Dest, nowTicks),
                            // 2026-11-14：记下"这条任务属于哪个账号"。
                            // 同一个 Dest 已有旧记录时**沿用旧 Tag** —— 任务中途换账号不能改归属，
                            // 否则续传点还在、却已经认不出是谁的下载了。
                            AccountTag = AccountTagFor(accountTagOf, t.Job.Dest, pi),
                        });
                        if (!string.IsNullOrEmpty(t.Job.Dest))
                            seen.Add(t.Job.Dest);
                    }
                }

                // 🚨🚨 2026-11-06 修「全部下完了，右上角还挂着未完成 1」：
                //   ③ 原来无条件保留「磁盘上有、但这一轮没进 list 的记录」，
                //   本意是保护「用户点了稍后再说、只存在于磁盘记录里」的任务。
                //   但任务完成后 State=Completed，不进 list、也不进 seen，
                //   于是磁盘上那条旧记录每轮都被 ③ 捡回来 → **永远删不掉**。
                //   日志实锤：20:24:12「全部完成」、20:24:45 又「未完成的任务已保留」，
                //   state.json 里那条状态还停在「排队中」。
                //
                //   正解：先收集「当前已处于终态的任务」的 Dest；
                //   磁盘记录若落在这些 Dest 上，说明它对应的任务已经结束，不再保留。
                //   ⚠️ 只排除 Completed / Cancelled。
                //      **Failed 绝不能排除**（2026-11-14 改）：失败任务现在会进 list 持久化，
                //      「未完成」入口要留着让用户点「重试下载」从断点接着下。
                //      把它们排掉 = 用户看到一个还在盘上的 .geziresume，却没有任何入口可用。
                //      Cancelling 是非终态（强杀时分片可能还没清完），也必须继续保留 —— AGENTS.md 二十一节红线。
                var terminalDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in _tasks)
                {
                    if (t?.Job == null || string.IsNullOrEmpty(t.Job.Dest)) continue;
                    if (t.State == JobState.Completed || t.State == JobState.Cancelled)
                        terminalDests.Add(t.Job.Dest);
                }

                // ③ 保留磁盘上有、但这一轮没进 _tasks 的记录。
                //    existing 已在循环前读过一次（建创建时刻映射用），这里复用，
                //    不再重复读盘 + DPAPI 解密。
                if (existing != null)
                {
                    foreach (var old in existing)
                    {
                        if (old == null) continue;
                        if (string.IsNullOrEmpty(old.Dest)) continue;
                        if (seen.Contains(old.Dest)) continue;
                        // 用户明确「删除并移除」过 → 无论磁盘记录状态如何，一律不再捡回来。
                        // （2026-11-07 实测：删完又冒出「已暂停」，state.json 残留一条）
                        if (WasPendingDeleted(old.Dest)) continue;
                        // 对应任务已经终态 → 这条待续记录已无意义，丢弃。
                        if (terminalDests.Contains(old.Dest)) continue;
                        // 同一份记录里也不能出现两条相同 Dest（历史脏数据兜底）
                        if (!seen.Add(old.Dest)) continue;
                        list.Add(old);
                    }
                }

                string sig = sb.ToString();
                // 记录条数也要进签名：③ 那部分变化不会体现在 sb 里，
                // 不带上就会「保留了新记录但签名没变 → 不写盘」。
                if (existing != null && existing.Count != list.Count)
                    sig += "#" + list.Count;
                // 🚨 2026-11-06：有任务刚进入终态时，必须强制写一次盘。
                //   否则「本轮清空了非终态任务、但磁盘旧记录被 ③ 排除掉」这种变化
                //   可能因为 sb 恰好相同而被 _pendingSig 早退吞掉，
                //   右上角「未完成」徽章就一直不刷新。
                if (terminalDests.Count > 0)
                    sig += "#T" + terminalDests.Count;
                if (sig == _pendingSig)
                    return;
                _pendingSig = sig;
                HistoryStore.SetPending(list);
                // 2026-11-04：静音机制已整体废弃（见 Settings.PendingReminderMuted 的注释），
                // 这里不再需要「指纹比对 → 清静音」那段逻辑，直接刷新入口即可。
                RefreshPendingEntry();
            }
            catch
            {
                // 不能静默（写盘失败已有 [state] Detail，但 _pendingSig 在写盘前就更新，同指纹会被早退吞掉、不再重试）：应让 SetPending 返回 bool 并仅在成功后更新 _pendingSig。
            }
        }


        /// <summary>
        /// 查这条任务的原始创建时刻；磁盘上没有（= 本次会话新建）才用当前时间。
        /// 单独抽出来是为了避开内联 out 变量声明（保持与项目现有语言版本一致）。
        /// </summary>
        private static long CreatedAtFor(Dictionary<string, long> map, string dest, long nowTicks)
        {
            long born;
            if (!string.IsNullOrEmpty(dest) && map.TryGetValue(dest, out born) && born > 0)
                return born;
            return nowTicks;
        }

        /// <summary>
        /// 算出这条任务应当记录的「账号指纹」。
        /// <para>
        /// 优先级：① 磁盘上同一 Dest 的旧记录（任务归属不能因为中途换账号而改变）
        /// → ② 这条任务自己的 <c>PendingInfo</c> 指纹（入队时就确定了）
        /// → ③ 当前凭证的指纹（兜底，老任务没有前两者的值）。
        /// </para>
        /// </summary>
        private string AccountTagFor(Dictionary<string, string> oldTags, string dest, PendingInfo pi)
        {
            string tag;
            if (!string.IsNullOrEmpty(dest) && oldTags.TryGetValue(dest, out tag) && !string.IsNullOrEmpty(tag))
                return tag;
            if (pi != null && !string.IsNullOrEmpty(pi.AccountTag))
                return pi.AccountTag;
            try
            {
                // 这条任务来自哪家网盘就用哪家的凭证算指纹（不能一律用夸克 Cookie）。
                // 🚨 走 ComputeAccountTag 而不是直接 StableCookieFingerprint：
                //   阿里/迅雷要用稳定设备号，不能拿会轮换的 token 当指纹。
                PanKind kind = pi != null ? (PanKind)pi.PanKind : _panAccount.ActiveKind;
                return ComputeAccountTag((int)kind);
            }
            catch { return ""; }
        }


        // ---------------- 任务管理 ----------------

        /// <summary>
        /// 工具栏那个合并后的「暂停全部 / 恢复全部」按钮 —— 按当前任务状态决定做什么。
        /// </summary>
        /// <remarks>
        /// 用户反馈「暂停全部和恢复全部可以弄成一个按钮」。原来两个独立按钮
        /// 在任何时刻都只有一个是"有意义"的（没在下载时点「暂停全部」什么也不会发生），
        /// 合并成一个会自己换文案/图标的按钮更省地方也更清楚。
        /// </remarks>
        private void OnPauseAllOrResume(object sender, RoutedEventArgs e)
        {
            bool anyRunning = _tasks.Any(t => t.State == JobState.Downloading || t.State == JobState.Queued);
            if (anyRunning)
            {
                foreach (var t in _tasks)
                {
                    if (t.State == JobState.Downloading || t.State == JobState.Queued)
                    {
                        t.Job.PauseJob();
                        // 与单个暂停同理：先置标志再改状态，否则进度上报会把 Paused 覆盖掉
                        t.PauseRequested = true;
                        t.State = JobState.Paused;
                    }
                }
            }
            else
            {
                foreach (var t in _tasks)
                {
                    if (t.State == JobState.Paused)
                    {
                        t.PauseRequested = false;
                        t.Job.ResumeJob();
                        t.State = JobState.Downloading;
                    }
                }
            }
            UpdatePauseAllButton(force: true);
        }


        private void OnTaskResume(object sender, RoutedEventArgs e)
        {
            foreach (var t in TasksFromMenu(sender)) ResumeTask(t);
        }


        /// <summary>恢复单个任务（右键菜单与行内按钮共用）。</summary>
        private void ResumeTask(TaskItem t)
        {
            if (t == null) return;
            if (t.State == JobState.Paused)
            {
                t.PauseRequested = false;   // 先清标志，否则会继续忽略核心的 Downloading
                t.Job.ResumeJob();
                t.State = JobState.Downloading;
                Log(UiText.Get("String.Code.MainWindow.Pending.0407183364") + t.Name);
            }
            else if (t.State == JobState.Failed)
            {
                // 🚨🚨 2026-11-14 新增：失败任务也能直接重试（用户硬要求
                //   「任何文件都不可以轻易说失败，必须有其他路径继续下载」）。
                //   ⚠️ 不能复用 Paused 那条路：失败任务的 Job 已经跑完、CancellationToken
                //     可能已触发、服务实例也从调度器表里摘掉了，直接 ResumeJob() 什么都
                //     不会发生。必须**重新入队**：借磁盘上那条 PendingTask 记录重走一遍
                //     取链 + 下载，引擎会自动命中 .geziresume 从断点接着下。
                RetryFailedTask(t);
            }
            else
            {
                Log(UiText.Get("String.Code.MainWindow.Pending.46c23b67be") + t.StatusText + "）");
            }
        }


        /// <summary>
        /// 把一条失败任务重新排队，从断点接着下。
        /// <para>
        /// 做法：先用这条任务的 Dest 在磁盘待续传记录里找到对应条目（SyncPending 已经把
        /// Failed 也写进去了，所以一定找得到），然后把这**一条**交给
        /// <see cref="ResumePendingBatchAsync"/> —— 它本来就负责「重新取链 + 从断点续传」，
        /// 走的是和新任务完全一样的成熟链路，不需要另写一套。
        /// </para>
        /// <para>
        /// 找不到记录时（老版本留下的失败任务、或记录已被清理）退回「重新下载原链接」，
        /// 至少不让用户看到「点了没反应」。
        /// </para>
        /// </summary>
        private void RetryFailedTask(TaskItem t)
        {
            if (t?.Job == null) return;

            // 手动重试 = 用户亲自在盯这条任务，自动重试的轮数从头算
            // （否则「手动试过一次」会把自动重试的额度吃掉）。
            t.FailedAtUtc = DateTime.MinValue;
            if (t.Job.Dest != null)
                _autoRetryRoundsByDest.Remove(t.Job.Dest);
            string dest = t.Job.Dest;
            string name = t.Name;

            // 先从界面上摘掉旧的失败行：等一会儿新行会以「排队中」重新出现。
            // ⚠️ 必须在异步之前摘，否则用户会看到「失败」和「排队中」两行并存。
            RemoveTaskRow(t);

            List<PendingTask> all = null;
            try { all = HistoryStore.GetPending(); }
            catch
            {
                // GetPending 内部已降级为空表不会抛；target 为 null 时走 ResumeTaskByUrl，明确提示用户回浏览页重新点下载，不会静默不动。
            }
            PendingTask target = null;
            if (all != null && !string.IsNullOrEmpty(dest))
            {
                foreach (var p in all)
                {
                    if (p == null || string.IsNullOrEmpty(p.Dest)) continue;
                    if (string.Equals(p.Dest, dest, StringComparison.OrdinalIgnoreCase))
                    {
                        target = p;
                        break;
                    }
                }
            }

            if (target == null)
            {
                // 没有待续传记录 → 只能从头来。仍然给用户一个明确出路。
                Log(UiText.Get("String.Code.MainWindow.Pending.c2f26d7850") + name);
                ResumeTaskByUrl(t);
                return;
            }

            Log(UiText.Get("String.Code.MainWindow.Pending.ddcc9a2d3f") + name + UiText.Get("String.Code.MainWindow.Pending.502b5eb341"));
            // 走与「未完成」入口完全相同的续传链路。
            // ⚠️ 不 await：它内部有大量异步 I/O，UI 线程不能等；它自己会回主线程更新界面。
            _ = ResumePendingBatchAsync(new List<PendingTask> { target });
        }


        /// <summary>
        /// 没有待续传记录时的兜底：明确告诉用户下一步怎么做。
        /// <para>
        /// ⚠️ 这里**不**尝试复用原 job 重新下载 —— <see cref="DownloadJob.Cancel"/> 是只读的
        /// <c>CancellationTokenSource</c>，一旦取消无法复位（net48 没有 <c>TryReset</c>），
        /// 硬塞回去只会得到一个立刻又取消的空转任务，比不做事更糟。
        /// 正常路径下走不到这里：SyncPending 已把 Failure 也写进磁盘记录。
        /// </para>
        /// </summary>
        private void ResumeTaskByUrl(TaskItem t)
        {
            string name = t?.Name ?? "";
            Log(UiText.Get("String.Code.MainWindow.Pending.25b2279fb6") + name);
            AppDialog.Show(this,
                UiText.Get("String.Code.MainWindow.Pending.8841f3609a")
                + UiText.Get("String.Code.MainWindow.Pending.0043230dc5"),
                UiText.Get("String.Code.MainWindow.Pending.501cb70d6d"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }



        /// <summary>
        /// 清理**孤儿续传记录**（T24，2026-12-04）：目标文件对应的任务已经不存在、
        /// 且 30 天没有动过的 `.geziresume`。
        ///
        /// <para>
        /// 为什么不直接删：判据是我们自己推的（没有任务 + 够老），万一把一条还能续的记录
        /// 判成孤儿，用户就永久丢了进度。所以：① 先逐条写日志，② 删除走**回收站**
        /// （<see cref="GeZi.Core.Support.RecycleBin"/>），③ 只扫当前下载目录的**顶层**
        /// （不递归几十万文件），④ 30 天以内一律不碰。
        /// </para>
        /// <para>
        /// 跑在后台线程：目录可能有大量文件，启动路径上不能做重 I/O。
        /// </para>
        /// </summary>
        private void SweepOrphanResumeFiles()
        {
            string outDir;
            try { outDir = EffectiveOutDir(); }
            catch { return; }
            if (string.IsNullOrWhiteSpace(outDir)) return;

            // UI 线程先把「已知任务」快照下来，后台线程只读这份快照。
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var t in _tasks)
                {
                    string d = t?.Job?.Dest;
                    if (!string.IsNullOrEmpty(d)) known.Add(d);
                }
                var pending = HistoryStore.GetPending();
                if (pending != null)
                {
                    foreach (var p in pending)
                    {
                        if (p != null && !string.IsNullOrEmpty(p.Dest)) known.Add(p.Dest);
                    }
                }
            }
            catch
            {
                // 这里的快照构建不会因读盘失败抛（GetPending 内部降级为空表）；即便异常，清理还有「30 天未动 + 只扫顶层 + 移入回收站可还原」三重闸门。
            }

            var th = new Thread(() =>
            {
                try
                {
                    if (!Directory.Exists(outDir)) return;

                    var orphans = new List<string>();
                    foreach (string f in Directory.GetFiles(outDir, "*.geziresume"))
                    {
                        string dest = f.Substring(0, f.Length - ".geziresume".Length);
                        if (known.Contains(dest)) continue;

                        DateTime mtime;
                        try { mtime = File.GetLastWriteTimeUtc(f); } catch { continue; }
                        if ((DateTime.UtcNow - mtime).TotalDays < 30) continue;   // 30 天以内不碰

                        orphans.Add(f);
                    }

                    if (orphans.Count == 0) return;

                    LogFromWorker(string.Format(
                        UiText.Get("String.Code.MainWindow.Pending.a1a2b6c29b"),
                        orphans.Count));
                    foreach (string f in orphans)
                        LogFromWorker("  - " + Path.GetFileName(f));

                    int moved = 0, failed = 0;
                    foreach (string f in orphans)
                    {
                        if (GeZi.Core.Support.RecycleBin.TryDelete(f)) moved++;
                        else failed++;
                    }

                    LogFromWorker(string.Format(
                        UiText.Get("String.Code.MainWindow.Pending.d9151f0b02"),
                        moved,
                        failed > 0 ? UiText.Get("String.Code.MainWindow.Pending.89a2b54b21") + failed + UiText.Get("String.Code.MainWindow.Pending.749d28ce8c") : ""));
                }
                catch (Exception ex)
                {
                    LogFromWorker(UiText.Get("String.Code.MainWindow.Pending.4ff0264c8f") + ex.Message);
                }
            });
            th.IsBackground = true;
            th.Name = "gezi-orphan-resume-sweep";
            th.Start();
        }


        private void ShowPendingOnStartup()
        {
            List<PendingTask> all;
            try { all = HistoryStore.GetPending(); }
            catch { return; }
            if (all == null || all.Count == 0)
                return;

            foreach (var p in all)
            {
                LogDetail("  - " + p.Name + "  [" + (p.Status ?? "") + "]"
                    + (string.IsNullOrEmpty(p.ResumeHint) ? "" : "  " + p.ResumeHint));
            }

            var resumable = all.Where(p => p != null && p.CanResume).ToList();
            var notResumable = all.Where(p => p == null || !p.CanResume).ToList();

            var dlg = new Window
            {
                Owner = this,
                Title = UiText.Get("String.Code.MainWindow.Pending.213ae70276"),
                // 2026-12-06（用户要求彻底重构）：固定尺寸，高度按内容算。
                // 原来 660×560 可缩放：一两条任务时下面空出四百像素的白，
                // 窗口本身又比软件里所有弹窗都大，看着像另一个软件。
                ResizeMode = ResizeMode.NoResize,
            };
            DialogChrome.StyleWindow(dlg, 520, 420);

            var root = DialogChrome.DialogRoot();
            // 四行：说明 / 统计条 / 列表(自适应，封顶可滚动) / 按钮区
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 标题已画在自绘标题栏里（2026-10-26），内容区不再重复。
            // 2026-11-01 重做：原来是一整块灰底 Tip（两行粗字），占掉大量纵向空间。
            //   现在收成一行小字 —— 信息不减，但视觉重量降下来（现代大厂做法）。
            // 2026-12-05 用户要求：这段说明字全部删掉。
            // 「继续下载」按钮本身就是一句话说明；把它写成两行文字，
            // 只会把用户每次都要读一遍的东西变成噪音。
            // Row 0 保留为空 Auto 行（0 高），下面的行号不用改。

            // 统计条：把「共几个 / 可续传几个 / 已勾选几个」集中成一行小字。
            // 原来这些数字散落在说明文字里，用户勾选时看不出"我到底选了几个"。
            var statText = new TextBlock
            {
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            statText.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");

            // 全选改成无边框文字按钮：它是辅助操作，不该和主按钮抢重量，
            // 也不该在一个已经很紧的统计行里多一个描边盒子。
            var selAllTop = new Button
            {
                Content = UiText.Get("String.Code.MainWindow.Pending.00c8a8f256"),
                FontSize = 11.5,
                Padding = new Thickness(8, 2, 8, 2),
                ToolTip = UiText.Get("String.Code.MainWindow.Pending.ee4595aa42"),
            };
            var ghostStyle = TryFindResource("GhostButton") as Style;
            if (ghostStyle != null) selAllTop.Style = ghostStyle;
            DockPanel.SetDock(selAllTop, Dock.Right);

            var statRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            statRow.Children.Add(selAllTop);
            statRow.Children.Add(statText);
            Grid.SetRow(statRow, 1);
            root.Children.Add(statRow);

            // 「续传界面的文件前面有个对勾太误导人了，
            //  让人以为已经自动勾选了」。
            //  原来是在 Display 字符串前面拼了一个 "✓"（表示"可续传"），可它长得
            //  就像"已勾选"；再加上 ListBox 的选中蓝底，整行看起来就是"已经选好了"，
            //  于是用户以为可以直接点「继续下载」，结果按钮是灰的（一个都没真勾上）。
            //  → 换成**真正的复选框**：默认全部不勾，勾选态与按钮可用性直接联动。
            var wrappers = new List<PendingRow>();
            foreach (var p in all) wrappers.Add(new PendingRow(p));

            // 2026-11-05：按「今天 / 昨天 / 更早」分组。
            //   · wrappers 保持全量平铺，按钮统计/勾选状态仍按它算，不受分组影响；
            //   · 只有 ListBox 的显示源换成带 GroupDescriptions 的视图；
            //   · 排序键：分组顺序 → 组内按创建时刻倒序（新的在上）。
            //   · 旧记录 CreatedAtTicks=0 → DateGroupOrder=3，稳定落到「更早」。
            var sorted = wrappers
                .OrderBy(w => w.DateGroupOrder)
                .ThenByDescending(w => w.CreatedAtTicks)
                .ToList();
            // 只按「DateGroup」一层分组；组间顺序由 sorted 的顺序决定
            // （ListCollectionView 按首次出现的分组键排组，sorted 已按 DateGroupOrder 排好）。
            var groupedView = new ListCollectionView(sorted);
            groupedView.GroupDescriptions.Add(new PropertyGroupDescription("DateGroup"));

            // 「全选」已在统计条右侧（selAllTop），这里不再重复造一个。
            var selAll = selAllTop;
            var resumeBtn = DialogChrome.PrimaryButton(UiText.Get("String.Code.MainWindow.Pending.a65161f6a2"));
            var discardBtn = DialogChrome.SecondaryButton(UiText.Get("String.Code.MainWindow.Pending.86446cd745"));
            var closeBtn = DialogChrome.SecondaryButton(UiText.Get("String.Code.MainWindow.Pending.df39795da2"));
            // 主按钮加宽、加重 —— 用户来这个窗口的唯一目的就是「继续下载」，
            // 它必须是视觉上最突出的那个（原来四个按钮等宽等重，主次全无）。
            resumeBtn.MinWidth = 120;
            resumeBtn.FontWeight = FontWeights.SemiBold;
            discardBtn.Foreground = TryFindResource("DangerBrush") as Brush;

            // 用 ListBox + 复选（ItemsSource 为包装对象，便于双向绑定 IsChecked）
            var box = new ListBox
            {
                SelectionMode = SelectionMode.Single,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4),
            };
            var plainStyle = TryFindResource("PlainListBox") as Style;
            if (plainStyle != null) box.Style = plainStyle;
            // 行容器换成卡片样式（圆角 + 悬停 + 选中主色淡底），
            // 不再用 WPF 默认的系统蓝矩形选中框。
            var rowStyle = TryFindResource("PendingListItem") as Style;
            if (rowStyle != null) box.ItemContainerStyle = rowStyle;
            box.Padding = new Thickness(2);
            box.Background = Brushes.Transparent;
            // 2026-12-06：列表高度封顶（约 6 行），超出自己滚动；
            // 配合窗口按内容取高，一条任务就是一个小弹窗，十条也不会撑成全屏。
            box.MaxHeight = 320;
            // ⚠️ **必须**给 ItemTemplate：ListBox 的项没有模板时会调 ToString()，
            //    而 PendingRow 没重写它 → 用户看到一列
            //    「GeZi.MainWindow+PendingRow」（用户反馈：「续传的时候为什么都
            //    显示同样的东西，不应该显示需要续传的文件名吗」）。
            box.ItemTemplate = BuildPendingRowTemplate();
            // 2026-11-05：用分组视图当数据源，不再逐条 Add。
            // ⚠️ 一旦设了 ItemsSource 就不能再往 box.Items 里 Add（会抛
            //    「使用 ItemsSource 时操作无效」），所以这里必须整体替换。
            box.ItemsSource = groupedView;

            // 分组标题样式：一行小字 + 细分隔线，不抢文件行的视觉重量。
            // GroupStyle 的 HeaderTemplate 里 Name 就是分组键（DateGroup）。
            var groupStyle = new GroupStyle();
            var headerTemplate = new DataTemplate();
            var nameFactory = new FrameworkElementFactory(typeof(TextBlock));
            nameFactory.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            nameFactory.SetValue(TextBlock.FontSizeProperty, 11.5);
            nameFactory.SetValue(TextBlock.MarginProperty, new Thickness(8, 10, 8, 4));
            nameFactory.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            headerTemplate.VisualTree = nameFactory;
            groupStyle.HeaderTemplate = headerTemplate;
            box.GroupStyle.Add(groupStyle);

            // 2026-11-02 用户反馈「双击不能选中文件」：
            //   原来没有任何点击/双击绑定，勾选只能精确点中那个 18px 的小方框。
            //   而用户的心理模型是「列表 = 整行可点」，于是出现
            //   「点了行、有蓝底、以为选中了、其实没勾」—— 截图里 78.dzip 正是现场。
            //   现在整行点击即翻转勾选（IDM / Motrix / 迅雷的通行做法）。
            //   必须判 e.OriginalSource：点中复选框本身时不要重复翻转（会翻两次等于没翻）。
            box.PreviewMouseLeftButtonDown += (s2, e2) =>
            {
                try
                {
                    if (FindAncestorCheckBox(e2.OriginalSource as DependencyObject) != null)
                        return;

                    var row = ResolvePendingRow(box, e2.OriginalSource as DependencyObject);
                    if (row == null || !row.CanResume) return;

                    row.IsChecked = !row.IsChecked;
                    e2.Handled = true;
                }
                catch
                {
                    // 整行点击只是翻转内存里的 IsChecked；异常时保持原勾选，用户仍可点复选框本身，「继续下载」按钮会按当前勾选重新收集。
                }
            };

            // 2026-12-05 用户要求：不要「灰壳套白卡」，按下载历史那套来——
            // 整窗一色，列表直接铺在弹窗底色上，行自带圆角底与悬停/选中反馈。
            Grid.SetRow(box, 2);
            root.Children.Add(box);

            // 🚨 2026-11-01：「全选可续传」已经在统计条右侧（selAllTop），
            //   **绝不能**再塞进按钮行 —— 同一个 WPF 元素不能有两个父容器，
            //   否则抛「指定的元素已经是另一个元素的逻辑子元素」→ 整个弹窗建不出来，
            //   用户看到的就是「续传框根本不弹」。
            //   底部只放三个：稍后再说 / 丢弃 / 继续下载（主操作在最右）。
            // 2026-12-06（用户要求）：按材料规范重排底部。
            //   Material 3 对话框的动作规则：确认按钮贴着尾侧（LTR = 最右）、
            //   cancel 在它左边，且不能把取消类放到确认右侧。
            //   破坏性操作（丢弃）单独靠左、红色文字，与主操作隔开 ——
            //   原来三个按钮等距挤在右下角，看不出哪个是主动作。
            var btns = new Grid();
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(discardBtn, 0);
            btns.Children.Add(discardBtn);

            closeBtn.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(closeBtn, 2);
            btns.Children.Add(closeBtn);

            Grid.SetColumn(resumeBtn, 3);
            btns.Children.Add(resumeBtn);

            var footer = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            var divider = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 14) };
            divider.SetResourceReference(Border.BackgroundProperty, "BorderBrushSoft");
            footer.Children.Add(divider);
            footer.Children.Add(btns);
            Grid.SetRow(footer, 3);
            root.Children.Add(footer);

            dlg.Content = root;

            // 2026-12-06：窗口高度按内容算（一条任务就是一个小弹窗）。
            DialogChrome.FitToContent(dlg, root, 520);

            // 「没勾任何文件时『继续下载』是灰的，用不了」。
            // 这个禁用态本身是对的（一个都没勾时点它没有任何意义），
            // 真正的问题是上面那个假对勾让人以为已经勾好了 —— 现在换成真复选框，
            // 并让按钮状态**实时跟着勾选走**：勾一个立刻变亮，全取消立刻变灰。
            Action syncResumeBtn = () =>
            {
                int picked = wrappers.Count(w => w.IsChecked && w.CanResume);
                resumeBtn.IsEnabled = picked > 0;
                // 按钮文案带上数量，用户一眼知道"我这一下会续几个"
                resumeBtn.Content = picked > 0 ? UiText.Get("String.Code.MainWindow.Pending.e76815c430") + picked + ")" : UiText.Get("String.Code.MainWindow.Pending.a65161f6a2");
                // 统计条：共 / 可续传 / 已勾选
                // 🚨 2026-11-03：不可续传的数量也点出来，用户一眼知道「有几条需要处理」。
                int total = wrappers.Count;
                int okCnt = wrappers.Count(w => w.CanResume);
                int badCnt = total - okCnt;
                statText.Text = badCnt > 0
                    ? string.Format(UiText.Get("String.Code.MainWindow.Pending.aeee6ec3be"),
                        total, okCnt, badCnt, picked)
                    : string.Format(UiText.Get("String.Code.MainWindow.Pending.e89237fc6f"),
                        total, okCnt, picked);
            };
            foreach (var w in wrappers)
            {
                w.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(PendingRow.IsChecked)) syncResumeBtn();
                };
            }
            syncResumeBtn();

            bool doResume = false;
            bool doDiscard = false;

            selAll.Click += (s, e) =>
            {
                foreach (var w in wrappers)
                    if (w.CanResume) w.IsChecked = true;
            };
            resumeBtn.Click += (s, e) => { doResume = true; dlg.DialogResult = true; };
            discardBtn.Click += (s, e) => { doDiscard = true; dlg.DialogResult = true; };
            closeBtn.Click += (s, e) => { dlg.DialogResult = false; };

            // 默认**一个都不勾**（原来是"全部设 false"，效果一样，但写在这里容易被
            // 误读成"有默认勾选"）。勾选完全交给用户，按钮状态跟着走。
            syncResumeBtn();

            dlg.ShowDialog();

            // 弹窗关掉后立刻刷新「未完成」入口：用户选了续传/丢弃，计数要跟着变；
            // 点了「稍后再说」则入口继续留着，随时能再打开（见 OnOpenPendingEntry）。
            RefreshPendingEntry();

            if (doDiscard)
            {
                // 丢弃 = 清 pending + 清该任务的全部本地残留
                //（分片目录 / 续传元数据 / **未下完的目标文件**；网盘上的文件保留）。
                // 「丢弃这些任务的时候不会删除分片和对应的其他文件」。
                //  这里补两处：
                //   ① 原来只删分片目录与 .qmeta，**没删目标文件** —— 而共写模式的目标文件
                //      是预分配的满尺寸文件（可能是几百 MB 的空洞文件），留着最占地方；
                //   ② 原来 `TryDeletePath` 静默吞异常、`n++` 无条件自增，
                //      于是"删失败"和"删成功"在日志里长得一模一样 —— 用户报的正是
                //      "删没删不知道"。现在分开统计成功/失败，并把失败情况写进日志。
                int n = 0, failed = 0;
                long freed = 0;
                var roots = AllPartsRoots();
                foreach (var p in all)
                {
                    if (p == null) continue;
                    bool anyFail = false;
                    try
                    {
                        // 🚨 2026-10-28：先看有没有分片残留，再决定要不要动目标文件。
                        //   原来的写法是「删完分片 → 无条件 File.Delete(p.Dest)」，
                        //   而 p.Dest 未必是残件：目标文件可能早就下完了、只是这条记录
                        //   一直没被清（记录残留 / 上次强杀在收尾前）。
                        //   那条路径会把**用户已经下好的成品直接删掉，且不进回收站**。
                        //   现在：只有存在分片残留（.qparts 目录 / .qmeta / .geziresume 之类）
                        //   才认定 dest 是半成品、可以删；没有任何残留就只清记录，文件留着。
                        bool hasParts = false;
                        var partials = new List<string>();
                        foreach (string path in PartsPaths.EnumeratePartialPaths(p.Dest, roots))
                        {
                            if (!Directory.Exists(path) && !File.Exists(path)) continue;
                            hasParts = true;
                            partials.Add(path);
                        }

                        foreach (string path in partials)
                        {
                            freed += PathSizeSafe(path);
                            TryDeletePath(path);
                            if (Directory.Exists(path) || File.Exists(path)) anyFail = true;
                        }

                        // 目标文件本身（仅当确认为半成品时才删）
                        if (!string.IsNullOrEmpty(p.Dest) && File.Exists(p.Dest))
                        {
                            if (hasParts)
                            {
                                freed += PathSizeSafe(p.Dest);
                                try { File.Delete(p.Dest); } catch { /* 删除失败由紧随其后的 File.Exists 复核计入 anyFail，最终汇总提示用户哪些没删掉，这里不重复处理。 */ }
                                if (File.Exists(p.Dest)) anyFail = true;
                            }
                            else
                            {
                                LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.c44323a083")
                                    + p.Dest);
                            }
                        }
                    }
                    catch { anyFail = true; }

                    if (anyFail) failed++;
                    else n++;
                }
                HistoryStore.ClearPending();
                _pendingSig = null;
                _pendingLightSig = -1;   // 同时作废轻量指纹，否则下次 SyncPending 会误判「没变化」
                Log(failed == 0
                    ? string.Format(UiText.Get("String.Code.MainWindow.Pending.78374e5f2f"),
                        n, Util.FormatSize(freed))
                    : string.Format(UiText.Get("String.Code.MainWindow.Pending.69f7ff8da1")
                        + UiText.Get("String.Code.MainWindow.Pending.8ae7a40aa7"),
                        n + failed, Util.FormatSize(freed), failed));
                // 🚨🚨 2026-11-04 修「点了丢弃，未完成图标还在」：
                //   本方法在**开头**（dlg.ShowDialog() 之后）就调过一次 RefreshPendingEntry()，
                //   那一次读到的是**还没清空**的记录 → 入口照常显示；
                //   而这里 ClearPending() 清完记录后直接 return，**再没人刷新** →
                //   图标一直挂到下一次 SyncPending（新建任务 / 重启）才消失。
                //   用户实测：日志明明写着「已丢弃 3 个未完成任务」，右上角还挂着「未完成 3」。
                //   ⇒ 清空记录之后必须**立刻再刷一次**。
                //   ⚠️ 启动时的续传弹窗走的也是本方法，所以这一处修好，两处都好了。
                RefreshPendingEntry();
                return;
            }

            if (!doResume)
            {
                // 2026-11-04（用户明确要求）：用户选了「稍后再说」/右上角 × ——
                //   语义是「这次先不续」，**记录保留、入口也保留**，
                //   随时能点右上角「未完成」回来继续。
                // ⚠️ 11-03 那版会在这里把入口静音藏掉，导致用户再也找不到续传入口，
                //   已整体废弃（见 Settings.PendingReminderMuted 的注释）。
                Log(UiText.Get("String.Code.MainWindow.Pending.b30d28c5d4"));
                RefreshPendingEntry();
                return;
            }

            var chosen = wrappers.Where(w => w.IsChecked && w.CanResume)
                                 .Select(w => w.Task).ToList();
            if (chosen.Count == 0)
            {
                Log(UiText.Get("String.Code.MainWindow.Pending.212f3c577f"));
                return;
            }

            if (chosen.Count > ConfirmThreshold)
            {
                var ans = AppDialog.Show(this,
                    string.Format(UiText.Get("String.Code.MainWindow.Pending.42e324c8d4"),
                        chosen.Count),
                    UiText.Get("String.Code.MainWindow.Pending.e75e6de7ca"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (ans != MessageBoxResult.Yes)
                {
                    Log(UiText.Get("String.Code.MainWindow.Pending.b4918ef6a7"));
                    return;
                }
            }

            Log(string.Format(UiText.Get("String.Code.MainWindow.Pending.84cd8044d1"), chosen.Count));
            Tabs.SelectedIndex = 1;
            _ = ResumePendingBatchAsync(chosen);
        }


        /// <summary>
        /// 刷新任务页右上角的「未完成 N」入口。
        /// <para>
        /// 用户反馈：「我点了『稍后再说』之后，怎么再续传？」
        /// 原来这个弹窗**只在启动时弹一次**，关掉就没有任何入口，
        /// 除非重启软件否则再也看不到那些没下完的任务。现在常驻一个入口，
        /// 有未完成任务时才显示，点它重新打开续传界面。
        /// </para>
        /// </summary>
        private void RefreshPendingEntry()
        {
            if (PendingEntryBtn == null)
                return;
            // SyncPending 也可能从后台线程进来，UI 更新统一回主线程。
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(RefreshPendingEntry));
                return;
            }

            int count = 0;
            try
            {
                var all = HistoryStore.GetPending();
                if (all != null) count = all.Count;
            }
            catch { count = 0; }

            // 🚨🚨 2026-11-04（用户第二次报同一问题后彻底改正）：
            //   11-03 我为了修「点了稍后再说图标还挂着」，加了「静音」把入口整个藏掉；
            //   11-04 又加指纹比对想让它「有新任务才恢复」—— 结果记录没变就永远不显示，
            //   用户再也回不到续传界面（原话：「点击稍后再说，任务界面右边没有显示未完成」）。
            //   ⇒ 正确语义：**「稍后再说」只是这次先不续，入口必须留着**，随时能点回去。
            //   静音机制整体废弃，这里恢复成「有条数就显示」。
            if (count <= 0)
            {
                PendingEntryBtn.Visibility = Visibility.Collapsed;
                // 红点角标一起收起 —— 没任务时不该还挂着一个红点。
                if (PendingBadge != null) PendingBadge.Visibility = Visibility.Collapsed;
                return;
            }

            // 2026-11-01：文案固定「未完成」，数量进右上角红点角标（更醒目、更紧凑）。
            // PendingEntryText 保留（XAML 里已改成固定文字），这里不再拼数字。
            PendingEntryBtn.Visibility = Visibility.Visible;

            if (PendingBadge != null)
            {
                PendingBadge.Visibility = Visibility.Visible;
                if (PendingBadgeText != null)
                    PendingBadgeText.Text = count > 99 ? "99+" : count.ToString();
            }
        }

        /// <summary>点「未完成 N」重新打开续传界面（与启动时那个弹窗是同一个）。</summary>
        private void OnOpenPendingEntry(object sender, RoutedEventArgs e)
        {
            ShowPendingOnStartup();
        }


        /// <summary>
        /// 续传列表的行模板：**真正的复选框** + 文件名（+ 大小 / 不可续传的说明）。
        /// <para></para>
        /// <para>
        /// 原来用 <c>DisplayMemberPath = "Display"</c>，只能在文字里拼一个 "✓" 冒充勾选态，
        /// 用户明确反馈「文件前面有个对勾太误导人了，让人以为已经自动勾选了」。
        /// 换成 ItemTemplate 才能放真的 CheckBox，并把勾选态双向绑回 PendingRow.IsChecked
        /// （「继续下载」按钮的可用性就是靠它驱动的）。
        /// </para>
        /// </summary>
        private DataTemplate BuildPendingRowTemplate()
        {
            // 2026-11-01 重做续传界面（用户：「非常丑，请彻底重做」）。
            // 原来整行只有一个 CheckBox，Content 绑 Display（文件名+大小拼成一根字符串），
            // 结果是：原生方框 + 一根同样大小的灰字，没有层级、没有进度、没有状态。
            // 现在拆成三段：自绘圆角复选框 | 文件名(主) + 大小(次) | 状态标记。

            var root = new FrameworkElementFactory(typeof(Grid));
            root.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1));

            // 2026-12-06（重构）：横向 StackPanel → DockPanel。
            // 原来文件名与大小上下两行叠在 44px 的行里，一半高度是空的；
            // 现在文件名一行、大小右对齐 —— 「名字 ……… 258.32 MB」，
            // 与下载列表、文件列表的扫读方式一致。
            root = new FrameworkElementFactory(typeof(DockPanel));
            root.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 2));

            // ① 复选框（自绘圆角方框 + 主色勾）
            var cb = new FrameworkElementFactory(typeof(CheckBox));
            var st = TryFindResource("PendingCheckBox") as Style;
            if (st != null) cb.SetValue(FrameworkElement.StyleProperty, st);
            else
            {
                var fallback = TryFindResource("AppCheckBox") as Style;
                if (fallback != null) cb.SetValue(FrameworkElement.StyleProperty, fallback);
            }
            cb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cb.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
            cb.SetBinding(UIElement.IsEnabledProperty,
                new Binding("CanResume") { Mode = BindingMode.OneWay });
            cb.SetBinding(ToggleButton.IsCheckedProperty,
                new Binding("IsChecked")
                {
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
                });
            cb.SetValue(DockPanel.DockProperty, Dock.Left);
            root.AppendChild(cb);

            // ② 文件大小（右侧，二年级信息）
            var sizeTb = new FrameworkElementFactory(typeof(TextBlock));
            sizeTb.SetValue(TextBlock.FontSizeProperty, 11.5);
            sizeTb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            sizeTb.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
            sizeTb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
            sizeTb.SetBinding(TextBlock.TextProperty, new Binding("SizeText"));
            sizeTb.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");

            sizeTb.SetValue(DockPanel.DockProperty, Dock.Right);
            root.AppendChild(sizeTb);

            // ③ 状态徽章（不可续传时才显示文字）
            var badge = new FrameworkElementFactory(typeof(TextBlock));
            badge.SetValue(TextBlock.FontSizeProperty, 11.0);
            badge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            badge.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
            badge.SetBinding(TextBlock.TextProperty, new Binding("BadgeText"));
            badge.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            badge.SetValue(DockPanel.DockProperty, Dock.Right);
            root.AppendChild(badge);

            // ④ 文件名（填充剩余空间，超长省略）
            var nameTb = new FrameworkElementFactory(typeof(TextBlock));
            nameTb.SetValue(TextBlock.FontSizeProperty, 13.0);
            nameTb.SetValue(TextBlock.FontWeightProperty, FontWeights.Medium);
            nameTb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            nameTb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
            nameTb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            nameTb.SetBinding(TextBlock.TextProperty, new Binding("FileName"));
            nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            root.AppendChild(nameTb);

            // 整行挂 ToolTip：完整原因 + 下一步（行内放不下长文案）
            root.SetBinding(FrameworkElement.ToolTipProperty, new Binding("TipText"));

            return new DataTemplate { VisualTree = root };
        }


        /// <summary>
        /// 批量续传：为每个任务重新取链并入队下载。
        /// <para>取链按 <see cref="PendingTask.FromShare"/> 分流，复用与首次下载相同的接口。
        /// 任一任务取链失败不影响其他任务（逐条 try/catch 并记日志）。</para>
        /// </summary>
        /// <summary>
        /// 等「启动时那次自动登录」跑完再弹续传框。
        /// <para>
        /// 🚨🚨 2026-11-01 修「重启后续传不动、账号一直显示未登录」：
        /// 续传框是模态的（<c>ShowDialog</c>），一弹出就接管消息泵；而自动登录的
        /// 续体排在普通优先级上，模态框不关就一直排队 → <c>_panAccount.Client</c> 始终是 null。
        /// 于是界面显示「未登录」、续传拿不到登录态、点「继续下载」毫无反应。
        /// 用户关掉软件重开时不再弹续传框，登录得以跑完，所以「重开一次反而显示已登录」。
        /// </para>
        /// <para>
        /// 现在两者改成**先后关系**：先等登录（无论成败），再弹框。
        /// 登录本身有超时兜底；万一异常卡住，这里也最多等
        /// <see cref="StartupLoginWaitMs"/> 就放行，绝不让续传框永远不弹。
        /// </para>
        /// </summary>
        private async Task WaitStartupLoginBeforePendingAsync()
        {
            var t = _panAccount.StartupLoginTask;
            if (t == null || t.IsCompleted)
                return;

            LogDetail(UiText.Get("String.Code.MainWindow.Pending.985e5feebb"));
            try
            {
                // Task.WhenAny 而不是 await t：给一个硬上限，避免登录卡死时永远不弹框。
                // 用 ConfigureAwait(true)（默认）保证回到 UI 线程 —— 下面要弹模态框。
                var done = await Task.WhenAny(t, Task.Delay(StartupLoginWaitMs))
                                     .ConfigureAwait(true);
                if (ReferenceEquals(done, t))
                {
                    // 让登录里的异常不往上冒（登录自己已经记过日志了）。
                    try { await t.ConfigureAwait(true); } catch { }
                }
                else
                {
                    LogDetail(UiText.Get("String.Code.MainWindow.Pending.6783809b94") + (StartupLoginWaitMs / 1000)
                        + UiText.Get("String.Code.MainWindow.Pending.a7ccde5692"));
                }
            }
            catch
            {
                // 登录任务自身的异常已在上面 await t 处单独吞掉；Task.Delay 无取消令牌不会抛，这里失败也不阻止调用方继续弹续传框。
            }
        }


        /// <summary>弹续传框前最多等登录多久（毫秒）。</summary>
        private const int StartupLoginWaitMs = 20000;


        /// <summary>
        /// 续传前确保拿到一个可用的客户端。
        /// <para>启动时的自动登录是异步的，而续传框弹得很早
        /// （Idle 优先级），用户可能先点了「继续下载」。此时全局客户端还没赋值，
        /// 旧代码会直接放弃续传 —— 用户只觉得"点了没反应"。</para>
        /// <para>顺序：① 已有客户端直接用；② 等启动时那次自动登录（最多 15 秒）；
        /// ③ 还不行就用保存的 Cookie 现建一个（取直链只需要 Cookie，
        /// 昵称/头像的校验可以后补）；④ 都没有才返回 null。</para>
        /// </summary>
        private async Task<QuarkClient> EnsureClientForResumeAsync()
        {
            // 分享用的是独立客户端（_share.Client）：当前账号不是夸克时 _panAccount.Client 可能是 null
            // 或者是 UC 的客户端，拿它去刷夸克分享的 stoken 会失败。
            if (_share.Client != null) return _share.Client;
            if (_panAccount.Client != null) return _panAccount.Client;

            LogDetail(UiText.Get("String.Code.MainWindow.Pending.f9c0f26c83"));
            var t = _panAccount.StartupLoginTask;
            if (t != null && !t.IsCompleted)
            {
                // 🚨 2026-11-01：原来这里是 WhenAny(t, Delay(15000)) —— 15 秒一到
                //   就**当作登录失败**往下走。可登录慢的时候（夸克要走 WAF 兜底、
                //   阿里/迅雷要换令牌）经常超过 15 秒，于是续传用半成品状态开跑，
                //   用户看到的就是「一直在等、就是不动」。现在等到真正结束为止
                //   （登录自身有超时兜底，不会无限挂）。
                try { await t.ConfigureAwait(true); } catch { }
            }
            if (_panAccount.Client != null)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.5d37f54de2"));
                return _panAccount.Client;
            }

            // 兜底前先看一眼四家实例缓存：里面可能是 keepalive 过的**活**实例，
            // 比配置快照新得多（__puus 约 3 小时轮换，快照早晚过期 → 403）。
            var cachedLive = TryGetLiveQuarkClient(_panAccount.ActiveKind);
            if (cachedLive != null)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.f6120701d1"));
                return cachedLive;
            }

            // 🚨 2026-11-02：兜底也走**探活版**，别直接拿配置快照。
            //   快照里的 __puus 可能已过期（约 3 小时轮换），
            //   直接用会签出无效直链 → CDN 403。
            if (OwnIsQuarkLike)
            {
                var fresh = await EnsureLiveQuarkClientAsync(_panAccount.ActiveKind, CancellationToken.None)
                    .ConfigureAwait(true);
                if (fresh != null)
                {
                    LogDetail(UiText.Get("String.Code.MainWindow.Pending.f6809af5de"));
                    return fresh;
                }
            }

            // 兜底：保存的 Cookie 足够取直链了（账号校验只影响昵称/头像的显示）。
            // ⚠️ 只在**当前账号是夸克系**时才用夸克 Cookie 建客户端；
            //    登录着阿里/迅雷时 _settings.Cookie 可能是空的或别的账号的，
            //    硬拿它建夸克客户端只会制造一个必然失败的请求。
            if (!string.IsNullOrEmpty(_settings.Cookie) && OwnIsQuarkLike)
            {
                try
                {
                    LogDetail(UiText.Get("String.Code.MainWindow.Pending.2690958739"));
                    return new QuarkClient(_settings.Cookie, _panAccount.ActiveKind);
                }
                catch (Exception ex)
                {
                    LogDetail(UiText.Get("String.Code.MainWindow.Pending.eccbd04046") + ex.Message);
                }
            }
            return null;
        }


        /// <summary>
        /// 用**设置里保存的**夸克/UC 登录态现建一个客户端（续传兜底用）。
        /// <para>
        /// 为什么需要它：续传的那条任务属于「哪个网盘」由记录里的 <c>PanKindValue</c>
        /// 决定，而当前登录的账号可能是另一家。原来的代码只看全局 <c>_panAccount.Client</c>，
        /// 一旦当前登录的是阿里/迅雷，夸克分享的续传就会被判成"没登录"直接跳过 ——
        /// 用户看到的正是「明明账号都在，就是不动」。
        /// </para>
        /// <para>返回 null 表示设置里也没有可用的登录态（那就真的需要用户去登录）。</para>
        /// </summary>
        /// <summary>
        /// 按**指定网盘**建一个夸克系客户端（续传用）。
        /// <para>
        /// 与 <see cref="TryBuildQuarkClientFromSettings"/> 的区别：那个优先当前账号，
        /// 这个**只认传入的网盘** —— 续传任务属于哪家就必须用哪家的 Cookie，
        /// 拿错客户端请求会 401/403（症状和"取链失败"一模一样，极难分辨）。
        /// </para>
        /// </summary>
        private QuarkClient TryBuildQuarkClientFor(PanKind kind)
        {
            // 🚨🚨 2026-11-02 修「UC 续传必 403」的核心：
            //   优先返回**活客户端**（全局 _panAccount.Client / 四家实例缓存），
            //   它们的 Cookie 是 keepalive 自动轮换过的；
            //   只有当哪都找不到时才退而从配置快照新建一个。
            //
            //   ⚠️ 调用方拿到的可能是**借来的**活实例，绝不能 Dispose
            //      （见 IsBorrowedQuarkClient）。
            var live = TryGetLiveQuarkClient(kind);
            if (live != null) return live;

            try
            {
                if (kind == PanKind.Uc && !string.IsNullOrEmpty(_settings.UcCookie))
                    return new QuarkClient(_settings.UcCookie, PanKind.Uc);
                if (kind == PanKind.Quark && !string.IsNullOrEmpty(_settings.Cookie))
                    return new QuarkClient(_settings.Cookie, PanKind.Quark);
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.9116036586") + kind + "): " + ex.Message);
            }
            return null;
        }


        /// <summary>
        /// 取「这一家网盘的**活**夸克系客户端」—— 全局的或四家实例缓存里的。
        /// <para>
        /// 🚨 为什么必须要它：手动下载能成、续传却 403，根因就是**用了哪个客户端**。
        /// 手动下载走全局 <c>_panAccount.Client</c>（跑过 KeepAlive、<c>__puus</c> 被自动轮换，令牌始终新鲜）；
        /// 续传原来从 <c>_settings.UcCookie</c> 现建 —— 那是**配置文件里的快照**，
        /// 而 UC/夸克的 <c>__puus</c> 约 3 小时轮换一次，快照早晚过期 → 服务端签的直链无效 → CDN 403。
        /// </para>
        /// <para>
        /// ⚠️ 返回的是**借来的**实例，调用方**绝不能 Dispose**（见 <see cref="IsBorrowedQuarkClient"/>）。
        /// </para>
        /// </summary>
        private QuarkClient TryGetLiveQuarkClient(PanKind kind)
        {
            if (kind != PanKind.Quark && kind != PanKind.Uc) return null;
            try
            {
                if (_panAccount.Client != null && _panAccount.Client.Kind == kind) return _panAccount.Client;
                if (_share.Client != null && _share.Client.Kind == kind) return _share.Client;
                QuarkClient cached;
                if (_panAccount.QuarkCache.TryGetValue(kind, out cached) && cached != null)
                    return cached;
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.ef2d250f68") + kind + "): " + ex.Message);
            }
            return null;
        }


        /// <summary>
        /// 续传前确保「这一家」有一个**能用的活客户端**；没有就现场建一个并塞进缓存。
        /// <para>
        /// 🚨🚨🚨 2026-11-02 修「UC 续传必 403」的**真正收口点**。
        /// </para>
        /// <para>
        /// 上一轮我只加了 TryGetLiveQuarkClient「去找活客户端」，
        /// 但用户机器上启动时自动登录的是**夸克**（日志：正在自动登录（夸克网盘）→ 登录成功: 雨过晴），
        /// 于是 _panAccount.Client.Kind == Quark、缓存里也没有 UC 实例 → 找不到 →
        /// 又退回 new QuarkClient(_settings.UcCookie, Uc) 这个**配置快照**，
        /// 而快照里的 __puus 早过期了 → CDN 403 照旧。
        /// **「找得到就用」不等于「没有就建一个能用的」**，这是上一轮没想透的地方。
        /// </para>
        /// <para>
        /// 现在的做法：按 kind 从设置里取**该家自己的** Cookie 建客户端，
        /// 先 ValidateAsync 探活（它会走 RefreshPuusAsync 把 __puus 换成新的），
        /// 建好后放进 _panAccount.QuarkCache 供后续复用。探活失败也照样返回 ——
        /// 取直链只需要 Cookie，校验失败不代表取链一定失败，不能因为探活失败就整条放弃。
        /// </para>
        /// </summary>
        /// <summary>
        /// 任务属于**另一个账号**时，用该账号档案里的 Cookie 建一个临时客户端。
        /// <para>
        /// 🚨 2026-12-04（T67）：返回 null 表示「同账号 / 算不出指纹 / 找不到档案」，
        /// 调用方走原来的活客户端路径，行为与改前完全一致 ——
        /// 也就是这条路径只在「确实是另一个账号且档案还在」时才生效，零副作用。
        /// </para>
        /// <para>
        /// 临时实例由调用方负责 Dispose；现有逻辑用 IsBorrowedQuarkClient 判断
        /// 「借来的活实例」不 Dispose，临时实例会被正确释放。
        /// </para>
        /// </summary>
        private QuarkClient TryBuildClientForAccount(PanKind kind, string accountTag)
        {
            if (string.IsNullOrEmpty(accountTag)) return null;
            if (kind != PanKind.Quark && kind != PanKind.Uc) return null;

            string now = ComputeAccountTag((int)kind);
            if (string.IsNullOrEmpty(now)) return null;
            if (string.Equals(now, accountTag, StringComparison.Ordinal)) return null;
            if (!GeZi.Core.Support.AccountIdentity.Comparable(now, accountTag)) return null;

            string cookie = TryCookieFromAccountStore(kind, accountTag);
            if (string.IsNullOrEmpty(cookie)) return null;

            try
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.fb4c12301a") + PanUrlParser.DisplayNameOf(kind)
                    + UiText.Get("String.Code.MainWindow.Pending.8ba2862a62"));
                return new QuarkClient(cookie, kind);
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.0909d15998") + ex.Message);
                return null;
            }
        }

        private async Task<QuarkClient> EnsureLiveQuarkClientAsync(PanKind kind, CancellationToken ct)
        {
            var live = TryGetLiveQuarkClient(kind);
            if (live != null) return live;

            string cookie = kind == PanKind.Uc ? _settings.UcCookie : _settings.Cookie;
            if (string.IsNullOrWhiteSpace(cookie))
                return null;

            QuarkClient made = null;
            try
            {
                made = new QuarkClient(cookie, kind);
                // 探活：ValidateAsync 内部会在 401/412 时先 RefreshPuusAsync，
                // 这一趟正好把快照里过期的 __puus 换成服务端新签发的。
                try
                {
                    var r = await made.ValidateAsync().ConfigureAwait(false);
                    LogDetail(UiText.Get("String.Code.MainWindow.Pending.87f3579012") + PanUrlParser.DisplayNameOf(kind)
                        + "：" + (r.Item1 ? UiText.Get("String.Code.MainWindow.Pending.94eb44b3ba") : UiText.Get("String.Code.MainWindow.Pending.509637953d")));
                }
                catch (Exception ex)
                {
                    LogDetail(UiText.Get("String.Code.MainWindow.Pending.87f3579012") + PanUrlParser.DisplayNameOf(kind)
                        + UiText.Get("String.Code.MainWindow.Pending.1b677190d2") + ex.Message);
                }
                // 放进缓存，同一批续传里的其它任务直接复用，不必每条都新建。
                if (!_panAccount.QuarkCache.ContainsKey(kind))
                    _panAccount.QuarkCache[kind] = made;
                return made;
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.9116036586") + kind + "): " + ex.Message);
                if (made != null) { try { made.Dispose(); } catch { /* 建客户端中途失败时释放已建好的临时实例；Dispose 失败不影响返回 null，调用方会提示需要登录。 */ } }
                return null;
            }
        }




        /// <summary>
        /// 这个夸克系客户端是不是「借来的」（全局/缓存里的活实例）。
        /// <para>借来的**不许 Dispose** —— 那会把整个会话弄死，用户得重新登录。</para>
        /// </summary>
        private bool IsBorrowedQuarkClient(QuarkClient c)
        {
            if (c == null) return false;
            if (ReferenceEquals(c, _panAccount.Client)) return true;
            if (ReferenceEquals(c, _share.Client)) return true;
            foreach (var kv in _panAccount.QuarkCache)
                if (ReferenceEquals(kv.Value, c)) return true;
            return false;
        }


        private QuarkClient TryBuildQuarkClientFromSettings()
        {
            try
            {
                // 优先当前账号那家（夸克/UC 各存各的 Cookie，不能混用）。
                if (_panAccount.ActiveKind == PanKind.Uc && !string.IsNullOrEmpty(_settings.UcCookie))
                    return new QuarkClient(_settings.UcCookie, PanKind.Uc);
                if (!string.IsNullOrEmpty(_settings.Cookie))
                    return new QuarkClient(_settings.Cookie, PanKind.Quark);
                if (!string.IsNullOrEmpty(_settings.UcCookie))
                    return new QuarkClient(_settings.UcCookie, PanKind.Uc);
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.036402c79f") + ex.Message);
            }
            return null;
        }


        /// <summary>
        /// 从 <see cref="PendingInfo"/> 推导出「来源类型」（写进续传记录用）。
        /// <para>
        /// 判据与 <c>PendingTask.ResolveSource()</c> 保持一致 —— 一个写、一个读，
        /// 两边必须用同一套规则，否则新旧记录会互相打架。
        /// </para>
        /// </summary>
        private static PendingSource ResolvePendingSource(PendingInfo pi)
        {
            if (pi == null)
                return PendingSource.OwnDrive;

            return PendingSourceRules.From(pi.FromShare, pi.PanKind, pi.SavedFid);
        }


        // 2026-11-04：PendingSignature 已随「静音机制」一起删除。
        //   它唯一的用途是给 PendingMutedSignature 算指纹，
        //   静音废弃后没有调用方（留着会是未使用的私有方法）。


        private async Task ResumePendingBatchAsync(List<PendingTask> tasks)
        {
            // 2026-12-05：整批用同一版策略（入口取一次）。续传要在后台跑几十秒，
            // 中途用户改设置时不能出现「这条按新值、下一条按旧值」。
            DownloadPolicy policy = UiPolicy;
            // 「弹出续传窗口时我点继续下载，但左下角的账号卡
            //  还没显示登录，这时会怎么样？」
            // 查证：续传框是在 Idle 优先级弹的，而自动登录（ValidateAsync + 走 OpenSSL 桥
            // 取昵称/头像）是**异步**的，很可能还没跑完 —— 此时客户端字段仍是 null，
            // 原来的代码会**直接 return**，只在任务页留一行日志，
            // 用户看到的就是"点了没反应"，而且完全不知道为什么。
            // → 现在：① 先等一会儿自动登录；② 还不行就用保存的 Cookie 现建一个
            //   **局部**客户端（取直链只需要 Cookie，账号昵称/头像的校验可以后补）；
            //   ③ 确实没有登录态才明确弹框告知（而不是静默放弃）。
            // 注意用的是**局部** client：自动登录完成时会换掉全局客户端，
            // 若直接用字段，换的那一刻可能在途请求会被 Dispose 掉。
            var clients = new ResumeClientRef(await EnsureClientForResumeAsync());
            // ⚠️ 判据是「任意一家登录了」而不是「夸克客户端拿到了」：
            //    阿里/迅雷账号下 _panAccount.Client 恒为 null（走 _panAccount.OwnProvider），
            //    用 clients.Value == null 判会让这两家的续传永远进不来。
            //
            // 🚨🚨 2026-11-04 补充说明（UC 续传 403 的现场）：
            //   这里拿到的 clients.Value 只是「**当前登录账号**的客户端」，**不是**「这条任务所属网盘的」。
            //   实测日志：22:57:47 在 UC 网盘下正常新建下载成功；
            //   22:57:57 自动登录切成迅雷 → 22:58:02 点续传时
            //   EnsureClientForResumeAsync() 返回的是**迅雷**路径（_panAccount.Client 为 null），
            //   而这条任务的 PanKindValue = 1（UC）。
            //   真正的取链在下面 `else` 分支里会按 kind 重新调 EnsureLiveQuarkClientAsync，
            //   所以 clients.Value 拿错不会直接导致失败 —— 但 `PendingDownloadCookie(kind, clients.Value)`
            //   会用到它，必须保证传进去的是**同 kind** 的实例（见该方法的实现）。
            if (clients.Value == null && !IsLoggedInAny)
            {
                NoticeNeedLogin(UiText.Get("String.Code.MainWindow.Pending.62f521dded"));
                return;
            }

            SetBusy(true);
            var jobs = new List<DownloadJob>();
            // 🚨 2026-10-28：取链失败/超时/未登录这几种情况原来都是裸 `continue`，
            //   只在日志里留一行就悄悄跳过。后果是用户点了「继续下载」，
            //   界面上少了几条，却完全不知道少了什么、为什么少。
            //   更要命的是旧版 SyncPending 会把"不在 _tasks 里的"记录整体清空，
            //   这几条被跳过 = 记录被删 = 未完成任务永久消失（分片还留在盘上变孤儿）。
            //   现在：跳过一律记账，最后统一汇总告知；记录本身保留（见 SyncPending 的合并逻辑）。
            var skipped = new List<SkippedResume>();
            // 🚨🚨 2026-11-02 修「阿里云盘续传 2 个任务永远失败」：
            //   这些记录创建于 2026-11-02 之前的版本，当时解析阿里/迅雷分享
            //   **没有把 share_id 写进待续传记录**（只存在内存里），
            //   于是重启后必然取链失败，日志是一句没头没尾的「续传失败」。
            //   分享 ID 与任务一一绑定，**不可能凭空猜出来**（猜错会去请求别人的分享，
            //   反而把「缺 ID」变成「ID 错误」，更难排查）。
            //   ⇒ 单独记账，最后用一句**用户能看懂的话**告诉他下一步做什么。
            var needReparse = new List<string>();
            // 续传也必须走同一套“按大小分总预算”的分配，不能每个任务直接开满
            // _settings.Threads（3 个 256 路就是 768 条连接，绕过 512 总预算）。
            // 这只是**预估**：按"全部待续传任务"分配，但取链阶段会有一部分失败被跳过
            // （阿里/迅雷缺分享 ID、分享失效等），那些失败的条目不该继续占预算。
            // 取链结束后会用**实际成功的那批**重新分配一次（见下方 jobs.Count 分支）。
            var alloc = AllocateThreadsByPan(
                tasks.Select(p => p.Size).ToList(),
                tasks.Select(p => (PanKind)p.PanKindValue).ToList());
            int allocIdx = 0;

            // 2026-11-02：取链时会拿到真实大小（DownloadLink.Size），记在这里，
            // 取链结束后用它**重新分配线程** —— 否则 Size=0 的记录永远只有 4 路。
            var knownSizes = new Dictionary<PendingTask, long>();
            try
            {
                foreach (var p in tasks)
                {
                    int myAlloc = allocIdx < alloc.Length ? alloc[allocIdx] : ThreadsFor((PanKind)p.PanKindValue);
                    allocIdx++;
                    // 这条任务这次取链失败时的**真实**原因（别再把一切都写成"需要登录"）。
                    string failWhy = null;
                    bool failLogin = false;
                    // 账号疑似不同（只作提示用，见 CheckAccountMismatch）。
                    // 单独存：取链失败的真实原因更重要，不能被这句话覆盖掉。
                    string accHint = null;
                    try
                    {
                        // 🚨🚨 2026-11-14 先校验账号：换账号续传会拿错凭证取链
                        //   （取不到 / 取到别的账号里的同名文件）。老任务没有 AccountTag，放行。
                        string accMismatch = CheckAccountMismatch(p);
                        if (!string.IsNullOrEmpty(accMismatch))
                        {
                            // 2026-11-22：这里原来直接 continue —— 指纹对不上就不续传了。
                            //   可指纹（阿里/迅雷用的是设备号）不是账号身份：同一个账号换
                            //   个登录方式设备号就变一次，于是「明明登着」却永远续不上，
                            //   用户只看到一句"用另一个账号下的"。现在只记不拦：照常取链，
                            //   真换了账号时取链必然失败，那时再拿这句话归因才准确。
                            Log("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.f29d68f2fe") + accMismatch);
                            accHint = accMismatch;
                        }
                        // 🚨 2026-10-26：取链**必须有超时**。
                        //   原来这里传的是 default(CancellationToken)，而 QuarkSession 的 HttpClient
                        //   是 Timeout.InfiniteTimeSpan —— 网络半死时这个 await 永远不返回，
                        //   SetBusy(true) 就一直挂着：解析/下载/刷新 6 个按钮全变灰、零提示，
                        //   用户看到的就是「点了继续下载什么也没发生」。
                        //   45 秒对正常取链绰绰有余（实测 <2s），超时只当这一条失败、继续下一条。
                        using (var linkCts = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                        {
                        PanKind kind = (PanKind)p.PanKindValue;
                        // 四路取链整体在 FetchResumeUrlAsync 里（Step 4b）；这里只处理三种结局。
                        var fet = await FetchResumeUrlAsync(p, clients, knownSizes, linkCts.Token);
                        if (fet.Skip != null)
                        {
                            skipped.Add(fet.Skip);
                            continue;
                        }
                        if (fet.NeedsReparse)
                        {
                            needReparse.Add(fet.Name ?? "?");
                            continue;
                        }
                        string url = fet.Url;
                        failWhy = fet.FailWhy;
                        failLogin = fet.FailLogin;

                        // 快照兜底 + 建 job 全在 BuildResumeJob 里（同步、无 await，线程落点不变）。
                        // 返回 null 的唯一语义：直链和存量快照都为空 —— 这时才算这条失败。
                        DownloadJob job = BuildResumeJob(p, url, myAlloc, policy, clients.Value, kind, knownSizes);
                        if (job == null)
                        {
                            Log("[" + p.Name + UiText.Get("String.Code.MainWindow.Pending.2e3c3b00b9"));
                            skipped.Add(new SkippedResume
                            {
                                Name = p.Name ?? "?",
                                Reason = ResumeBatchRules.SkipReasonForFetchFailure(failWhy, accHint),
                                NeedLogin = failLogin,
                            });
                            continue;
                        }
                        jobs.Add(job);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        Log("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.b1f34b2ddb")
                            + UiText.Get("String.Code.MainWindow.Pending.64274637da"));
                        skipped.Add(new SkippedResume
                        {
                            Name = p.Name ?? "?",
                            Reason = UiText.Get("String.Code.MainWindow.Pending.ee25b47ce6"),
                        });
                    }
                    catch (Exception ex)
                    {
                        Log("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.b448b49300") + ex.Message);
                        skipped.Add(new SkippedResume
                        {
                            Name = p.Name ?? "?",
                            Reason = ex.Message,
                        });
                    }
                }

                ReportResumeSkips(skipped, needReparse);
                if (jobs.Count == 0)
                {
                    ReportNothingResumed(skipped);
                    return;
                }
                ReallocateResumeThreads(jobs, knownSizes, tasks.Count);
                CommitResumedJobs(jobs, alloc);
            }
            finally
            {
                // 🚨🚨 2026-11-01 修复「续传后必须刷新界面才看到任务 / 等很久没速度 / 部分任务续传失败」。
                //   根因（startup-error.log 实锤，21:10 / 21:25 / 22:00 三次）：
                //     InvalidOperationException: 调用线程无法访问此对象，因为另一个线程拥有该对象。
                //       at Dispatcher.VerifyAccess()
                //       at MainWindow.SetBusy(Boolean busy)
                //       at MainWindow.<ResumePendingBatchAsync>...  ← 就是这里！
                //   上面大量 ConfigureAwait(false) 让这个 finally 跑在**线程池线程**上，
                //   而 SetBusy 直接改按钮 IsEnabled（UI 对象）→ 抛异常。
                //   异常从 `_ = ResumePendingBatchAsync(chosen)` 逸出成为 UnobservedTaskException，
                //   用户看到的就是：
                //     · 任务列表里已经有行，但状态停在「排队中」、速度 0（RunJobs 没跑到）；
                //     · 必须切页/刷新才看到（列表是后来才画的）；
                //     · 「部分任务续传失败」（有的批次在取链中途就断了）。
                //   ⇒ 所有 UI 操作必须显式回主线程。
                RunOnUi(() => SetBusy(false));
            }
        }

        /// <summary>
        /// 给一条续传任务建 DownloadJob。
        /// <para>
        /// 2026-12-05 从 ResumePendingBatchAsync 搬出来（拆分 Step 3）：这段是「快照兜底 → 建目录 →
        /// 30 多个字段 → 两个闭包」，纯同步、没有 await，搬出来不改变任何线程落点。
        /// </para>
        /// <para>
        /// 🚨 返回 null 的唯一语义：直链为空**且**存量快照也解不出来。失败文案与跳过记录由调用方负责 ——
        /// 它才知道 failWhy / accHint / 要不要 NeedLogin 提示。
        /// </para>
        /// </summary>
        private DownloadJob BuildResumeJob(PendingTask p, string url, int myAlloc,
            DownloadPolicy policy, QuarkClient client, PanKind kind,
            IDictionary<PendingTask, long> knownSizes)
        {
            string cachedUrl = null, cachedCookie = null, cachedRef = null,
                cachedUa = null, cachedOrigin = null;
            if (string.IsNullOrEmpty(url))
            {
                string cu, cc, cr, cua, co;
                if (GeZi.Core.Support.LinkSnapshot.TryUnpack(p.LinkSnapshot,
                        out cu, out cc, out cr, out cua, out co)
                    && !string.IsNullOrEmpty(cu))
                {
                    cachedUrl = cu;
                    cachedCookie = cc;
                    cachedRef = cr;
                    cachedUa = cua;
                    cachedOrigin = co;
                    url = cu;
                    Log("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.e32260914f")
                        + UiText.Get("String.Code.MainWindow.Pending.0770cc5dab"));
                }
            }

            if (string.IsNullOrEmpty(url))
                return null;

            string dest = p.Dest;
            try { Directory.CreateDirectory(Path.GetDirectoryName(dest)); } catch { /* 建目录失败不阻止任务入队：下载引擎启动时还会 Directory.CreateDirectory，真建不出会以任务失败显示原因，不会静默丢任务。 */ }

            var job = new DownloadJob
            {
                Name = p.Name ?? Path.GetFileName(dest),
                Url = url,
                // 链龄起点：续传取链后可能还要排队，同样交给引擎判断是否先换链。
                UrlIssuedUtc = DateTime.UtcNow,
                // T71：续传同样按链自身剩余有效期判断，别拿固定 TTL 冤枉长寿命的链。
                UrlExpiresUnix = LinkQuality.ExpiresUnix(url),
                Dest = dest,
                // 🚨 续传也必须按「这条任务来自哪家网盘」带全套下载头。
                //    原来这里一个头都没设 → 下载器全部回落到夸克默认值：
                //    阿里 OSS 400（签名绑 Referer）、迅雷 403、UC 403（Referer/UA 都要 UC 的）
                //    + UC 还必须走 OpenSSL 桥（否则 TLS 指纹被拒）。
                //    症状和「新建任务下不了」一模一样，用户重启后续传才发现。
                Cookie = cachedCookie ?? PendingDownloadCookie(kind, client),
                // 🚨 2026-11-22：续传任务同样要能跟着会话续期换 Cookie，
                //   否则长任务续传上去之后一样会卡在 401。
                //   账号指纹对不上时回调返回 null，引擎退回上面那份快照。
                CookieProvider = () => LiveCookieFor(kind, p.AccountTag),
                Referer = cachedRef ?? DownloadRefererFor(kind),
                UserAgent = cachedUa ?? DownloadUserAgentFor(kind),
                Origin = cachedOrigin ?? DownloadOriginFor(kind),
                UseOpenSsl = DownloadUseOpenSslFor(kind),
                UseH2 = GeZi.DownloadEngine.Models.H2Switch.Enabled,
                MaxParallelCount = ThreadsFor((PanKind)p.PanKindValue),
                SlowFloorBps = SlowFloorFor((PanKind)p.PanKindValue),
                // 全场总速上限（0 = 不限）：续传也要跟随设置，否则「限速」只对新任务生效。
                MaxTotalSpeedBytes = TotalSpeedCapBytes,
                // 2026-11-05：续传也补齐客户端头（与新建任务同一份档案）。
                PanKind = p.PanKindValue,
                ExtraHeaders = DownloadExtraHeadersFor((PanKind)p.PanKindValue),
                Threads = myAlloc,
                Md5 = p.Md5, Sha1 = p.Sha1, Sha256 = p.Sha256,
                // 2026-11-04：续传也必须带源文件指纹，且要用**刚取链拿到的真实大小**
                // （p.Size 可能是旧值或 0）。与新建任务用同一个方法拼，保证口径一致。
                SourceKey = BuildSourceKey(
                    knownSizes.ContainsKey(p) && knownSizes[p] > 0 ? knownSizes[p] : p.Size,
                    p.PanKindValue, p.Fid),
                PartsRoot = string.IsNullOrWhiteSpace(policy.PartsRoot) ? null : policy.PartsRoot,
                Pending = new PendingInfo
                {
                    PwdId = p.PwdId, Stoken = p.Stoken, Passcode = p.Passcode,
                    Fid = p.Fid, Token = p.Token, FromShare = p.FromShare,
                    RelDir = p.RelDir ?? "", Dest = dest, Size = p.Size,
                    Md5 = p.Md5, Sha1 = p.Sha1, Sha256 = p.Sha256,
                    // 自动重解析分享的上下文（stoken 过期自愈用）。
                    // 上面取链若触发过重解析，p.Stoken/p.Token 已是新值。
                    StartFid = p.StartFid, ShareRelDir = p.ShareRelDir,
                    // 保留来源网盘：否则续传一次就退化成"夸克任务"
                    PanKind = p.PanKindValue,
                    // 一并把账号指纹带进运行期任务：再次 SyncPending 时不会丢。
                    AccountTag = p.AccountTag,
                },
            };
            var captured = job;
            job.LinkRefresher = ct => RefreshLinkAsyncForPending(captured, ct);
            // 免转存任务续传取不到新链（stoken 过期）→ 失败文案要说"需重新解析分享"
            // 非夸克网盘有专门的 refresher（见 RefreshOtherPanLinkForPendingAsync），
            // 只要设置里有凭证就能自愈，所以不算"无法刷新"。
            job.ResumeCannotRefresh = p.FromShare && p.PanKindValue == 0;
            return job;
        }


        /// <summary>
        /// 给一条续传任务取直链（四路分支：provider 分享 / provider 自有 / 夸克分享 / 夸克自有）。
        /// <para>
        /// 2026-12-05 从 ResumePendingBatchAsync 搬出来（拆分 Step 4b）。路由仍由 ResumeRoutePolicy
        /// 一处裁决；这里只负责「按路由取一次链」，三种结局各自返回：取到链 / 跳过（含文案）/
        /// 缺分享信息需重新解析。
        /// </para>
        /// <para>
        /// 🚨 客户端借还仍由调用方持有（<see cref="ResumeClientRef"/>）：本方法可能把全局客户端换成
        /// 「按网盘探活后的临时实例」，换下来的旧实例只有确定不是借来的才 Dispose。
        /// </para>
        /// </summary>
        private async Task<ResumeFetchOutcome> FetchResumeUrlAsync(
            PendingTask p, ResumeClientRef clients,
            IDictionary<PendingTask, long> knownSizes, CancellationToken ct)
        {
            string failWhy = null;
            bool failLogin = false;
            PanKind kind = (PanKind)p.PanKindValue;

            string url = null;
            // 这条续传任务来自哪家网盘（记录里存的，不是当前登录账号）。

            // 🚨 2026-11-03：改用**明确的来源枚举**分流，不再靠 FromShare 猜。
            //   原来 `PanKindValue != 0 && FromShare` 这一句把阿里/迅雷分享
            //   当成「需要分享凭证」，于是缺 PwdId 时直接判死 ——
            //   但阿里/迅雷的 provider 内部自己转存，本来就不需要 stoken。
            PendingSource src = p.ResolveSource();
            // 2026-12-05：分派判据收敛成纯函数（ResumeRoutePolicy，有断言）。
            // 原来是三层嵌套 if + 魔术条件，四个分支各自对应过一次真机事故。
            ResumeRoute route = ResumeRoutePolicy.Decide(src, p.PanKindValue);

            if (route == ResumeRoute.ProviderShare)
            {
                // 非夸克网盘的**分享**任务：用 provider 的分享取链接口。
                //
                // 🚨🚨 2026-11-02 修「阿里/迅雷续传永远失败：分享 ID 为空」：
                //   2026-11-02 之前创建的记录里 PwdId 根本没被写过
                //   （ParseOtherPanAsync 当时只设了 _share.ShareRef），
                //   于是这里传空串进 provider，阿里直接抛
                //   「阿里云盘分享 ID 为空」→ 这条永远续传不了。
                //   现在加**兜底恢复**：PwdId 为空时，从分享历史里按文件名反查，
                //   还找不到就用最近一次解析过的分享 ID（同一次下载的几条任务
                //   通常来自同一个分享）。
                if (string.IsNullOrEmpty(p.PwdId))
                {
                    string recovered = TryRecoverShareIdForPending(p);
                    if (!string.IsNullOrEmpty(recovered))
                    {
                        p.PwdId = recovered;
                        LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.48a025a5e4"));
                    }
                }
                // 🚨 2026-11-03：缺分享 ID 时**先试原始链接兜底**。
                //   原来这里直接判死并打印「这条记录是旧版本建的」——
                //   那句话是错的：阿里/迅雷的两条取链路径**从来没写过 PwdId**
                //   （见 MainWindow.Settings.cs 的 NoSaveGetItemsAsync / SaveAndGetItemsAsync），
                //   不是「旧版本」的问题，是当前代码就有的缺陷。
                if (string.IsNullOrEmpty(p.PwdId) && !string.IsNullOrEmpty(p.ShareUrl))
                {
                    LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.127605d395"));
                    try
                    {
                        var info = ShareUrlParser.Parse(p.ShareUrl);
                        if (info != null && !string.IsNullOrEmpty(info.PwdId))
                        {
                            p.PwdId = info.PwdId;
                            if (string.IsNullOrEmpty(p.Passcode))
                                p.Passcode = info.Passcode;
                            if (string.IsNullOrEmpty(p.StartFid))
                                p.StartFid = info.StartFid;
                            LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.5f2dcdaea4"));
                        }
                    }
                    catch (Exception ex)
                    {
                        LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.8fefd934b2") + ex.Message);
                    }
                }

                if (string.IsNullOrEmpty(p.PwdId))
                {
                    // 链接也没有 → 这条确实没法自动恢复，如实告知并说清怎么办。
                    p.ResumeHint = UiText.Get("String.Code.MainWindow.Pending.aac2e60522");
                    LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.9856ce4606")
                        + UiText.Get("String.Code.MainWindow.Pending.9807fede38"));
                    return new ResumeFetchOutcome
                    { NeedsReparse = true, Name = p.Name };
                }
                var shr = await FetchShareLinkForPendingAsync((PanKind)p.PanKindValue,
                    p.PwdId, p.Passcode, p.StartFid, p.Fid, p.Token, ct)
                    .ConfigureAwait(false);
                url = shr == null ? null : shr.Url;
                if (string.IsNullOrEmpty(url) && shr != null)
                {
                    failWhy = shr.Error;
                    failLogin = shr.NeedLogin;
                }
                // 同 RefreshedLink 注释：把真实大小带回来，否则这条永远只有 4 路。
                if (shr != null && shr.Size > 0)
                {
                    if (p.Size <= 0) p.Size = shr.Size;
                    knownSizes[p] = shr.Size;
                }
            }
            else if (route == ResumeRoute.ProviderOwn)
            {
                // 阿里 / 迅雷的**自有网盘**任务：走 provider 的 GetOwnDownloadLinksAsync。
                //
                // 🚨🚨 2026-11-01 修复「续传总提示无法获取链接」（用户实测日志）：
                //   这几家原来被错误地送进了 RefreshOtherPanLinkForPendingAsync ——
                //   那是**分享专用**的实现，内部要 share_id，而自有网盘任务没有
                //   → 必然失败（UC 41006「分享不存在」/ 迅雷 share_id can not be empty）。
                //
                // 🚨🚨🚨 2026-11-02 修「UC 续传必 403」——**这里原来还是老判据**：
                //   条件写的是 p.PanKindValue != 0，把 **UC（=1）也卷进来了**，
                //   于是 UC 任务被送去 UcDriveClient 取链。
                //   但 UC 在数据层**与夸克同源**：正常下载走 OwnLinksAsync →
                //   _panAccount.Client.GetDownloadAsync（QuarkClient 链路），
                //   UcDriveClient 取到的直链与那套不是一回事 → CDN 必然 403。
                //   ⚠️ 我在**下载中换链**那条路（RefreshLinkAsyncForPending）已经改对了，
                //      但**重启后续传这条路漏了** —— 同一个 bug 只修了一半。
                //   ⇒ 判据必须是 == 2 || == 3（阿里/迅雷），UC 落到下面的夸克系分支。
                var own = await FetchOwnLinkForPendingAsync(
                    (PanKind)p.PanKindValue, p.Fid, p.Token, ct)
                    .ConfigureAwait(false);
                url = own == null ? null : own.Url;
                if (string.IsNullOrEmpty(url) && own != null)
                {
                    failWhy = own.Error;
                    failLogin = own.NeedLogin;
                }
                if (own != null && own.Size > 0)
                {
                    if (p.Size <= 0) p.Size = own.Size;
                    knownSizes[p] = own.Size;
                }
            }
            else if (route == ResumeRoute.QuarkShare)
            {
                // 分享续传必须要夸克登录态（换 stoken / 取直链都靠它）。
                // 全局客户端可能是 null（登录失败、或当前登录的是阿里/迅雷），
                // 这时用**保存的夸克 Cookie** 现建一个局部客户端再试 ——
                // 拿不到才放弃，且放弃时明确告知原因（不再静默跳过）。
                if (clients.Value == null)
                    clients.Value = TryBuildQuarkClientFromSettings();
                if (clients.Value == null)
                {
                    Log("[" + p.Name + UiText.Get("String.Code.MainWindow.Pending.0f04866811"));
                    NoticeNeedLogin(UiText.Get("String.Code.MainWindow.Pending.f84ef4d0eb"), false);
                    return new ResumeFetchOutcome
                    {
                        Skip = new SkippedResume
                        {
                            Name = p.Name ?? "?",
                            Reason = UiText.Get("String.Code.MainWindow.Pending.b2acda1393"),
                            NeedLogin = true,
                        },
                    };
                }
                // 分享模式：先用记录里的 pwd_id/stoken/token 重取（GetShareDownloadAsync
                // 的参数是显式传入的，不依赖客户端的"当前分享"状态）。
                // stoken 一般几小时~几天就过期，过期后这一路必失败。
                // 交给 GetShareLinkWithReResolveAsync：旧凭证失败就自动重解析分享
                // （换新 stoken + 新 share_fid_token）再试 —— 用户点一次续传即自愈。
                url = await GetShareLinkWithReResolveAsync(
                    clients.Value, p.Fid, p.Token, p.PwdId, p.Stoken, p.Passcode,
                    p.StartFid, p.ShareRelDir,
                    (freshStoken, freshToken) =>
                    {
                        // 只在真正发生重解析时才打（旧 stoken 还有效时不会进这里）
                        Log("[" + p.Name + UiText.Get("String.Code.MainWindow.Pending.3633654730"));
                        // 写回记录：下面构造 job.Pending 时 Stoken = p.Stoken 用的就是新值
                        p.Stoken = freshStoken;
                        p.Token = freshToken;
                    }, ct).ConfigureAwait(false);
            }
            else
            {
                // 夸克系（夸克 / UC）的**自有网盘**任务。
                // 2026-11-01：优先用「网盘类型与这条任务一致」的客户端 ——
                //   clients.Value 可能是当前登录的另一家（比如登录 UC 去续夸克任务），
                //   拿错客户端请求会 401/403，症状同样是"取链失败"。
                if (clients.Value == null || clients.Value.Kind != kind)
                {
                    // 🚨 2026-11-02：这里必须用**异步探活版**。
                    //   原来用同步的 TryBuildQuarkClientFor → 找不到活客户端时
                    //   直接拿配置快照 new 一个，__puus 过期 → CDN 403。
                    //   EnsureLiveQuarkClientAsync 会先 ValidateAsync 触发
                    //   RefreshPuusAsync，把过期令牌换成服务端新签发的再取链。
                    // 🚨 2026-12-04（T67）：先看这条任务是不是属于**另一个账号**。
                    //    两账号并存时，非活动账号的任务拿活动账号的会话去取链，
                    //    轻则 401（界面报「登录已失效」），重则取到别人名下的同名文件。
                    //    命中时用该账号档案里的 Cookie 建**临时**客户端；
                    //    返回 null 表示同账号/算不出/没档案，走原来的活客户端路径。
                    var byKind = TryBuildClientForAccount(kind, p.AccountTag)
                                 ?? await EnsureLiveQuarkClientAsync(kind, ct)
                                     .ConfigureAwait(false);
                    if (byKind != null)
                    {
                        // ⚠️ 只在「clients.Value 是我们自己建的临时实例」时才 Dispose，
                        //    **绝不能** Dispose 全局 _panAccount.Client / _share.Client / 四家缓存 ——
                        //    那会让整个会话失效，用户得重新登录。
                        //    TryBuildQuarkClientFor 现在会**优先返回借来的活实例**，
                        //    所以判据必须是 IsBorrowedQuarkClient 而不是逐个 ReferenceEquals
                        //    （缓存里的实例原来漏判了）。
                        var oldClient = clients.Value;
                        clients.Value = byKind;
                        if (oldClient != null && !IsBorrowedQuarkClient(oldClient))
                        {
                            try { oldClient.Dispose(); } catch { /* 换到按账号建的客户端后释放旧临时实例；Dispose 失败不影响 clients.Value 已指向 byKind，借来的实例另有 IsBorrowedQuarkClient 保护。 */ }
                        }
                    }
                }
                if (clients.Value == null)
                {
                    Log("[" + p.Name + UiText.Get("String.Code.MainWindow.Pending.e98e075f82") + PanUrlParser.DisplayNameOf(kind)
                        + UiText.Get("String.Code.MainWindow.Pending.78e43382b9"));
                    NoticeNeedLogin(UiText.Get("String.Code.MainWindow.Pending.65940943bf") + PanUrlParser.DisplayNameOf(kind) + UiText.Get("String.Code.MainWindow.Pending.b3da740a62"), false);
                    return new ResumeFetchOutcome
                    {
                        Skip = new SkippedResume
                        {
                            Name = p.Name ?? "?",
                            Reason = UiText.Get("String.Code.MainWindow.Pending.65940943bf") + PanUrlParser.DisplayNameOf(kind) + UiText.Get("String.Code.MainWindow.Pending.b77fc644fb"),
                            NeedLogin = true,
                        },
                    };
                }
                // 2026-12-04：把 45 秒预算真正传进去（以前没有 ct 参数，夸克会话
                // 又是无限超时，这条预算形同虚设 —— 单条任务最坏要等几分钟）。
                var ownTarget = new List<LinkTarget>
                {
                    new LinkTarget { Fid = p.Fid, Token = p.Token ?? "", Name = p.Name },
                };
                // ⚠️ 这里**不写** ConfigureAwait(false)：本方法后面还要读 _settings、
                //    写 p.Size、打界面日志，续体必须回到 UI 线程（与改造前一致）。
                var links = await LinkFetchGateway
                    .FetchQuarkOwnAsync(clients.Value, ownTarget, ct);
                var hit = LinkPick.FirstUsable(links);
                url = hit == null ? null : hit.DownloadUrl;

                // 🚨🚨 2026-11-02 修「Size=0 的任务永远只有 4 条线程」：
                //   根因：PendingTask.Size 是**下载时**从进度回调拿的，
                //   而「刚点下载没写盘就重启」的任务 Size 是 0；
                //   ThreadAllocator 对 size<=0 只能给 minPerFile=4，
                //   水位填充又明确跳过 size<=0 的项 → 永远钉死在 4 路。
                //   但取链结果 DownloadLink.Size 里**本来就带着真实大小**，
                //   以前只取了 Url 就把它丢了。现在顺手补回来：
                //   ① 更新 p.Size（落盘后下次启动就准了）；
                //   ② 让下面按真实大小分配线程，而不是 4。
                if (hit != null && hit.Size > 0)
                {
                    if (p.Size <= 0)
                    {
                        p.Size = hit.Size;
                        LogDetail("[" + (p.Name ?? "?") + UiText.Get("String.Code.MainWindow.Pending.d32c3a2d54")
                            + Util.FormatSize(hit.Size) + UiText.Get("String.Code.MainWindow.Pending.cedbab17f0"));
                    }
                    // 记到局部字典，供后面「按真实大小重新分配」使用
                    knownSizes[p] = hit.Size;
                }
            }
            return new ResumeFetchOutcome
            {
                Url = url,
                FailWhy = failWhy,
                FailLogin = failLogin,
            };
        }

        /// <summary>续传「取链」这一步的三种结局（URL / 跳过 / 需重新解析分享）。</summary>
        private sealed class ResumeFetchOutcome
        {
            public string Url;
            public string FailWhy;
            public bool FailLogin;

            /// <summary>非空 = 这条要跳过（文案与 NeedLogin 已在里面）。</summary>
            public SkippedResume Skip;

            /// <summary>true = 缺分享信息，记进 needReparse 让用户回「下载」页重新解析。</summary>
            public bool NeedsReparse;

            public string Name;
        }


        /// <summary>续传批次收尾：把「跳过几条 / 哪些需要重新解析」说清楚（一条日志 + 一条通知条）。</summary>
        private void ReportResumeSkips(List<SkippedResume> skipped, List<string> needReparse)
        {
            // 统一汇总：跳过几条、分别叫什么，一条日志说清，别让用户猜。
            if (skipped.Count > 0)
            {
                Log(string.Format(UiText.Get("String.Code.MainWindow.Pending.e5cc8bb709"),
                    skipped.Count, string.Join("、", skipped.Select(s => s.Name).ToArray())));
            }
            // 🚨 2026-11-02：阿里/迅雷「缺分享信息」这一类**不是网络问题**，
            //   是记录本身缺数据（旧版本建的），用户能自己解决 ——
            //   必须在界面上说清楚「怎么办」，而不是只留一句「续传失败」。
            if (needReparse.Count > 0)
            {
                Log(string.Format(UiText.Get("String.Code.MainWindow.Pending.2e0c3ca117"),
                    needReparse.Count, string.Join("、", needReparse.ToArray())));
                int rn = needReparse.Count;
                // 用**非模态**通知条而不是模态弹窗：
                // 用户可能一次恢复十几个任务，为一个「旧记录缺数据」的问题
                // 弹窗打断整批续传不划算；通知条照样说清了原因和下一步。
                RunOnUi(() => NotifyToast.Show(UiText.Get("String.Code.MainWindow.Pending.9671451435"),
                    string.Format(UiText.Get("String.Code.MainWindow.Pending.69963a8b4d"), rn),
                    null));
            }
        }

        /// <summary>续传一条都没成功时的收尾：说清原因、给出下一步（记录与进度都还在）。</summary>
        private void ReportNothingResumed(List<SkippedResume> skipped)
        {
            Log(UiText.Get("String.Code.MainWindow.Pending.d89c96735d"));
            // 有跳过项时说明记录还在，用户可以从「未完成 N」入口再试一次。
            if (skipped.Count > 0)
            {
                int n = skipped.Count;
                // 2026-11-22：这句原来**无条件**说"需要登录对应网盘"，
                //   于是取链超时、分享失效、账号判错全被说成"没登录" ——
                //   用户明明登着，被告知去登录，重登一遍当然还是失败。
                //   现在只有条目里明确是缺登录态时才这么提示。
                bool anyLogin = skipped.Any(s => s.NeedLogin);
                string why = ResumeBatchRules.JoinDistinctReasons(
                    skipped.Select(s => s.Reason), 3);
                if (anyLogin)
                {
                    NoticeNeedLogin(string.Format(
                        UiText.Get("String.Code.MainWindow.Pending.66a59a34f0"), n));
                }
                else
                {
                    Log(UiText.Get("String.Code.MainWindow.Pending.73b70817ea") + why);
                    RunOnUi(() => NotifyToast.Show(UiText.Get("String.Code.MainWindow.Pending.699fbed966"),
                        string.Format(UiText.Get("String.Code.MainWindow.Pending.a10cc9f5a2")
                            + UiText.Get("String.Code.MainWindow.Pending.1bcfaaceb8")
                            + UiText.Get("String.Code.MainWindow.Pending.8c09e820d8"), n, why),
                        null));
                }
            }
            return;
    }

        /// <summary>
        /// 用**实际成功的那批**重排线程：预分配是按全部任务算的，失败几条后会只剩 4 路；
        /// Size=0 的任务也要用取链时拿到的真实大小重算（否则永远 4 路）。
        /// </summary>
        private void ReallocateResumeThreads(List<DownloadJob> jobs,
            IDictionary<PendingTask, long> knownSizes, int taskCount)
        {
            // 2026-11-02 修「夸克续传只有 4 条线程」：
            //   根因是 alloc 在**取链之前**就按全部任务算好了。用户这次续传 4 个任务，
            //   其中 3 个阿里分享因缺分享 ID 失败被跳过，只剩 1 个夸克任务；
            //   但它的 Threads 仍是按"4 个任务里最小的那个"分到的 4 路
            //   （日志：已按文件大小分配连接数：256、256、4、4）。
            //   一个 45MB 文件只开 4 条连接，速度被单连接带宽卡死。
            //   正解：取链结束后，用**实际成功的那批**重新分配一次。
            // 🚨 2026-11-02：只要**任何一个**任务的大小是取链时才补到的，就要重分配。
            //   原来只在「成功数 != 总数」时重分配（为了修「3 个失败导致剩下的只拿 4 路」），
            //   但 Size=0 的任务即使成功取链，也会因为「大小未知」被钉在 4 路 ——
            //   必须用 knownSizes 里的真实大小重算一次。
            if (ResumeBatchRules.ShouldReallocateThreads(jobs.Count, taskCount, knownSizes.Count))
            {
                // 用「取链拿到的真实大小」优先，没有就退回记录里的大小。
                var realSizes = new List<long>(jobs.Count);
                foreach (var j in jobs)
                {
                    long sz = 0;
                    if (j.Pending != null)
                    {
                        sz = j.Pending.Size;
                        // 若这条任务在 knownSizes 里有更准的值，用它
                        foreach (var kv in knownSizes)
                        {
                            if (kv.Key.Fid == j.Pending.Fid && kv.Value > 0)
                            {
                                sz = kv.Value;
                                break;
                            }
                        }
                    }
                    realSizes.Add(sz);
                }
                // 🚨 2026-11-07：续传批可能混合网盘，重分配也必须**按网盘分桶**
                //    （见 AllocateThreadsByPan）。整批用一个 cap 会把迅雷撑爆或把夸克饿死。
                var realAlloc = AllocateThreadsByPan(
                    realSizes,
                    jobs.Select(j => (PanKind)j.PanKind).ToList());
                for (int i = 0; i < jobs.Count; i++)
                {
                    if (i < realAlloc.Length && realAlloc[i] > 0)
                        jobs[i].Threads = realAlloc[i];
                }
                LogDetail(string.Format(
                    UiText.Get("String.Code.MainWindow.Pending.fa40e40f2b"),
                    jobs.Count,
                    string.Join(" / ", realAlloc.Select(x => x.ToString()).ToArray()),
                    taskCount));
            }
        }

        /// <summary>续传批次提交：打印预分配、建行、一次性切回 UI 线程把任务加进去并启动。</summary>
        private void CommitResumedJobs(List<DownloadJob> jobs, int[] alloc)
        {
            LogAllocation(alloc);
            // 一次性加：续传可能一次恢复几十上百条，逐条加会让分组视图反复重排
            var resumedRows = new List<TaskItem>(jobs.Count);
            foreach (var job in jobs)
                resumedRows.Add(new TaskItem(job, job.Name));

            // 🚨 2026-11-01：这三步**全是 UI 操作**（改 _tasks 集合、刷日志框、
            //   启动任务并把状态推给界面）。上面有大量 ConfigureAwait(false)，
            //   到这里很可能已经在线程池线程上 —— 直接调会抛
            //   InvalidOperationException（"另一个线程拥有该对象"），
            //   而且是**静默**抛在 async void / 未观察 Task 里，用户只看到
            //   「任务加进来了但一直排队、没速度」。必须整体切回主线程。
            RunOnUi(() =>
            {
                AddTaskRows(resumedRows);
                Log(UiText.Get("String.Code.MainWindow.Pending.561e243708") + jobs.Count + UiText.Get("String.Code.MainWindow.Pending.f8700039cf"));
                RunJobs(jobs);
            });
        }


        /// <summary>
        /// 把一段 UI 操作切回主线程执行（已在主线程则直接执行）。
        /// <para>
        /// 续传流程里有大量 <c>ConfigureAwait(false)</c>（为了不阻塞 UI），
        /// 于是 await 之后可能落在**线程池线程**上 —— 那里碰任何 WPF 控件都会抛
        /// <c>InvalidOperationException</c>。凡是操作控件的语句都要包一层。
        /// </para>
        /// </summary>
        /// <summary>
        /// 从点击源往上找最近的 CheckBox（判断这次点击是不是点在复选框上）。
        /// <para>整行点击翻转勾选时必须先排除，否则点复选框会翻两次（等于没翻）。</para>
        /// </summary>
        private static System.Windows.Controls.CheckBox FindAncestorCheckBox(DependencyObject node)
        {
            while (node != null)
            {
                var cb = node as System.Windows.Controls.CheckBox;
                if (cb != null) return cb;
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            }
            return null;
        }


        /// <summary>从点击源解析出它所在的那一行（PendingRow）。</summary>
        private static PendingRow ResolvePendingRow(ListBox box, DependencyObject src)
        {
            if (box == null || src == null) return null;

            // ① 先看点击源自己的 DataContext（最常见的路径：点到 TextBlock / Border）
            var fe = src as FrameworkElement;
            if (fe != null && fe.DataContext is PendingRow)
                return fe.DataContext as PendingRow;

            // ② 再往上找 ListBoxItem 容器
            try
            {
                var item = ItemsControl.ContainerFromElement(box, src) as ListBoxItem;
                if (item != null) return item.DataContext as PendingRow;
            }
            catch
            {
                // ContainerFromElement 拿不到容器时，下面 ③ 还会沿可视树逐层找 DataContext；三条路径都不命中才返回 null，行点击不会因此误判。
            }

            // ③ 最后沿可视树向上逐层试 DataContext
            var node = src;
            while (node != null)
            {
                var el = node as FrameworkElement;
                if (el != null && el.DataContext is PendingRow)
                    return el.DataContext as PendingRow;
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            }
            return null;
        }


        private void RunOnUi(Action action)
        {
            if (action == null) return;
            try
            {
                if (Dispatcher.CheckAccess())
                {
                    action();
                }
                else
                {
                    Dispatcher.Invoke(action);
                }
            }
            catch
            {
                // UI 更新失败不能反过来打断续传主流程
            }
        }


        /// <summary>给"续传任务"用的重新取链回调（基于 Job 上的 Pending 上下文）。</summary>
        private async Task<string> RefreshLinkAsyncForPending(DownloadJob job, CancellationToken ct)
        {
            var p = job.Pending;
            if (p == null || string.IsNullOrEmpty(p.Fid))
                return null;
            try
            {
                // 阿里/迅雷的「我的网盘」任务：不走夸克那套（那是分享专用），
                // 也不走 provider 的分享取链 —— 用它的自有网盘取链接口。
                //
                // 🚨🚨 2026-11-02 修「UC 续传 HTTP 403」：
                //   判据原来是 `p.PanKind != 0`，把 **UC（PanKind=1）也卷了进来**，
                //   于是 UC 任务被送去 RefreshOwnLinkForPendingAsync →
                //   PanProviderRegistry.Create(Uc) → UcDriveClient。
                //   但 UC 在数据层**与夸克同源**：正常下载走的是
                //   OwnLinksAsync → _panAccount.Client.GetDownloadAsync（QuarkClient 链路），
                //   _share.Provider 对 UC **恒为 null**。
                //   拿 UcDriveClient 取到的直链与 QuarkClient 那套不是一回事，
                //   请求 CDN 必然 403（日志：直链HTTP 403 签名过期/防盗链，重试 2 次后失败）。
                //   ⇒ 只有**阿里/迅雷**才走 provider；UC 必须和夸克一样走 QuarkClient。
                //   ⚠️ 这条在 AGENTS.md 里写过（「UC 不是其他网盘，判据必须用 UsesProvider」），
                //      我当时没查记忆，又踩了一遍。
                // 2026-12-04：换链走哪条路由 LinkRoutePolicy 一处裁决。
                // 原来是三个嵌套 if 配魔数（2/3/0），与取链主路径那份实现的判据
                // 已经分叉过一次 —— UC 被判成「其他网盘」，取到的链请求 CDN 必然 403。
                var route = LinkRoutePolicy.DecideRefresh(p.FromShare, p.PanKind);

                if (route == LinkRefreshRoute.ProviderOwn)
                {
                    return await RefreshOwnLinkForPendingAsync(
                        (PanKind)p.PanKind, p.Fid, p.Token, ct).ConfigureAwait(false);
                }

                if (route == LinkRefreshRoute.PanProviderShare)
                {
                    // 非夸克网盘：用对应 provider 重新取链（凭证在设置里，任务只记 PanKind）。
                    // 不走夸克那套 GetShareLinkWithReResolveAsync —— 那会拿夸克客户端
                    // 去请求别的网盘，必然失败。
                    return await RefreshOtherPanLinkForPendingAsync(p, ct).ConfigureAwait(false);
                }

                if (route == LinkRefreshRoute.QuarkShare)
                {
                    // 与续传入队同理：旧 stoken 过期就自动重解析分享换新凭证。
                    // 写回 p.Stoken/p.Token —— job.Pending 是引用：本次换链立即用上新值，
                    // 之后落盘的 PendingTask（保存时从 pi 序列化）也是新值。
                    return await GetShareLinkWithReResolveAsync(
                        ShareClient, p.Fid, p.Token, p.PwdId, p.Stoken, p.Passcode,
                        p.StartFid, p.ShareRelDir,
                        (freshStoken, freshToken) =>
                        {
                            p.Stoken = freshStoken;
                            p.Token = freshToken;
                        }, ct).ConfigureAwait(false);
                }

                var ownFiles = new List<PanFileEntry>
                {
                    new PanFileEntry { Fid = p.Fid, Token = p.Token ?? "" },
                };

                // 🚨 2026-11-02：夸克/UC 的自有网盘任务，必须用**网盘类型匹配**的客户端取链。
                //   OwnLinksAsync 内部用的是全局 _panAccount.Client —— 续传时它可能是「当前登录的那家」，
                //   与这条任务的 PanKind 不一定一致（例如登录夸克、续传 UC 任务）。
                //   拿错 Cookie 请求 CDN 会 401/403，症状和「直链过期」一模一样，极难分辨。
                // 🚨🚨 2026-11-02 修「手动下载能成、续传 403」的真正根因：
                //
                //   手动下载走 OwnLinksAsync → **_panAccount.Client.GetDownloadAsync** —— 那是**全局活客户端**：
                //   它启动过 KeepAlive、`__puus` 被 RefreshPuusAsync 自动轮换过，Cookie 始终是最新的。
                //
                //   而续传原来走 TryBuildQuarkClientFor → `new QuarkClient(_settings.UcCookie, ...)`，
                //   用的是**配置文件里的 Cookie 快照**。UC/夸克的 `__puus` 约 3 小时轮换一次，
                //   快照早晚会过期 → 服务端签发的直链无效 → CDN 直接 403。
                //   日志里「直链HTTP 403 签名过期/防盗链」重试 2 次后失败，就是这个。
                //
                //   ⇒ 续传必须复用**同一个活客户端**，和手动下载完全一致。
                //   只有当全局客户端的网盘类型对不上时（例如登录夸克去续 UC 任务），
                //   才退而新建一个——但那种情况下我们至少要先确认没有更好的选择。
                if (route == LinkRefreshRoute.QuarkOwn)
                {
                    var kind2 = (PanKind)p.PanKind;

                    // ① 优先复用全局客户端（令牌是活的，和手动下载同一条路）
                    var live = _panAccount.Client;
                    if (live != null && live.Kind == kind2)
                    {
                        try
                        {
                            var oneTarget = new List<LinkTarget>
                            {
                                new LinkTarget { Fid = p.Fid, Token = p.Token ?? "" },
                            };
                            var one = await LinkFetchGateway
                                .FetchQuarkOwnAsync(live, oneTarget)
                                .ConfigureAwait(false);
                            var pickedLive = LinkPick.FirstUsable(one);
                            var u = pickedLive == null ? null : pickedLive.DownloadUrl;
                            if (!string.IsNullOrEmpty(u))
                                return u;
                        }
                        catch (Exception ex)
                        {
                            LogDetail(UiText.Get("String.Code.MainWindow.Pending.c144e84f4b") + PanUrlParser.DisplayNameOf(kind2) + "): " + ex.Message);
                        }
                    }

                    // ② 全局客户端网盘对不上（或取链失败）→ 用**按网盘探活后**的客户端。
                    //    🚨🚨🚨 2026-11-02 修两个叠加的严重问题：
                    //    ① 原来这里用同步的 TryBuildQuarkClientFor —— 找不到活客户端时
                    //       直接拿配置快照 new 一个，__puus 过期 → CDN 403。
                    //       改用 EnsureLiveQuarkClientAsync（会先 ValidateAsync 触发
                    //       RefreshPuusAsync 换新令牌）。
                    //    ② 原来 finally 里**无条件 Dispose(byKind)** —— 而 TryBuildQuarkClientFor
                    //       现在会优先返回**借来的**活实例（_panAccount.Client / _share.Client / _panAccount.QuarkCache），
                    //       无条件 Dispose 等于把全局会话弄死，用户必须重新登录。
                    //       这是上一轮我引入的回归，必须用 IsBorrowedQuarkClient 判据挡住。
                    var byKind = await EnsureLiveQuarkClientAsync(kind2, ct).ConfigureAwait(false);
                    if (byKind != null)
                    {
                        bool borrowed = IsBorrowedQuarkClient(byKind);
                        try
                        {
                            var oneTarget2 = new List<LinkTarget>
                            {
                                new LinkTarget { Fid = p.Fid, Token = p.Token ?? "" },
                            };
                            var one = await LinkFetchGateway
                                .FetchQuarkOwnAsync(byKind, oneTarget2)
                                .ConfigureAwait(false);
                            var picked = LinkPick.FirstUsable(one);
                            return picked == null ? null : picked.DownloadUrl;
                        }
                        finally
                        {
                            // 借来的（全局/缓存里的）**绝不能** Dispose。
                            if (!borrowed)
                            {
                                try { byKind.Dispose(); } catch { /* 借来的客户端不 Dispose；自己建的临时实例用完即弃，Dispose 失败只留下无引用对象，直链已经取到。 */ }
                            }
                        }
                    }
                }

                var ownLinksResult = await OwnLinksAsync(ownFiles).ConfigureAwait(false);
                var ownPicked = LinkPick.FirstUsable(ownLinksResult);
                return ownPicked == null ? null : ownPicked.DownloadUrl;
            }
            catch { return null; }
        }


        /// <summary>
        /// 续传时给非夸克网盘的任务重新取直链。
        /// <para>
        /// 凭证不落在任务里（那是敏感数据，且会随用户更新凭证而过期），
        /// 任务只记 <see cref="PendingTask.PanKindValue"/>，这里按当前设置重建客户端。
        /// </para>
        /// </summary>
        /// <summary>
        /// 续传取链的统一结果：**直链 + 文件真实大小**。
        /// <para>
        /// 🚨🚨 2026-11-02 修「UC / 阿里 / 迅雷续传只有 4 条线程」：
        /// 原来这几个方法只返回 <c>string</c>（直链），把 <c>DownloadLink.Size</c> **丢掉了**。
        /// 而 <c>PendingTask.Size</c> 在「刚入队就重启」时是 0 ——
        /// <c>ThreadAllocator</c> 对 <c>size&lt;=0</c> 只能给下限 4 路，水位填充又明确跳过
        /// <c>size&lt;=0</c> 的项，于是这几条任务**永远钉死在 4 路**。
        /// 夸克那一支上一轮已经补了 Size，但 provider 这一支漏了 —— 这就是
        /// 用户日志里「按实际成功续传的 3 个任务重新分配连接数：4 / 256 / 4」中
        /// 那两个 4 的来源（两条 UC 任务的 Size 都是 0）。
        /// </para>
        /// </summary>
        private sealed class RefreshedLink
        {
            public string Url;
            public long Size;
            /// <summary>失败时的**真实**原因（人话，直接能显示给用户）；成功时为空。</summary>
            public string Error;
            /// <summary>失败是不是因为「这家网盘没登录」。汇总提示要靠它区分，别把取链失败说成没登录。</summary>
            public bool NeedLogin;
        }


        /// <summary>
        /// 这次没能开始续传的一条，连同「为什么」与「是不是真的缺登录态」。
        /// <para>
        /// 2026-11-22：原来 `skipped` 只是个名字列表，汇总时一律弹
        /// 「这 N 个任务需要登录对应网盘才能续传」—— 取链超时、分享失效、
        /// 账号不一致全被说成没登录。用户明明登着，却被告知去登录，
        /// 重登一遍当然还是失败。现在按真实原因分开说。
        /// </para>
        /// </summary>
        /// <summary>
        /// 续传批次持有的客户端引用：允许被换成「按网盘探活后的临时实例」，
        /// 并保留「借来的实例（全局/缓存里的）绝不 Dispose」这条规则 ——
        /// 它对应过「续传把全局会话弄死、用户必须重新登录」的事故。
        /// </summary>
        private sealed class ResumeClientRef
        {
            public QuarkClient Value;

            public ResumeClientRef(QuarkClient value)
            {
                Value = value;
            }
        }


        private sealed class SkippedResume
        {
            public string Name;
            public string Reason;
            public bool NeedLogin;
        }


        private async Task<string> RefreshOtherPanLinkForPendingAsync(PanKind kind, string shareId,
            string passcode, string startFid, string fid, string token, CancellationToken ct)
        {
            var r = await FetchShareLinkForPendingAsync(kind, shareId, passcode, startFid, fid, token, ct)
                .ConfigureAwait(false);
            return r == null ? null : r.Url;
        }


        private async Task<RefreshedLink> FetchShareLinkForPendingAsync(PanKind kind, string shareId,
            string passcode, string startFid, string fid, string token, CancellationToken ct)
        {
            IPanProvider provider = null;
            try
            {
                provider = CreateProviderFor(kind);
                if (!provider.IsLoggedIn)
                {
                    LogDetail(PanUrlParser.DisplayNameOf(kind)
                        + UiText.Get("String.Code.MainWindow.Pending.53cc951cba"));
                    return new RefreshedLink
                    {
                        NeedLogin = true,
                        Error = PanUrlParser.DisplayNameOf(kind) + UiText.Get("String.Code.MainWindow.Pending.f2617a4566"),
                    };
                }

                var shareRef = new PanShareRef
                {
                    Kind = kind,
                    ShareId = shareId ?? "",
                    Passcode = passcode ?? "",
                    StartFid = string.IsNullOrEmpty(startFid) ? "0" : startFid,
                };

                var one = new List<PanFileEntry>
                {
                    new PanFileEntry { Fid = fid, Token = token ?? "" },
                };

                var links = await provider.GetShareDownloadLinksAsync(shareRef, one, ct)
                    .ConfigureAwait(false);

                var hit = links == null
                    ? null
                    : links.FirstOrDefault(l => !string.IsNullOrEmpty(l.DownloadUrl));
                if (hit == null)
                {
                    return new RefreshedLink
                    {
                        Error = string.IsNullOrEmpty(provider.LastError)
                            ? UiText.Get("String.Code.MainWindow.Pending.8c6219cd13")
                            : provider.LastError,
                    };
                }
                // 🚨 把 Size 一起带回去 —— 见 RefreshedLink 的注释。
                return new RefreshedLink { Url = hit.DownloadUrl, Size = hit.Size };
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.9e54697c78") + PanUrlParser.DisplayNameOf(kind) + "）: " + ex.Message);
                return new RefreshedLink { Error = ex.Message };
            }
            finally
            {
                if (provider != null)
                {
                    try { provider.Dispose(); } catch { /* 取链用的临时 provider 在 finally 里释放；Dispose 失败不影响已返回的 RefreshedLink（成功直链或错误原因）。 */ }
                }
            }
        }


        /// <summary>
        /// 续传任务该带的下载 Cookie（按「这条任务来自哪家网盘」，不是当前登录账号）。
        /// <para>
        /// 夸克/UC：**优先用传进来的活客户端**的 Cookie；拿不到才退回配置快照。
        /// 阿里/迅雷：空（直链是 OSS 预签名，带了反而可能被判非法请求）。
        /// </para>
        /// <para>
        /// 🚨🚨 2026-11-04 修「UC 续传必 403」（用户实测日志）：
        ///   原来 UC 分支写死 `_settings.UcCookie` —— 那是**配置文件里的快照**，
        ///   而 UC/夸克的 <c>__puus</c> 约 **3 小时轮换一次**，快照早晚过期。
        ///   过期快照签出来的直链，CDN 一律 403。
        ///   实测现场：22:57:47 在 UC 网盘下**新建下载成功**（走全局活客户端），
        ///   22:57:57 自动登录切成迅雷，22:58:02 点续传 → 用快照 Cookie → 403。
        ///   同一台机器、同一分钟、同一个文件，**唯一差别就是 Cookie 来源**。
        /// </para>
        /// <para>
        /// ⇒ 现在与夸克走同一条规则：**传进来的 client 是同一家就用它的 CookieStr**
        ///   （那是跑过 KeepAlive、__puus 被自动轮换过的新鲜值）。
        ///   ⚠️ 必须校验 <c>quarkClient.Kind == kind</c> —— 拿夸克客户端的 Cookie 发给 UC 的 CDN
        ///   同样是 403，而且更难排查。
        /// </para>
        /// </summary>
        private string PendingDownloadCookie(PanKind kind, QuarkClient quarkClient)
        {
            // 阿里 / 迅雷：OSS 预签名直链不需要 Cookie，带了反而可能被判非法。
            if (kind != PanKind.Quark && kind != PanKind.Uc)
                return "";

            // 夸克 / UC：优先用**同一家**活客户端的新鲜 Cookie。
            if (quarkClient != null
                && quarkClient.Kind == kind
                && !string.IsNullOrEmpty(quarkClient.CookieStr))
            {
                return quarkClient.CookieStr;
            }

            // 兜底：配置快照（可能已过期，但总比空着强）。
            if (_settings == null) return "";
            return kind == PanKind.Uc ? (_settings.UcCookie ?? "") : (_settings.Cookie ?? "");
        }


        /// <summary>
        /// 算出「现在这一家网盘、当前登录的这个账号」的指纹。
        /// 用于给**新建**任务打账号标记（<see cref="PendingInfo.AccountTag"/>），
        /// 以及续传前校验「你现在的账号是不是当初下这个文件的账号」。
        /// </summary>
        private string ComputeAccountTag(int panKind)
        {
            try
            {
                var kind = (PanKind)panKind;

                // 🚨 2026-11-22：阿里/迅雷改用**真正的账号 id**（阿里 user_id / 迅雷 sub），
                //   不再用设备号。设备号是登录方式级的（令牌登录与网页登录各一套，
                //   网页登录还会重发），拿它当身份就是「每重登一次多出一个自己」。
                //   还没有 id（老配置、或账号登录没拿到 sub）→ 返回空串 = **不校验**，
                //   不能因为算不出身份就把任务判死（红线 14）。
                if (kind == PanKind.Xunlei || kind == PanKind.Aliyun)
                {
                    string aid = kind == PanKind.Aliyun
                        ? (_settings.AliyunUserId ?? "")
                        : (_settings.XunleiWebSub ?? "");
                    return string.IsNullOrEmpty(aid) ? "" : "aid:" + aid;
                }

                // 夸克/UC：__pus 是长期登录态（不轮换），StableCookieFingerprint 能提取稳定指纹。
                //
                // 🚨 2026-11-22：必须取**这家网盘自己的**客户端（ClientForKind）。
                //   原来走 PanCredentialFor → 夸克分支优先 `_panAccount.Client.CookieStr`，
                //   而 `_panAccount.Client` 是"当前正在浏览那一家"的实例 —— 浏览 UC 时去算夸克指纹，
                //   拿到的是 UC 的 Cookie，指纹直接错掉：
                //   ① 续传被误判成「换了账号」；② AccountTag 打错，好的续传也救不回来。
                var ownClient = ClientForKind(kind);
                string cred = ownClient != null && !string.IsNullOrEmpty(ownClient.CookieStr)
                    ? ownClient.CookieStr
                    : PanCredentialFor(kind);
                return AccountStore.StableCookieFingerprint(cred);
            }
            catch { return ""; }
        }


        /// <summary>
        /// 续传前校验账号是否匹配。
        /// <para>
        /// 🚨🚨 2026-11-14 修「换了账号还能续传，结果取不到链/下到别人的文件」：
        /// 续传取链用的是「当前这一家的当前账号」，而任务记录里原来**没有账号信息**，
        /// 于是拿 A 账号的凭证去取 B 账号的文件。同网盘多账号时必然踩。
        /// </para>
        /// <returns>
        /// 空串 = 可以对账继续；非空 = 一句给人看的拒绝理由。
        /// </returns>
        /// </summary>
        private string CheckAccountMismatch(PendingTask p)
        {
            if (p == null) return "";
            // 老任务没有这个字段 → 不校验（不能把历史任务判死，这是兼容底线）
            if (string.IsNullOrEmpty(p.AccountTag)) return "";
            string now = ComputeAccountTag(p.PanKindValue);
            // 现在算不出指纹（没凭证/凭证残缺）→ 也不拦，交给后面的取链去报真实原因
            if (string.IsNullOrEmpty(now)) return "";
            if (string.Equals(now, p.AccountTag, StringComparison.Ordinal)) return "";
            // 🚨 2026-11-22：只有**同一类可靠身份**才比较。
            //   老记录里阿里/迅雷存的是 dev:（设备号），现在算出来是 aid:（账号 id）——
            //   格式不同、天然不等，比了就会把所有历史任务标成「可能换过账号」。
            //   宁愿不说，也不许误判（红线 14）。
            if (!GeZi.Core.Support.AccountIdentity.Comparable(now, p.AccountTag)) return "";

            // 2026-12-06：原来只说「另一个账号」，可很多情况其实是同一个账号重新登录/换了设备，
            // 用户看到这句话只会觉得软件认错了。把两种可能都说清楚，并说明进度不会丢。
            string panName = PanUrlParser.DisplayNameOf((PanKind)p.PanKindValue);
            return UiText.Get("String.Code.MainWindow.Pending.5ea2fc0cd8") + panName + UiText.Get("String.Code.MainWindow.Pending.3620ec3b41")
                + UiText.Get("String.Code.MainWindow.Pending.2217662e12")
                + Environment.NewLine + Environment.NewLine
                + UiText.Get("String.Code.MainWindow.Pending.4f8a776806");
        }


        /// <summary>
        /// 续传时给阿里/迅雷的**自有网盘**任务重新取直链。
        /// <para>
        /// 与分享那条路的区别：不需要 shareId / stoken，直接用文件自己的 fid
        /// 调 <see cref="IPanProvider.GetOwnDownloadLinksAsync"/>。凭证同样从设置里
        /// 现取现建客户端，任务里不落敏感数据。
        /// </para>
        /// </summary>
        private async Task<string> RefreshOwnLinkForPendingAsync(PanKind kind, string fid,
            string token, CancellationToken ct)
        {
            var r = await FetchOwnLinkForPendingAsync(kind, fid, token, ct).ConfigureAwait(false);
            return r == null ? null : r.Url;
        }


        /// <summary>
        /// 自有网盘取链的**带大小版本**（续传入队用）。
        /// <para>见 <see cref="RefreshedLink"/> 注释：不带 Size 会让续传线程永远停在 4 路。</para>
        /// </summary>
        private async Task<RefreshedLink> FetchOwnLinkForPendingAsync(PanKind kind, string fid,
            string token, CancellationToken ct)
        {
            IPanProvider provider = null;
            try
            {
                provider = CreateProviderFor(kind);
                if (!provider.IsLoggedIn)
                {
                    LogDetail(PanUrlParser.DisplayNameOf(kind)
                        + UiText.Get("String.Code.MainWindow.Pending.53cc951cba"));
                    return new RefreshedLink
                    {
                        NeedLogin = true,
                        Error = PanUrlParser.DisplayNameOf(kind) + UiText.Get("String.Code.MainWindow.Pending.f2617a4566"),
                    };
                }

                var one = new List<PanFileEntry>
                {
                    new PanFileEntry { Fid = fid, Token = token ?? "" },
                };

                var links = await provider.GetOwnDownloadLinksAsync(one, ct).ConfigureAwait(false);
                var hit = links == null
                    ? null
                    : links.FirstOrDefault(l => !string.IsNullOrEmpty(l.DownloadUrl));
                if (hit == null)
                {
                    return new RefreshedLink
                    {
                        Error = string.IsNullOrEmpty(provider.LastError)
                            ? UiText.Get("String.Code.MainWindow.Pending.8c6219cd13")
                            : provider.LastError,
                    };
                }
                return new RefreshedLink { Url = hit.DownloadUrl, Size = hit.Size };
            }
            catch (Exception ex)
            {
                LogDetail(UiText.Get("String.Code.MainWindow.Pending.9e54697c78") + PanUrlParser.DisplayNameOf(kind) + "）: " + ex.Message);
                return new RefreshedLink { Error = ex.Message };
            }
            finally
            {
                if (provider != null)
                {
                    try { provider.Dispose(); } catch { /* 自有网盘的 provider 同样在 finally 释放；Dispose 失败不影响返回的直链或错误信息。 */ }
                }
            }
        }


        /// <summary>PendingInfo 版本（下载中换链用）。</summary>
        private Task<string> RefreshOtherPanLinkForPendingAsync(PendingInfo p, CancellationToken ct)
        {
            return RefreshOtherPanLinkForPendingAsync((PanKind)p.PanKind, p.PwdId, p.Passcode,
                p.StartFid, p.Fid, p.Token, ct);
        }


        /// <summary>PendingTask 版本（重启后续传用）。</summary>
        /// <summary>
        /// 为一条「缺分享 ID」的续传记录找回它所属的分享 ID。
        /// <para>
        /// 🚨 为什么需要它：2026-11-02 之前的版本在解析阿里/迅雷分享时
        /// **没有把 share_id 写进待续传记录**（只存在内存的 _share.ShareRef 里），
        /// 于是那些记录重启后必然报「分享 ID 为空」。
        /// 分享 ID 其实在「解析历史」里有完整保存，可以从那里反查。
        /// </para>
        /// <para>
        /// 恢复顺序：
        /// ① 按文件名在分享历史里找**同名的文件**（最准）；
        /// ② 找不到就用最近一次解析过的分享 ID ——
        ///    同一次下载的多条任务通常来自同一个分享，这个兜底命中率很高。
        /// ③ 都没有才返回空（那就真的只能让用户重新解析）。
        /// </para>
        /// </summary>
        private string TryRecoverShareIdForPending(PendingTask p)
        {
            // 🚨🚨 2026-11-02 撤销上一轮的错误实现。
            //   上一轮我在这里「取分享历史里最近的一条」当作恢复值 ——
            //   那是**完全错误的猜测**：用户历史里最新的是「walli 4k」这类无关分享，
            //   把它的 share_id 塞给阿里任务后，服务端直接回
            //   `NotFound.ShareLink: The resource share_link cannot be found`，
            //   反而把「缺 ID」变成了「ID 错误」，更难排查。
            //
            //   正确原则：**分享 ID 与任务是一一绑定的，不可能凭空猜出来**。
            //   猜错的代价（去请求一个别人的分享）比直接失败更糟。
            //   ⇒ 宁可如实报告「这条记录缺分享信息，需要重新解析」，也不要瞎猜。
            return null;
        }


        private Task<string> RefreshOtherPanLinkForPendingAsync(PendingTask p, CancellationToken ct)
        {
            return RefreshOtherPanLinkForPendingAsync((PanKind)p.PanKindValue, p.PwdId, p.Passcode,
                p.StartFid, p.Fid, p.Token, ct);
        }
    }
}
