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

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.Core.Models;
using GeZi.Core.Support;

namespace GeZi.DownloadEngine
{
    /// <summary>一个下载任务：URL + 目标路径 + 独立取消/暂停令牌。</summary>
    public class DownloadJob
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";

        /// <summary>
        /// 这条 <see cref="Url"/> 是**什么时候取到的**（UTC）。
        /// <para>
        /// 🚨 2026-12-03（P1-5）：批量取链 + 低并发排队时，后面的任务可能等上十几分钟才开跑，
        /// 而夸克/UC 的直链 TTL 只有 300 秒 —— 开跑那一刻链已经死了，只能先吃一次 401/403
        /// 再自愈，用户看到的是「刚开始就失败了下」。
        /// 引擎用它在**开跑前**判断链龄，超过有效期的 75% 就先换一张再启动。
        /// </para>
        /// <para>默认值（<c>default</c>）表示调用方没提供，引擎跳过链龄检查、行为与原来一致。</para>
        /// </summary>
        public DateTime UrlIssuedUtc { get; set; }

        /// <summary>
        /// 这条直链**自身声明的**过期时刻（Unix 秒，取自 URL 里的 Expires）；null = URL 没写。
        /// <para>
        /// 🚨 2026-12-04（T71）：四家的直链寿命根本不是一回事 ——
        /// 夸克/UC 约 300 秒，阿里 <c>expire_sec</c> 是 14400 秒（4 小时），迅雷随分享方设定。
        /// 引擎原来只用**一个固定 TTL（300 秒）**判断「该不该换链」，
        /// 结果阿里任务每 225 秒就白换一次链：多打一倍接口、速度掉一截，
        /// 用户感知是「好好的突然卡一下」。有 Expires 就按真实剩余算，没有才退回固定 TTL。
        /// </para>
        /// <para>默认 null 表示调用方没解析到，行为与原来完全一致。</para>
        /// </summary>
        public long? UrlExpiresUnix { get; set; }

        public string Dest { get; set; } = "";

        /// <summary>
        /// 本次任务实际采用的落盘方式：0 = 顺序写，1 = 共写，-1 = 还没决定。
        /// <para>由 <c>DownloadScheduler.ResolveStorageMode</c> 在开跑前写入。
        /// UI 用它决定「下载中能不能播放」：顺序写在机械盘上不做 moov 优先与播放抢占，
        /// 所以完成前不暴露播放入口。</para>
        /// </summary>
        public int ResolvedStorageMode { get; set; } = -1;
        public string Cookie { get; set; } = "";

        /// <summary>
        /// 取「当前最新 Cookie」的回调（可选，宿主注入）。
        ///
        /// <para>
        /// 🚨 2026-11-22：<see cref="Cookie"/> 是**任务创建时的快照**，而夸克/UC 的
        /// <c>__puus</c> 大约 3 小时轮换一次。原来每个请求都带这份旧快照：
        /// 长任务跑到轮换点之后，下载请求一直 401 —— 换链接口（走的是最新 Cookie）
        /// 明明成功，下载却继续失败，最后表现成「任务莫名其妙下不动」。
        /// </para>
        /// <para>
        /// 约定：**返回 null 表示"不能给新的"**，引擎退回用 <see cref="Cookie"/> 快照。
        /// 宿主在"当前账号已经不是创建任务时的那个账号"时必须返回 null ——
        /// 拿新账号的 Cookie 去下旧账号的文件，等于把请求发到别人名下。
        /// </para>
        /// <para>回调由引擎在请求构建阶段调用，必须快、不能抛异常（抛了引擎会兜住并退回快照）。</para>
        /// </summary>
        public Func<string> CookieProvider { get; set; }

        /// <summary>
        /// 下载请求的 Referer。空 = 沿用下载器的默认值（夸克）。
        /// <para>
        /// <b>阿里云盘必须显式给</b>：它的 OSS 直链在签名时把 Referer 也算进去了
        /// （URL 里带 <c>x-oss-additional-headers=referer</c>），取值必须是
        /// <c>https://www.alipan.com/</c>。带夸克 Referer 会被判
        /// <c>SignatureDoesNotMatch</c>（403），不带则 <c>AuthorizationArgumentError</c>（400）。
        /// </para>
        /// </summary>
        public string Referer { get; set; }

        /// <summary>
        /// 下载请求的 User-Agent。空 = 沿用下载器的默认值（夸克客户端 UA）。
        /// <para>
        /// <b>UC 必须显式给</b>：UC 的 CDN 与夸克是两套防盗链，
        /// 拿夸克的 UA 去请求 UC 直链会被判 403。见 <c>UcConstants.DlUa</c>。
        /// </para>
        /// </summary>
        public string UserAgent { get; set; }

        /// <summary>
        /// 下载请求的 Origin。空 = 沿用下载器的默认值（<c>https://pan.quark.cn</c>）。
        /// <para>
        /// 与 <see cref="Referer"/> 必须成对匹配，否则头集合不自洽
        /// （真实浏览器发请求时这两个同源，混搭本身就是异常特征）。
        /// </para>
        /// </summary>
        public string Origin { get; set; }

        /// <summary>
        /// 下载数据面是否走 OpenSSL 桥。
        /// <para>
        /// <b>UC 必须为 true</b>：UC 的下载 CDN <c>dl-pc-sz-cf.pds.uc.cn</c> 按 TLS
        /// ClientHello 指纹过滤，Windows 自带的 SChannel 一律回
        /// <c>403 RequestDeniedByCallback / require login [auth not found]</c>；
        /// 同一个直链、同一份 Cookie 换到 OpenSSL 通道立刻回 <c>206</c>（实测）。
        /// 夸克 / 阿里 / 迅雷的 CDN 不查这个指纹，保持 false 走 HttpClient 即可。
        /// </para>
        /// </summary>
        public bool UseOpenSsl { get; set; }

        /// <summary>
        /// 是否走 HTTP/2 多路复用通道（<see cref="GeZi.DownloadEngine.Transport.H2ChunkTransport"/>）。
        /// <para>
        /// 默认 false：h2 在夸克 CDN 上可用（实测 128 流/连接），但「4 条连接能否顶住
        /// 512 条 h1 连接的吞吐」必须实测比对过才敢默认打开。用 GEZI_H2=1 环境变量开启。
        /// </para>
        /// </summary>
        public bool UseH2 { get; set; }

        /// <summary>0 表示用默认线程数。</summary>
        public int Threads { get; set; } = 0;

        /// <summary>
        /// 本任务的总速上限（字节/秒）。0 = 不限速。
        /// <para>
        /// 2026-11-21 新增：用户反馈「开高线程下载时家里其他设备都卡」——
        /// 那是带宽被吃满，不是连接数的问题，减连接反而只是降速。
        /// 这里给一个显式的总速上限，把出口流量压到用户能接受的水平，
        /// 其他设备才有余量。
        /// </para>
        /// </summary>
        public long MaxTotalSpeedBytes { get; set; } = 0;

        /// <summary>内容哈希（取链接口有就带；没有则完成时标记“未校验”）。</summary>
        public string Md5 { get; set; }
        public string Sha1 { get; set; }
        public string Sha256 { get; set; }

        /// <summary>
        /// 分片/续传元数据的根目录覆盖。null/空 = 与目标文件同级（默认）。
        /// 见 PartsPaths 的说明。
        /// </summary>
        public string PartsRoot { get; set; }

        /// <summary>
        /// 2026-11-04 新增：**源文件指纹**，用于识别「同一目标路径换成了另一个源文件」。
        /// <para>
        /// 为什么需要：`.geziresume` 是按目标路径定位的（见 PartsPaths.ResolvePaths），
        /// 而 PathUtil.UniquePath 会把同名文件落成 `名称 (1)`。
        /// 于是「先下夸克的 示例视频（15MB），再下 UC 的同名文件（178MB）」时，
        /// 新任务可能命中旧路径上的续传状态 → 拿旧进度续新文件 → 拼出坏文件。
        /// </para>
        /// <para>
        /// 值由 UI 层拼：<c>总长|网盘序号|源文件Fid</c>。为空表示不做这项校验
        /// （老代码路径 / 自检），此时只按 TotalBytes 判。
        /// </para>
        /// </summary>
        public string SourceKey { get; set; }

        /// <summary>
        /// 重新获取本文件直链的回调。夸克直链带时效签名，长任务下到一半会过期；
        /// 提供它之后，下载器遇到 401/403/412 能自动换新链续传，而不是整个任务失败。
        /// 由 UI 层注入 —— 只有它知道这个文件对应的 fid / token / 分享上下文。
        /// </summary>
        public Func<CancellationToken, Task<string>> LinkRefresher { get; set; }

        /// <summary>
        /// 备用直链（同一文件的另外几条独立直链）。
        /// <para>
        /// 2026-11-21 实测结论：降速后重新取链能把速度从 2 MB/s 拉回 20 MB/s，
        /// 说明服务端的带宽额度是**按直链/会话**发，不是按账号。既然如此，
        /// 同时挂几条直链就该是几份额度 —— 分片按起点取模分给不同的链，
        /// 每条链各自降速、各自自愈，互不牵连。
        /// </para>
        /// <para>为空或只有一条时行为与原来完全一致（只用主直链）。</para>
        /// </summary>
        public IList<string> AlternateUrls { get; set; }

        /// <summary>
        /// 降速自愈时一次性重取全部直链（主链 = 返回列表的第 0 条）。
        /// <para>
        /// 🚨 必须整批换：只换主链会让备用链保留旧签名，而分片是按起点取模
        /// 绑在某条链上的，旧链一过期就是**整片永续失败** —— 比不开多链更糟。
        /// </para>
        /// <para>返回 null 表示没开多链（或没取够 2 条），调用方退回单链 <see cref="LinkRefresher"/>。</para>
        /// </summary>
        public Func<CancellationToken, Task<IList<string>>> AlternateUrlsRefresher { get; set; }

        /// <summary>
        /// 为 true 时，失败文案**不再承诺"可续传"**。
        /// 免转存的续传取链依赖分享 stoken，而续传**不会重新换 stoken**（只在解析分享时取一次），
        /// stoken 过期就永远取不到新链 → 提示必须改成"需重新解析分享"。
        /// 由 UI 层按 <c>Pending.FromShare</c> 设置（FromShare == true ⟺ 免转存）。
        /// </summary>
        public bool ResumeCannotRefresh { get; set; }

        /// <summary>
        /// 这个网盘能承受的最大并发连接数（0 = 不限，按全局预算均分）。
        ///
        /// <para>
        /// 🚨 各网盘的服务端限流策略完全不同，不能一个数字通吃：
        /// </para>
        /// <list type="bullet">
        /// <item>迅雷：单 IP 并发上限约 <b>16</b>。实测 137 个分片同时请求时
        /// CDN 大面积回 <c>503 Service Unavailable</c>，退避重试把速度压到 1 MB/s；
        /// 同一账号 16 并发反而能到 12.98 MB/s —— <b>并发越高越慢</b>。</item>
        /// <item>阿里云盘：单 IP 有约 2.5~2.7 MB/s 硬限速，64 并发已吃到天花板
        /// （128 并发只多 11%），再堆连接只会触发限流。</item>
        /// <item>夸克 / UC：没有这个限制，256 并发能跑到 20+ MB/s。</item>
        /// </list>
        /// </summary>
        public int MaxParallelCount { get; set; }

        /// <summary>
        /// 源文件所在网盘（Quark=0 / Uc=1 / Aliyun=2 / Xunlei=3）。
        ///
        /// <para>
        /// 2026-11-05 新增：下载数据面要按网盘补齐对应的客户端请求头
        /// （Sec-Ch-Ua / Sec-Fetch-* / Accept-Language 等），
        /// 与取链时声明的客户端身份保持一致。见
        /// <see cref="GeZi.Core.Support.PanClientProfile"/>。
        /// </para>
        /// <para>
        /// 默认 0 = 夸克，保证老调用方（自检、未填此字段的路径）行为不变。
        /// 新建任务与重启后续传两条路都必须显式填写。
        /// </para>
        /// </summary>
        public int PanKind { get; set; }

        /// <summary>
        /// 严格校验（下载完成后全量哈希比对）。默认 <c>false</c> = 快速校验
        /// （四家统一只做「分片覆盖 + 长度校验」，毫秒级，不跑全量哈希、不跑网络抽样）。
        /// <para>由 UI 层从设置页 <c>Settings.StrictVerify</c> 注入。引擎不认识具体网盘，
        /// 只把「要不要严格校验」这个布尔透传给 <see cref="FusionDownloader.BuildOptions"/>。</para>
        /// </summary>
        public bool StrictVerify { get; set; }

        /// <summary>
        /// 下载数据面的额外请求头（Sec-Ch-Ua / Sec-Fetch-* / Accept-Language 等）。
        /// <para>由 UI 层按 <see cref="PanKind"/> 从 PanClientProfile 生成；
        /// 引擎不认识具体网盘，只负责透传。null = 不追加。</para>
        /// </summary>
        public Dictionary<string, string> ExtraHeaders { get; set; }

        /// <summary>
        /// 这个网盘的「慢连接」绝对下限（字节/秒）。0 = 用引擎默认值 16 KB/s。
        ///
        /// <para>
        /// 🚨🚨 为什么必须按网盘分档（2026-11-05）：<c>LowestSpeedLimit</c> 原来对四家
        /// 用同一个 16 KB/s，但四家的限流方式根本不同 ——
        /// </para>
        /// <list type="bullet">
        /// <item><b>夸克</b>：按**连接**限速，单连接 40~80 KB/s。16 KB/s 的判据是对的
        /// ——低于它就真的是半死连接，换一条立刻变快。</item>
        /// <item><b>UC</b>：单 IP 总带宽 7~8 MB/s。256 路摊下来每路 27~31 KB/s，
        /// 但一旦并发超过 256 就掉到 13 KB/s —— 此时 16 KB/s 会把**全部连接**判成慢，
        /// 触发重连风暴。实测 2 任务 378 连接只有 4.85 MB/s，砍到 256 反而 7.07 MB/s。
        /// 所以 UC 的绝对下限要降到 8 KB/s，只抓真正的半死连接。</item>
        /// <item><b>阿里</b>：单 IP 约 2.5~2.7 MB/s。64 路摊下来每路 40 KB/s，
        /// 但服务端抖动时能掉到 10 KB/s —— 同样要降到 8 KB/s，
        /// 否则「整体限速」判定还没触发，看门狗就已经先把连接全掐了。</item>
        /// <item><b>迅雷</b>：单 IP 并发封 16，单连接实测 60~800 KB/s。保持 16 KB/s。</item>
        /// </list>
        /// <para>
        /// 注意：这只是**绝对下限**。真正生效的阈值 = <c>max(本值, 平均单连接速度 × 0.5)</c>，
        /// 相对阈值负责抓「掉队的个别连接」，绝对下限只负责抓「彻底半死的连接」。
        /// </para>
        /// </summary>
        public long SlowFloorBps { get; set; }

        /// <summary>
        /// 续传上下文（可选）。由 UI 层在创建任务时填好，用于把该任务写进
        /// 「未完成任务」持久化记录，使程序重启后能**不依赖界面上下文**地重取直链续传。
        /// 为什么放在 Job 上而不是让 UI 自己拼：UI 在写 pending 时只有 <c>TaskItem</c>，
        /// 而这些字段（fid/token/分享上下文/相对目录）在下载链路里就只存在于创建那一刻，
        /// 挂在 Job 上最不容易漏传。
        /// </summary>
        public PendingInfo Pending { get; set; }

        /// <summary>
        /// 为 true 时，这个任务**不会**被写进「未完成任务」持久化记录
        /// （重启后不会提示续传）。更新包的下载用它 —— 跨重启续传更新包没有意义
        /// （要重新查版本、重新取链），且避免 Pending 信息残缺导致续传界面出错。
        /// </summary>
        public bool SkipPersist { get; set; }

        /// <summary>
        /// 🚨 2026-11-07：用户右键「删除并移除」时置 true。
        /// 取消流程读到它会**跳过写 .geziresume 并主动清一次**，
        /// 否则「取消 → 写快照」与「删除线程删快照」形成竞态，文件被反复写回来
        /// （实测：删完又冒出「已暂停」、续传命中 177 片）。
        /// 默认 false = 普通取消/暂停，行为逐字不变。
        /// </summary>
        public volatile bool DeleteAndRemoveRequested;

        public CancellationTokenSource Cancel { get; } = new CancellationTokenSource();
        public PauseToken Pause { get; } = new PauseToken();

        public void CancelJob() { try { Cancel.Cancel(); } catch { /* 取消令牌的回调由外部注册，任一回调抛异常都会让 Cancel 抛 AggregateException；取消已经生效，不能因此让删除流程失败。 */ } }
        public void PauseJob() => Pause.Pause();
        public void ResumeJob() => Pause.Resume();
    }

    /// <summary>
    /// 一个下载任务的「续传上下文」—— 让任务能在程序重启后被重新取链并续下。
    /// <para>
    /// 除 <see cref="Dest"/> 外的字段都用于**重新申请直链**（旧链带时效签名，必已失效）。
    /// 分享模式下缺 <see cref="Token"/> / <see cref="PwdId"/> / <see cref="Stoken"/>
    /// 就无法重取（例如免转存/游客直链任务），此时 <see cref="CanResume"/> 为 false。
    /// </para>
    /// </summary>
    public class PendingInfo
    {
        /// <summary>分享的 pwd_id（分享模式才有）。</summary>
        public string PwdId { get; set; }
        /// <summary>分享的 stoken（分享模式才有）。</summary>
        public string Stoken { get; set; }
        /// <summary>提取码；无码为空。</summary>
        public string Passcode { get; set; }
        /// <summary>网盘文件 fid（所有模式都有）。</summary>
        public string Fid { get; set; }
        /// <summary>分享内文件的 share fid token（分享模式才有）。</summary>
        public string Token { get; set; }
        /// <summary>是否来自分享（否则为"我的网盘"）。</summary>
        public bool FromShare { get; set; }

        /// <summary>
        /// 来源网盘（0 = 夸克）。续传时据此选客户端：
        /// 拿夸克客户端去请求 UC/阿里/迅雷必然失败，所以这个字段必须随任务持久化。
        /// </summary>
        public int PanKind { get; set; }

        /// <summary>
        /// 这条任务属于**哪个账号**的指纹（见 <c>AccountStore.StableCookieFingerprint</c>）。
        /// <para>
        /// 🚨 2026-11-14：同一家网盘可以有多个账号，而 <see cref="PanKind"/> 只区分网盘。
        /// 续传原本用"当前这一家的当前账号"去取链 —— 换成同网盘的另一个账号续传旧任务时，
        /// 会拿新账号的凭证去取旧账号的文件（取不到，或者取到别的账号里的同名文件）。
        /// 空串 = 老任务/未知，此时不校验（保持旧行为，不能把老任务判死）。
        /// </para>
        /// </summary>
        public string AccountTag { get; set; }
        /// <summary>相对目录（含尾部分隔符时也算合法），用于重建目标路径。</summary>
        public string RelDir { get; set; }
        /// <summary>分享进入目录 fid（带 fid 的分享链接才有意义，普通分享是 "0"）。
        /// 自动重解析分享时的起点。</summary>
        public string StartFid { get; set; }
        /// <summary>
        /// 文件在分享内的完整相对目录（相对 <see cref="StartFid"/>）。
        /// 仅供重解析分享定位文件；本地路径仍看 <see cref="RelDir"/>。
        /// </summary>
        public string ShareRelDir { get; set; }
        /// <summary>目标文件完整路径。</summary>
        public string Dest { get; set; }
        /// <summary>文件总大小（0 = 未知）。</summary>
        public long Size { get; set; }

        /// <summary>内容哈希；跨重启续传后仍用同一组期望值校验。</summary>
        public string Md5 { get; set; }
        public string Sha1 { get; set; }
        public string Sha256 { get; set; }

        /// <summary>
        /// 原始分享链接（完整 URL）。
        /// <para>
        /// 🚨 2026-11-03：续传的「百分百兜底」—— PwdId / stoken 都会过期或丢失，
        /// 但只要还有原始链接，就能重新解析分享拿全套新凭证。
        /// </para>
        /// </summary>
        public string ShareUrl { get; set; }

        /// <summary>转存后的文件 fid（「转存→取直链」时取链要用这个）。</summary>
        public string SavedFid { get; set; }

        /// <summary>
        /// 是否具备重取链所需的全部信息。
        /// <para>
        /// 🚨 2026-11-03：改成**委托给 ResumePolicy**，不再自己写一份。
        /// 原来这里和 <c>HistoryStore.PendingTask.CanResume</c> 各有一份判据，
        /// 而这份**没算阿里/迅雷**（它们的分享任务天然没有 PwdId/Stoken）→
        /// 同一个任务在引擎侧判「不可续传」、在界面侧判「可续传」，自相矛盾。
        /// 判据只许有一份实现。
        /// </para>
        /// </summary>
        public bool CanResume
        {
            get
            {
                return GeZi.Core.Models.ResumePolicy.CanResume(
                    Dest, Fid, FromShare, Token, PwdId, Stoken, PanKind);
            }
        }
    }
}

namespace GeZi.DownloadEngine.Models
{
    /// <summary>
    /// HTTP/2 通道的开关。刻意用环境变量而不是设置项：
    /// 阶段 3 的灰度比对需要「同一个 exe、两种通道」来回切，
    /// 环境变量最省事，也不用为一个还没定论的开关改设置页。
    /// 定论之后再决定是常开、还是做成设置项。
    /// </summary>
    public static class H2Switch
    {
        private static readonly string _env =
            Environment.GetEnvironmentVariable("GEZI_H2");

        /// <summary>
        /// 配置文件的默认值，由宿主（<c>MainWindow</c>）在加载设置后注入。
        /// 环境变量没设时用它决定走哪条通道。
        /// </summary>
        public static bool ConfiguredDefault { get; set; }

        /// <summary>
        /// 环境变量 <c>GEZI_H2</c> 显式给了 1/0 就听它的（方便同一个 exe 来回对比），
        /// 否则用配置文件里的默认值。
        ///
        /// <para>
        /// 2026-11-21 改：原来是「只有环境变量能开」。结果用户自己双击启动就是 h1，
        /// 只有跑特定脚本才是 h2 —— 日志里同一份配置出现两种通道，
        /// 排查时根本分不清哪一轮跑的是什么。现在默认值进配置文件，双击就生效。
        /// </para>
        /// </summary>
        public static bool Enabled
        {
            get
            {
                if (string.Equals(_env, "1", StringComparison.Ordinal)) return true;
                if (string.Equals(_env, "0", StringComparison.Ordinal)) return false;
                return ConfiguredDefault;
            }
        }
    }
}
