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
using System.IO;
using System.Xml.Serialization;
using GeZi.Core.Support;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

using GeZi.Services;
namespace GeZi
{
    public class AppSettings
    {
        /// <summary>
        /// 单任务下载线程数（= 单文件最大并发连接）。默认 64，与 Python Flet 版一致
        /// （core 的 DOWNLOAD_THREADS 也是 64）。上限见 ChunkSplitter.MaxRealConcurrency。
        /// </summary>
        /// <summary>
        /// 单文件并发连接数。
        /// 依据 `docs/CDN并发阈值-实测.md` 的实测拐点：
        /// ```
        ///  并发  总速中位    单连接速
        ///   64   4.00 MB/s   64.0 KB/s
        ///  128   7.98 MB/s   63.8 KB/s
        ///  256  13.94 MB/s   55.7 KB/s   ← 拐点，最快
        ///  512  13.31 MB/s   27.1 KB/s   ← 反而降（连接互相争抢，谁都涨不起来）
        /// ```
        /// 夸克 CDN **按连接限速**（单连接 ~64KB/s），所以加连接线性有效；
        /// 但 256 以上开始出现争抢（TCP 慢启动叠加 + 服务端反制），**不是越高越好**。
        /// ⚠️ 默认值只影响新用户；老配置里已有的值不会被覆盖。
        /// <para>
        /// 🚨 2026-11-07 语义降级：设置页的**全局并发下拉已删除**，本字段不再是
        /// "当前生效并发数"，而是「四家网盘都没有单独配置时的**回落基准**」。
        /// 各网盘真正生效的值走 <c>MainWindow.ThreadsFor(PanKind)</c>
        /// （per-pan 覆盖值 → 回落各家的硬编码默认值 → 再与各家服务端上限取 min）。
        /// <para>
        /// ⚠️ 2026-12-04 核实：<c>DefaultThreadsFor</c> 已经是四家硬编码默认值
        /// （2026-11-07 那次改造的产物），**本字段现在没有任何真实读取点**，
        /// 只剩 XmlSerializer 的兼容价值。别再照这句话去找读取点。
        /// </para>
        /// </para>
        /// <para>
        /// ⚠️ **字段必须保留，不能删**：老 <c>GeZi.config.xml</c> 已存过该值，
        /// 物理删除会让 <c>XmlSerializer</c> 反序列化抛异常 → 用户设置与登录态全丢。
        /// 同理 <c>MainWindow.ApplySettings</c> 里**不许再回写本字段**
        /// （回写会把"当前生效值"固化成基准，导致 per-pan 调高永远被压回）。
        /// </para>
        /// </summary>
        public int Threads { get; set; } = 256;

        /// <summary>
        /// 速度档位（设置页「网络与下载」卡片标题右侧的三档滑块）。
        /// <para>
        /// 0 = 标准（滑块白色，单文件最多 512 条连接）<br/>
        /// 1 = 输出（滑块金色，单文件最多 1024 条连接）<br/>
        /// 2 = 超载（滑块红色，单文件最多 3000 条连接）
        /// <para>
        /// ⚠️ 2026-12-04 更正：这里原来写 2048 / 4096，与
        /// <c>GeZi.Core.Support.SpeedTier.Ceiling</c> 的实际值（512 / 1024 / 3000）不符 ——
        /// 2026-11-08 用户拍板 3000 后这段注释没跟着改。以 <c>SpeedTier</c> 为准。
        /// </para>
        /// </para>
        /// <para>
        /// 🚨 语义是「**天花板**」不是「预设值」：改档位只决定用户最多能选到多少，
        /// 不会自动改四家网盘已经配好的值；但切到更低档时，已配的超额值会被夹下来
        /// （否则就成了「界面能选、代码却夹不到」的假承诺）。
        /// </para>
        /// <para>
        /// ⚠️ 默认 0 = 标准，与升级前「最高 512」的行为**完全一致**，老配置反序列化缺该字段也得 0。
        /// </para>
        /// </summary>
        public int SpeedTier { get; set; } = 0;

        // ---- 2026-11-05：四网盘各自的并发连接数 ----
        // 0 = 未单独配置 → 回落 Threads（上面的回落基准）。这样老配置里没有这四个字段时
        // 反序列化得 0，行为与升级前**完全一致**，不会一升级就变慢。
        // 非 0 时由 MainWindow.ThreadsFor(kind) 取用，并且仍会与服务端硬上限取 min
        // （迅雷 16 / 阿里 64 / UC 256 是实测阈值，不让用户配到自毁）。
        public int ThreadsQuark { get; set; } = 0;
        public int ThreadsUc { get; set; } = 0;
        public int ThreadsAliyun { get; set; } = 0;
        public int ThreadsXunlei { get; set; } = 0;

        /// <summary>
        /// 目标在<b>机械盘</b>时的连接数上限（= 同时进行的 Range 请求数）。
        /// <para>
        /// 为什么机械盘要单独限：随机写的代价是磁头寻道（约 10 ms/次），
        /// 512 条连接各写各的偏移 = 每秒上千次寻道，磁盘根本跟不上。
        /// 所以机械盘上「并发越低越快」，与固态盘完全相反。
        /// </para>
        /// <para>
        /// <b>默认 128</b>（2026-10-25 从 32 上调）：原来 32 是按「64 包 / 16 MB 批次」
        /// 推算的保守值，后来机械盘的写合并批次放大到 512 包 / 64 MB，
        /// 32 路会把网络饿死（夸克单连接约 51 KB/s，32 路只有 1.6 MB/s）。
        /// 重算后 128 路 + 64 MB 批次约能到 12~25 MB/s，寻道压力仍可控。
        /// </para>
        /// <para>用户可以自己调：设置页「机械盘连接上限」。调低更护盘，调高更快。</para>
        /// </summary>
        /// <summary>
        /// 机械盘（HDD）并发上限。默认 32（2026-12-04 用户拍板，原为 128）。
        /// <para>
        /// 为什么 32：HDD 的瓶颈是随机寻道而不是带宽，128 路并发会让磁头来回奔波，
        /// 实测经验值是 32 路左右到顶（≈60 MB/s），再高掉速。SSD 不受这个字段影响。
        /// </para>
        /// </summary>
        public int HddMaxConcurrency { get; set; } = 32;

        /// <summary>
        /// 每个 host 最多开几条 HTTP/2 连接（默认 48，与引擎侧的既有常量一致）。
        /// 0 表示未配置（老配置文件）—— 归一化时补默认值，不能让 0 变成「一条都不开」。
        /// </summary>
        public int H2MaxConnections { get; set; } = 48;

        public int ConcurrentTasks { get; set; } = 3;
        public string OutDir { get; set; } = "";
        /// <summary>
        /// 上一次因为「目录不可写」被临时降级时，用户原本选的目录。
        /// 下次启动若它已恢复可写，就自动切回去（T03）。
        /// </summary>
        public string OutDirFallbackFrom { get; set; } = "";
        public bool AutoClean { get; set; } = true;

        /// <summary>
        /// 是否隐藏左下角的小贴士（2026-12-06）。
        /// 用户在贴士右侧点 ✕ 后置 true 并落盘 —— 提示可以一次性关掉，不再打扰。
        /// </summary>
        public bool TipsHidden { get; set; }

        /// <summary>
        /// 全场总速上限（KB/s）。0 = 不限速。
        /// <para>
        /// 2026-11-21 新增：用户报「开高线程下载时家里其他设备都卡」。
        /// 那是出口带宽被吃满，不是连接数问题 —— 减连接只会降速，不会让其他设备变快。
        /// 这里给一个显式总速上限，把下载的出口流量压到用户能接受的水平。
        /// </para>
        /// <para>
        /// ⚠️ 默认 0（不限）与升级前行为完全一致，老配置反序列化缺该字段也得 0。
        /// </para>
        /// </summary>
        public int MaxTotalSpeedKb { get; set; } = 0;

        /// <summary>
        /// 严格校验（下载完成后全量哈希比对）。默认 <c>false</c> = 快速校验：
        /// 四家网盘统一只做「分片覆盖 + 长度校验」（毫秒级），不跑全量哈希、不跑网络抽样。
        /// <para>
        /// 置 <c>true</c> 恢复旧行为：UC/阿里/迅雷跑全量 SHA-256，夸克跑「分片覆盖 + 4 段抽样」。
        /// 保留这个开关是因为「长度对内容错」的极端场景只有全量哈希/抽样能抓（用户已知情其代价）。
        /// </para>
        /// </summary>
        public bool StrictVerify { get; set; } = false;

        /// <summary>
        /// 大文件一次取几条直链存进池子（≥200 MB 才生效），默认 3。
        ///
        /// <para>
        /// 换链能拿到新的突发窗口（实测服务端给一条新直链的高速期只有 20~40 秒），
        /// 但每次换链都重新取链会被夸克 <c>23018</c>「取链频率过快」风控盯上。
        /// 一次取 N 条存池、换链时切池内下一条，就能把取链次数降到 1/N。
        /// </para>
        /// <para>
        /// 设 1 或 0 = 关闭（走原来的单链自愈）。环境变量 <c>GEZI_ALT_LINKS</c> 优先于这里，
        /// 方便临时试参数而不用改配置文件。
        /// </para>
        /// <para>
        /// ⚠️ 如果服务端对同一 fid 短时间内只回同一条签名，池子建不起来（去重后不足 2 条），
        /// 程序会自动退回单链并且**本轮不再重试** —— 不会为了凑数反复打取链接口。
        /// </para>
        /// </summary>
        public int AltLinks { get; set; } = 1;

        /// <summary>
        /// 用户是否动过「链接池换链加速」开关。
        /// <para>
        /// 🚨 2026-12-05：链接池改成**默认关**（用户拍板）。老配置里已经被写成 3，
        /// 不能直接当成"用户选了开"—— 所以用这个标记区分「老默认」与「用户主动开」：
        /// 没标记的一律按关处理（AltLinks=1），用户拨开关时才置 true。
        /// </para>
        /// </summary>
        public bool LinkPoolConfigured { get; set; }

        /// <summary>
        /// 走 HTTP/2 通道（默认开）。环境变量 <c>GEZI_H2=0</c> 可临时强制退回 h1 做对比。
        ///
        /// <para>
        /// 2026-11-21 之前这个开关只在环境变量里，双击启动的程序永远走 h1。
        /// 用户坚持 h2 路线，所以默认值搬进配置文件，双击即生效。
        /// </para>
        /// </summary>
        public bool UseH2 { get; set; } = true;

        /// <summary>
        /// 【已废弃，仅保留字段兼容旧配置】「未完成」入口静音标志（2026-11-03 引入，2026-11-04 废弃）。
        /// <para>
        /// 🚨🚨 2026-11-04 用户第二次报同一个问题：
        /// 「当我在续传界面点击稍后再说，我在任务界面的右边没有显示未完成」。
        /// 根因就是这两个字段 —— 我 11-03 为了修「点了稍后再说图标还挂着」，
        /// 加了「静音」把入口整个藏起来；11-04 又加了指纹比对想让它「有新任务才恢复」，
        /// 结果变成 **只要记录没变，入口永远不显示**，用户再也回不到续传界面。
        /// </para>
        /// <para>
        /// ⇒ 正确语义（用户明确要求）：**「稍后再说」= 这次先不续，但入口必须留着**，
        ///   随时能点回去续。所以静音机制整体废弃，<c>RefreshPendingEntry</c>
        ///   恢复成「有条数就显示」。
        /// </para>
        /// <para>
        /// ⚠️ **字段不能物理删除**：旧 <c>GeZi.config.xml</c> 里可能已经存了
        /// <c>true</c>，<c>XmlSerializer</c> 遇到不认识的成员会直接忽略（不会抛异常），
        /// 但留着字段更保险 —— 万一以后有人想「恢复静音」，知道它为什么被废弃。
        /// </para>
        /// </summary>
        [System.Obsolete("2026-11-04 废弃：静音会让「未完成」入口永久消失，改用「有条数就显示」。", false)]
        public bool PendingReminderMuted { get; set; }

        /// <summary>【已废弃，仅保留字段兼容旧配置】见 <see cref="PendingReminderMuted"/>。</summary>
        [System.Obsolete("2026-11-04 废弃，同 PendingReminderMuted。", false)]
        public string PendingMutedSignature { get; set; }

        /// <summary>
        /// 是否跟随 Windows 系统代理（2026-10-11 新增）。默认 **false = 直连**。
        /// 程序历来强制直连（理由见 <see cref="NetworkOptions"/>：
        /// 本机代理软件会把夸克接口劫持到 127.0.0.1；代理会改变 TLS ClientHello
        /// 指纹，而 pan.quark.cn 的 WAF 对指纹敏感）。但"必须经代理才能上网"的
        /// 环境（公司网络、只放行代理出口的校园网）里，直连等于程序完全不可用 ——
        /// 所以补一个**显式开关**，把此前那句没有实现的 "UseSystemProxy" 注释做成真功能。
        /// ⚠️ **零回归**：`XmlSerializer` 反序列化**不执行字段初始化器**，老配置里
        ///    没有这个节点时读到 `default(bool)` = false = 直连，与升级前行为一致。
        /// ⚠️ 开关只影响**此后新建**的连接：改完要新建下载任务 / 重新登录才生效
        ///    （在途请求用的还是旧 handler）。
        /// </summary>
        public bool UseSystemProxy { get; set; }

        /// <summary>
        /// 分片/续传元数据的根目录。留空 = 与目标文件同级（`{目标}.qparts`），即原有行为。
        /// 移植自 Python Flet 版的 part_dir：可把分片集中到另一块盘（如 SSD）。
        /// </summary>
        public string PartsRoot { get; set; } = "";

        /// <summary>
        /// 落盘方式：<b>-1 = 自动</b>，0 = 顺序写，1 = 共写。
        /// 存 int 而不是枚举，理由同 ActivePanKind：将来枚举增删值不会让整份配置反序列化失败。
        ///
        /// <para><b>2026-11-22：顺序写已下架，产品恒走共写</b>（见
        /// <see cref="GeZi.DownloadEngine.Storage.DiskMedia.StorageModeForPath"/>）。
        /// 这个字段与 <see cref="StorageModeExplicit"/> 只为兼容老配置而保留：
        /// 读到什么都原样留着，不参与任何决策，也不改用户磁盘上的旧值。</para>
        /// <para>恢复顺序写时：把 StorageModeForPath 改回 AutoModeForPath，再恢复设置页单选。</para>
        /// <para><b>2026-10-24 起固定为 1（共写 + 16 MB 写合并）</b>，不再由用户选择。
        /// 预分配 + 多连接各写最终偏移 + 批量排序刷盘 = 没有合并阶段，
        /// 固态盘与机械盘走同一套（机械盘的寻道代价由写合并窗口压到每 16 MB 2~4 段）。</para>
        /// <para>字段保留只为兼容老配置文件：读到 -1（旧的「自动」）或 0（旧的「顺序写」）
        /// 都不再改变行为，调度器恒走共写。<see cref="GeZi.DownloadEngine.Storage.SequentialFileStorage"/>
        /// 实现保留作兜底，但不再自动选用。</para>
        /// <para>
        /// 🚨 2026-10-28 兼容性修复：这个字段原来是枚举 <c>WriteMode</c>，
        /// 老配置里存的是枚举**名字**（如 <c>&lt;StorageMode&gt;SharedFile&lt;/StorageMode&gt;</c>）。
        /// 后来枚举被物理删除、字段改成 <c>int</c> —— 于是老用户升级后
        /// <c>XmlSerializer</c> 在解析这一行时直接抛 <c>InvalidOperationException</c>，
        /// 而 <c>LoadCore</c> 的 catch 会把它吞掉并返回一份**全默认**的设置：
        /// 用户所有设置归零、9 个网盘凭证全变空串，随后任意一次保存又把默认值写回磁盘
        /// （配置文件没有 .bak，救不回来）。
        /// </para>
        /// <para>
        /// 现在序列化面上暴露的是字符串 <see cref="StorageModeText"/>，
        /// 数字与老的枚举名都能读进来，未知值一律当作 2（自动，按介质选）。
        /// 对外的 <see cref="StorageMode"/> 仍然是 int，调用方无需改动。
        /// </para>
        /// </summary>
        [XmlIgnore]
        public int StorageMode { get; set; } = 2;

        /// <summary>
        /// 用户有没有**亲手点过**落盘方式（历史字段）。
        ///
        /// <para>2026-11-22 顺序写下架后，产品里已经没有「落盘方式」这个选项，
        /// 本字段与 <see cref="EffectiveStorageMode"/> 都只保留给老配置兼容与将来恢复用，
        /// <b>不再有任何代码读它做决策</b>。</para>
        /// </summary>
        public bool StorageModeExplicit { get; set; }

        /// <summary>
        /// 历史值：0 = 顺序写，1 = 共写，2 = 自动。
        /// <para>2026-11-22 起产品恒走共写（<c>DiskMedia.StorageModeForPath</c>），
        /// 本属性只留给以后恢复顺序写时使用，当前没有任何调用方。</para>
        /// </summary>
        [XmlIgnore]
        public int EffectiveStorageMode
        {
            get { return StorageModeExplicit ? StorageMode : 2; }
        }

        /// <summary>
        /// <see cref="StorageMode"/> 的序列化载体（映射到 XML 元素 <c>StorageMode</c>）。
        /// 只为了让老配置里的枚举名字（<c>SharedFile</c> / <c>Sequential</c> / …）
        /// 不再炸掉整份配置。写出去永远是数字。
        /// </summary>
        [XmlElement("StorageMode")]
        public string StorageModeText
        {
            get { return StorageMode.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            set { StorageMode = ParseStorageMode(value); }
        }

        /// <summary>
        /// 把配置里的落盘方式文本解析成 int。
        /// <para>
        /// 数字直接认；老枚举名按语义归类；认不出的一律回落到 1（当前的固定行为），
        /// <b>绝不抛异常</b> —— 这个函数存在的意义就是让一份老配置不要毁掉其他所有字段。
        /// </para>
        /// </summary>
        private static int ParseStorageMode(string raw)
        {
            // 🚨 2026-11-07：用户明确「不要顺序写了」。
            //    归一逻辑抽到 Core 的纯函数（可自检）：所有旧值（0 / -1 / Sequential / Auto / 未知）
            //    一律落到共写(1)，绝不抛异常 —— 这个函数就是为了防止一份老配置毁掉其他字段。
            return GeZi.Core.Support.DownloadSizing.NormalizeStorageMode(raw);
        }

        /// <summary>
        /// 曾经用过的分片根目录清单（最多 <see cref="PartsDirsMax"/> 个，最近使用的在末尾）。
        /// 移植自 Python Flet 版的 `part_dirs_known`。存在的理由很实际：
        /// 用户改过「默认分片位置」之后，**旧目录里的残留分片既扫不到、也没入口去清**，
        /// 只能一直烂在磁盘上（"分片根本没删掉"就是这么来的）。
        /// 记住历史目录后，清理/统计时可以把这些位置的残留一并处理。
        /// </summary>
        public List<string> PartsDirsKnown { get; set; } = new List<string>();

        /// <summary>历史分片目录清单的长度上限（与 Python 版一致）。</summary>
        public const int PartsDirsMax = 20;

        /// <summary>
        /// 登录 Cookie。内存里始终是明文（供 QuarkClient 使用），
        /// 序列化到磁盘时由 Save/Load 做 DPAPI 加解密，字段本身不感知。
        /// </summary>
        public string Cookie { get; set; } = "";

        // ---------------- 多网盘凭证 ----------------
        // 这三个与夸克 Cookie 一样：内存明文，落盘时由 Save/Load 统一 DPAPI 加密。
        // 放在 AppSettings 而不是账号表里，是因为它们还没有扫码登录流程，
        // 只能由用户手动粘贴 —— 单账号足够，多账号等有了登录方式再说。

        /// <summary>UC 网盘登录 Cookie（需含 __puus）。</summary>
        public string UcCookie { get; set; } = "";

        /// <summary>
        /// 当前启用的是哪个网盘的账号（<c>PanKind</c> 的整数值：0 夸克、1 UC）。
        /// <para>
        /// 存成 int 而不是枚举，是为了让配置文件在"将来枚举增删"时不会因为
        /// 反序列化失败而整份作废 —— 旧版本读到不认识的值会落到默认值。
        /// </para>
        /// <para>
        /// 只有夸克和 UC 会用到这里：两者同属 ucpro 后端，账号可以互相切换；
        /// 阿里/迅雷的凭证是另一种形态（refresh_token / pan_token），不走这条。
        /// </para>
        /// </summary>
        public int ActivePanKind { get; set; } = 0;

        /// <summary>
        /// **上次浏览的是哪家网盘**（只影响启动时先打开哪一家）。
        /// <para>
        /// 🚨🚨 与 <see cref="ActivePanKind"/> 是两件事，别合并：
        /// <list type="bullet">
        /// <item><see cref="ActivePanKind"/> = 「我是以谁的身份登录的」，只由**登录动作**写入；</item>
        /// <item><see cref="LastBrowsePanKind"/> = 「我最后在看哪一家」，由**浏览/切换页签**写入。</item>
        /// </list>
        /// 合并回去就会重演 2026-10-25 用户骂过的问题
        /// （「每次在我的网盘里选择不同的网盘为什么会影响我的账号登录」）。
        /// </para>
        /// <para>
        /// 为什么必须单独加这个字段：原来启动只读 <see cref="ActivePanKind"/>，
        /// 而用户在「我的网盘」里点页签走的是**浏览快路径**，压根不写配置，
        /// 于是「选回夸克 → 重启又跳迅雷」反复出现 —— 记忆从来没被更新过。
        /// </para>
        /// <para>
        /// 默认 -1 = 还没记过（首次升级的用户），此时退回按
        /// <see cref="ActivePanKind"/> 的旧逻辑走，保证升级行为不变。
        /// </para>
        /// </summary>
        public int LastBrowsePanKind { get; set; } = -1;

        /// <summary>阿里云盘 refresh_token。</summary>
        public string AliyunRefreshToken { get; set; } = "";

        /// <summary>
        /// 阿里云盘短期 access_token（网页登录只给这个时使用）。
        /// <para>
        /// 与 <see cref="AliyunRefreshToken"/> 互斥：有 refresh_token 时它为空。
        /// 单独存一份是因为阿里新版网页的 sessionStorage 里只有 access_token，
        /// 没有它就只能让用户每次重启都重新登录。
        /// </para>
        /// </summary>
        public string AliyunAccessToken { get; set; } = "";

        /// <summary>迅雷云盘 pan_token（Authorization: Bearer 后面的那段）。</summary>
        public string XunleiPanToken { get; set; } = "";

        /// <summary>
        /// 阿里云盘设备 ID（32 hex）。
        /// <para>
        /// 阿里新版要求「设备会话签名」才能列目录/查容量，而设备身份必须稳定 ——
        /// 每次重启都换新设备会被官网「登录设备」列表堆满，也可能触发风控。
        /// 与 <see cref="AliyunDevicePrivateKey"/> 成对保存，走 DPAPI 加密。
        /// </para>
        /// </summary>
        public string AliyunDeviceId { get; set; } = "";

        /// <summary>阿里云盘设备私钥（64 hex secp256k1），与 <see cref="AliyunDeviceId"/> 成对。</summary>
        public string AliyunDevicePrivateKey { get; set; } = "";

        /// <summary>
        /// 阿里云盘的账号 id（<c>/v2/user/get</c> 的 <c>user_id</c>），登录/校验成功时写入。
        /// <para>
        /// 用途是**账号身份**：昵称会重名、会被改，设备号换机器就变，
        /// 只有这个 id 能稳定回答「是不是同一个人」。账号档案与续传校验都用它。
        /// 不是秘密（公开的账号标识），明文保存。
        /// </para>
        /// </summary>
        public string AliyunUserId { get; set; } = "";

        /// <summary>迅雷云盘的极验验证码 token（x-captcha-token），会过期，属于临时值。</summary>
        public string XunleiCaptchaToken { get; set; } = "";

        /// <summary>
        /// 迅雷云盘 refresh_token（账号登录才有）。
        /// <para>
        /// 账号登录（手机号 + 短信）走安卓客户端协议，同时返回 refresh_token，
        /// 可以长期换新的 access_token。走 DPAPI 加密保存。
        /// </para>
        /// </summary>
        public string XunleiRefreshToken { get; set; } = "";

        /// <summary>
        /// 迅雷云盘 refresh_token（**网页登录**那套，扫码 / 网页里登录得到的）。
        /// <para>
        /// 与 <see cref="XunleiRefreshToken"/> 分开存：两者属于不同的 OAuth 客户端，
        /// 网页 token 只能用网页 client_id 刷新，且刷新请求的形态也不同
        /// （JSON body + 桌面 UA + Origin/Referer，不带 client_secret）。
        /// 混用会被服务端直接拒绝。走 DPAPI 加密保存。
        /// </para>
        /// </summary>
        public string XunleiWebRefreshToken { get; set; } = "";

        /// <summary>
        /// 迅雷续期**连续被服务端拒绝（HTTP 400 / invalid_grant）的次数**。
        /// <para>
        /// 🚨 2026-12-04（T35）：refresh_token 被吊销后，每次启动都会再试一次，
        /// 用户看到的是「登录态无效」反复出现却永远修不好；而日志里每次都是同一条 400。
        /// 连续 2 次 400 就认定这条吊销了，停止自动重试，明确告诉用户「必须重新扫码」。
        /// 登录成功 / 续期成功时归零。
        /// </para>
        /// </summary>
        public int XunleiRefreshFailStreak { get; set; }

        /// <summary>
        /// 网页登录的子账号标识（localStorage 的 <c>current_sub</c>）。
        /// <para>
        /// 多账号时网页把登录态写在 <c>credentials_&lt;clientId&gt;@&lt;sub&gt;</c> 下，
        /// 记住它能保证下次读到的还是同一个账号。不是秘密，明文保存。
        /// </para>
        /// </summary>
        public string XunleiWebSub { get; set; } = "";

        /// <summary>
        /// 网页登录的设备标识（来自 Cookie 里的 <c>deviceid</c>）。
        /// <para>
        /// 刷新网页令牌时要作为 <c>X-Device-Id</c> 原样带上；
        /// 与 <see cref="XunleiDeviceId"/>（账号登录那套）不是同一个值。明文保存。
        /// </para>
        /// </summary>
        public string XunleiWebDeviceId { get; set; } = "";

        /// <summary>
        /// 迅雷账号登录用的设备标识（32 hex）。
        /// <para>
        /// 必须稳定复用 —— 它参与 <c>devicesign</c> 与 <c>captcha_sign</c> 的计算，
        /// 每次登录都换新设备会被服务端判定为异常设备。
        /// </para>
        /// </summary>
        public string XunleiDeviceId { get; set; } = "";

        public string Who { get; set; } = "";

        /// <summary>
        /// <see cref="Who"/> / <see cref="AvatarUrl"/> 这两项缓存**属于哪个账号**（账号稳定 uid）。
        /// <para>
        /// 为什么不用 Cookie 判断：Cookie 里的 <c>__puus</c> 约 3 小时刷新一次，
        /// 每次刷新整串都变。早先的缓存判据是 <c>_settings.Cookie == cookie</c>，
        /// 于是「切到另一个账号再切回来」几乎必然对不上 → 每次都要起 Python 桥
        /// 重新抓昵称头像（进程启动 + TLS 握手 5~6 秒）—— 这正是用户反馈
        /// 「一切换到夸克就特别慢」的主要来源。
        /// 换成稳定的 uid 之后，同一账号反复切换直接命中缓存，不再起进程。
        /// </para>
        /// </summary>
        public string WhoAccountKey { get; set; } = "";

        /// <summary>
        /// 账号头像 URL（登录时从 account/info 探测到的）。
        /// 留空 = 拿不到 → 界面回退到"昵称首字"头像。
        /// 头像链接可能带时效，每次登录/启动校验都会重新探测覆盖。
        /// </summary>
        public string AvatarUrl { get; set; } = "";

        /// <summary>
        /// **当前登录账号的档案 Key**（对应 accounts/{key}.xml 的文件名）。
        /// </summary>
        /// <remarks>
        /// 用来判断"账号列表里哪一行是当前账号"。
        /// 原来是用**整串 Cookie 做字符串比较**（`acc.Cookie == _panAccount.Client.CookieStr`），
        /// 但运行时 Cookie 会被重建/刷新（顺序、条目都可能变），所以永远比不中 ——
        /// 表现为「正在登录的那个账号，它的『切换』按钮居然还是可点的」（用户反馈）。
        /// 存 Key 就没有这个问题：Key 是夸克返回的 uid，稳定不变。
        /// </remarks>
        public string CurrentAccountKey { get; set; } = "";

        /// <summary>
        /// 点主窗口「关闭」按钮时的行为。见 <see cref="CloseAction"/>。
        /// </summary>
        /// <remarks>
        /// 用户要求：「第一次时会询问用户，然后可以选择最小化托盘
        /// 或者是直接关闭程序，并且在这个弹窗的右下角可以勾选此后不再提示，在设置中可以修改」。
        /// ⚠️ 默认值必须是 0 = <see cref="CloseAction.Ask"/>：
        ///    XmlSerializer 反序列化**不会执行字段初始化器**，老配置文件里没有这个节点时
        ///    属性会保持 default(T) = 0 —— 正好就是"第一次要问"。
        /// </remarks>
        public CloseAction OnCloseButton { get; set; } = CloseAction.Ask;

        /// <summary>
        /// 小窗左上角坐标。⚠️ 必须配 <see cref="MiniPosSet"/> 用：
        /// XmlSerializer 反序列化不跑字段初始化器，老配置里缺这个节点时值是 0
        /// （而不是 NaN），光看 0 分不清"没摆过"还是"就摆在 (0,0)"。
        /// </summary>
        public double MiniLeft { get; set; }
        public double MiniTop { get; set; }

        /// <summary>小窗是否已经摆过位置（false = 首次打开，贴屏幕右下角）。</summary>
        public bool MiniPosSet { get; set; }

        /// <summary>
        /// 复制到剪贴板的网盘分享链接是否**自动解析**（夸克/UC/阿里/迅雷）。默认开启。
        /// 关掉后程序根本不注册剪贴板监听（见 <see cref="MainWindow"/> 的 ApplyClipboardListener），
        /// 不是"监听但忽略"—— 关闭状态下零开销，也不存在"读用户剪贴板"这件事。
        /// </summary>
        public bool ClipboardAutoParse { get; set; } = true;

        /// <summary>
        /// <see cref="ClipboardAutoParse"/> 是否已经落过盘。
        /// 🚨 XmlSerializer 反序列化**不执行字段初始化器**：
        ///   老配置文件里没有 ClipboardAutoParse 节点时，属性会保持 default(bool) = false ——
        ///   也就是"老用户升级后，自动解析默认变成关闭"，与要求（默认打开）正好相反，
        ///   而且用户会觉得"你说默认开，我什么都没动怎么是关的"。
        ///   Theme 那边靠"0 = System"绕过了同样的坑，布尔类型没有等价的取巧办法，
        ///   只能额外记一个"写过没有"的标记：没写过 → 按默认值「开」处理（见 SettingsStore.Load）。
        /// </summary>
        public bool ClipboardAutoParseSet { get; set; }

        /// <summary>
        /// 外观主题（2026-10-04 新增）。Light / Dark / System。
        /// ⚠️ 默认值必须是 0 = <see cref="AppTheme.System"/>：
        ///    XmlSerializer 反序列化**不执行字段初始化器**，老配置里没有这个节点时
        ///    属性保持 default(T) = 0。这里刻意让 0 对应 System（而不是 Light），
        ///    于是**老用户升级后自动跟随系统** —— 如果系统是浅色，观感与升级前完全一致；
        ///    系统是深色则界面跟着变深，正是"跟随系统"该有的行为。
        /// </summary>
        public AppTheme Theme { get; set; } = AppTheme.System;

        // ---------------- 检查更新（2026-10-11 新增） ----------------

        /// <summary>
        /// 上次检查更新的时刻（<see cref="DateTime.Ticks"/>，本地时间）。0 = 从没查过。
        /// 启动检查要节流 —— 每次启动都打一次接口既没意义
        /// （版本不会几分钟变一次），又会在接口失效时白白拖慢启动。
        /// </summary>
        public long UpdateLastCheckTicks { get; set; }

        /// <summary>
        /// 上次查到的最新版本号（"4.4.5"）。空/null = 目前没有待提示的更新。
        /// ⚠️ 存它是为了**红点能跨会话保持**：检查只在启动时做，而「关于」窗口是后来才打开的，
        ///    打开时不能再去查一次（会卡一下 UI），只能读这里。
        /// </summary>
        public string UpdateLatestVersion { get; set; }

        /// <summary>用户点过「忽略此版本」的版本号。与 <see cref="UpdateLatestVersion"/> 相同则不再提示。</summary>
        public string UpdateIgnoredVersion { get; set; }

        /// <summary>
        /// 🚨 2026-11-07：上次「阿里自动续期失败」的时刻（UTC Ticks），0 = 从未失败。
        /// 阿里凭证长期失效时，原来每次启动都会白开一次 WebView2 内嵌登录（50 秒超时），
        /// 与启动期的登录验证/目录加载抢 UI 线程 → 启动与切换卡顿。
        /// 失败后把冷却期持久化，重启后仍在冷却期内就直接跳过；续期成功清零。
        /// </summary>
        public long AliyunRenewFailedTicks { get; set; }

        /// <summary>
        /// 🚨 2026-11-14：上次「迅雷自动续期失败」的时刻（UTC Ticks），0 = 从未失败。
        /// 与 <see cref="AliyunRenewFailedTicks"/> 同构：迅雷的 refresh_token 是**单次有效、
        /// 用一次就轮换**的（无论成败服务端都可能作废旧值），失败后必须冷却，否则每次
        /// 四卡实测失败都白耗一次 refresh_token，把"还能救"的账号硬耗成"必须重新登录"。
        /// 失败后把冷却期持久化，重启后仍在冷却期内就直接跳过；续期成功清零。
        /// </summary>
        public long XunleiRenewFailedTicks { get; set; }
    }

    /// <summary>主窗口「关闭」按钮的行为。</summary>
    public enum CloseAction
    {
        /// <summary>弹一次询问框（默认）。用户勾了「此后不再提示」后会被改成下面两个之一。</summary>
        Ask = 0,
        /// <summary>隐藏到托盘，下载继续跑。</summary>
        MinimizeToTray = 1,
        /// <summary>直接退出程序。</summary>
        Exit = 2,
    }

    public static class SettingsStore
    {
        private static readonly XmlSerializer Ser = new XmlSerializer(typeof(AppSettings));

        /// <summary>
        /// 配置文件读写的互斥锁。
        /// 🚨 Save 走的是"写 .tmp → 删原文件 → File.Move"，
        /// 而临时文件名是固定的（<c>FilePath + ".tmp"</c>）。**两个线程同时 Save 时**：
        ///   A 写完 tmp → B 也写同一个 tmp → A 删原文件 → A 把 tmp 移走 →
        ///   B 再去移 tmp 时文件已经没了 → 抛异常 → **B 这次设置更新被静默丢弃**。
        /// 现实中确实存在并发：设置页/登录刷新在 **UI 线程** Save，而
        /// <c>RunPendingUpdateDeletesAsync</c> 里因为用了 <c>ConfigureAwait(false)</c>，
        /// 它的 Save 落在**线程池线程**上。两者一撞就可能丢设置。
        /// </summary>
        private static readonly object IoLock = new object();

        private static string _filePath;
        private static bool _loaded;

        /// <summary>
        /// 配置文件路径：优先 exe 同目录（绿色便携，数据随 U 盘走）；
        /// 同目录不可写（装在 Program Files、"受控文件夹访问" 拦截等）时
        /// 回退到 %LOCALAPPDATA%\鸽子下载\，保证任何情况下都能存住设置。
        /// </summary>
        public static string FilePath
        {
            get
            {
                if (_loaded && !string.IsNullOrEmpty(_filePath))
                    return _filePath;

                _filePath = ResolveFilePath();
                _loaded = true;
                return _filePath;
            }
        }

        private static string ResolveFilePath()
        {
            string portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GeZi.config.xml");

            // exe 同目录已经有一份配置文件 → 无条件沿用（避免老用户设置"搬家"到别处）
            try
            {
                if (File.Exists(portable))
                    return portable;
            }
            catch
            {
                // 探测便携配置失败就走下面的 IsWritable 判据，仍会选出一个可写路径
            }

            // 试着真的在 exe 同目录落一个文件，确认可写
            if (Util.IsWritable(AppDomain.CurrentDomain.BaseDirectory))
                return portable;

            string fallbackDir = Util.GetLocalAppDataDir();
            try
            {
                Directory.CreateDirectory(fallbackDir);
            }
            catch
            {
                // 建目录失败时仍返回该路径，真正写盘失败会在 Save 里记进 LastError
            }
            return Path.Combine(fallbackDir, "GeZi.config.xml");
        }

        /// <summary>上一次 Load/Save 是否踩到了异常（供 UI 提示用户设置未能持久化）。</summary>
        public static string LastError { get; private set; }

        /// <summary>读配置。加锁 —— 与 <see cref="Save"/> 共用同一个 .tmp 路径，不能并发。</summary>
        public static AppSettings Load()
        {
            lock (IoLock) { return LoadCore(); }
        }

        private static AppSettings LoadCore()
        {
            LastError = null;
            var s = new AppSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var fs = File.OpenRead(FilePath))
                    {
                        var loaded = Ser.Deserialize(fs) as AppSettings;
                        if (loaded != null)
                            s = loaded;
                    }
                }
                // 2026-12-05（用户要求）：**不再跨位置互认配置**。
                //    原来这里在便携目录没有配置时，会去读
                //    %LOCALAPPDATA%\鸽子下载\GeZi.config.xml。后果是：把包解压到一个**全新文件夹**，
                //    程序却默默继承了老配置 —— 下载目录、账号、设置全是旧的，
                //    用户以为解压出来的就是默认状态，却发现下载目录变成了旧路径。
                //    现在：没有便携配置 = 真正的首次启动，用默认值（下载目录 = 系统「下载」鸽子下载）。
                //    想带着老设置过去的用户，把旧的 GeZi.config.xml 复制到新目录即可。
                //    （exe 目录不可写时 FilePath 本身就是 %LOCALAPPDATA% 那份，不影响安装版读取。）
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                // 🚨 2026-12-05：LastError 全项目没有任何读取方 —— 只记它等于完全静默。
                //    读失败必须同时落一条 Detail，否则用户拷 GeZi.log 求助时看不到「配置读不出来」。
                GeZi.FileLog.Write(GeZi.Core.Support.LogLevel.Detail,
                    "[state] 配置文件读失败: " + ex.GetType().Name + " " + ex.Message);
                // 🚨 2026-10-28：读失败**必须先把坏文件挪走**，再降级到默认值。
                //   原来的行为是只记一句 LastError（而且全项目没人读它），
                //   然后继续用一份全新的 AppSettings —— 紧接着任意一次 Save
                //   就会用默认值把用户的配置文件整个覆盖掉：设置全丢、9 个网盘凭证全空，
                //   而配置文件没有 .bak，事后完全无法恢复。
                //   挪成 .broken-时间戳 之后，至少原件还在，用户/我们都能从里面救回 Cookie。
                TryQuarantineBrokenConfig();
            }

            // 兼容旧版明文 Cookie：解出来是明文就原样用，下次 Save 时会被自动加密
            s.Cookie = SecretProtector.Unprotect(s.Cookie);
            // 多网盘凭证同样处理：这些是「能登我账号」的东西，绝不能明文落盘。
            s.UcCookie = SecretProtector.Unprotect(s.UcCookie);
            s.AliyunRefreshToken = SecretProtector.Unprotect(s.AliyunRefreshToken);
            s.AliyunAccessToken = SecretProtector.Unprotect(s.AliyunAccessToken);
            s.XunleiPanToken = SecretProtector.Unprotect(s.XunleiPanToken);
            s.XunleiCaptchaToken = SecretProtector.Unprotect(s.XunleiCaptchaToken);
            s.XunleiRefreshToken = SecretProtector.Unprotect(s.XunleiRefreshToken);
            // 网页登录那套 refresh_token 同样是长期凭证，一样加密。
            s.XunleiWebRefreshToken = SecretProtector.Unprotect(s.XunleiWebRefreshToken);
            // 阿里设备私钥等同于「这台机器的设备身份」，能签出有效设备会话，同样加密保存。
            s.AliyunDevicePrivateKey = SecretProtector.Unprotect(s.AliyunDevicePrivateKey);
            // 并发上限与核心层的 MaxRealConcurrency 保持一致。
            // 旧配置里可能存着 512/8192 这类超出范围的值，读进来时夹到有效范围。
            // 🚨 2026-11-07：本字段已降级为「per-pan 都没配置时的回落基准」，
            //    不再直接等于"当前生效并发数"（设置页的全局下拉已删）。
            //    夹取范围仍保留，因为 ThreadsFor → DefaultThreadsFor 会读它。
            if (s.Threads <= 0) s.Threads = 256;   // 与上面 Threads 的默认值保持一致
            if (s.Threads > GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency)
                s.Threads = GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency;
            // 机械盘上限：老配置文件里没有这个字段，反序列化后是 0 —— 必须补默认值，
            // 否则会变成「机械盘 0 条连接」直接下不动。
            if (s.HddMaxConcurrency <= 0) s.HddMaxConcurrency = 32;
            if (s.HddMaxConcurrency > GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency)
                s.HddMaxConcurrency = GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency;
            // 链接池默认关：没动过开关的老配置（AltLinks 可能是旧默认 3）一律按 1 处理。
            if (!s.LinkPoolConfigured) s.AltLinks = 1;
            if (s.AltLinks < 1) s.AltLinks = 1;
            if (s.AltLinks > 5) s.AltLinks = 5;
            if (s.H2MaxConnections <= 0) s.H2MaxConnections = 48;
            if (s.H2MaxConnections > 64) s.H2MaxConnections = 64;
            if (s.H2MaxConnections < 2) s.H2MaxConnections = 2;
            if (s.ConcurrentTasks <= 0) s.ConcurrentTasks = 3;
            // 老配置（没有 ClipboardAutoParseSet 节点）→ 按默认值「开」，
            // 而不是让 default(bool) 的 false 把功能悄悄关掉。见该属性的注释。
            if (!s.ClipboardAutoParseSet) s.ClipboardAutoParse = true;
            return s;
        }

        /// <summary>
        /// 把读不动的配置文件改名留档（<c>GeZi.config.xml.broken-yyyyMMddHHmmss</c>）。
        /// <para>
        /// 目的只有一个：<b>别让下一次保存把用户的原始配置覆盖掉</b>。
        /// 读失败意味着内存里是一份全默认值，这时候任何 Save 都是破坏性的；
        /// 把原件挪走，至少 Cookie / 刷新令牌还能从里面手工救回来。
        /// </para>
        /// <para>改名本身失败也不能影响启动 —— 全程吞异常。</para>
        /// </summary>
        private static void TryQuarantineBrokenConfig()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return;
                string dest = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                // 极端情况下同一秒内重复失败：加序号，绝不覆盖已有的留档
                int n = 1;
                while (File.Exists(dest))
                {
                    dest = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + n;
                    n++;
                }
                File.Move(FilePath, dest);
                LastError = (LastError ?? "") + "；原配置已留档为 " + Path.GetFileName(dest);
            }
            catch
            {
                // 挪不动就算了，至少 LastError 里还有原始异常信息
            }
        }

        /// <summary>写配置。加锁 —— 见 <see cref="IoLock"/> 的说明（并发写会丢设置）。</summary>
        public static void Save(AppSettings s)
        {
            lock (IoLock) { SaveCore(s); }
        }

        private static void SaveCore(AppSettings s)
        {
            LastError = null;
            if (s == null)
                return;

            // 🚨 2026-12-05（Step 6）：落盘用**副本**，绝不再临时改调用方手里的对象。
            //    老做法是「改 s 的 9 个凭证字段 → 序列化 → finally 还原」：
            //    ① Save 的那几十毫秒里，别的线程读 _settings.Cookie 拿到的是**密文** ——
            //       凭证轮换会频繁触发 Save，正好撞上取链/心跳就会「登录已失效」；
            //    ② 还原漏一个字段，内存里就永久留下密文，下次 Save 二次加密后解不回来。
            //    现在内存对象一个字节都不动，两个问题一起消失。
            AppSettings onDisk = CloneForSave(s);
            onDisk.Cookie = SecretProtector.Protect(s.Cookie);
            onDisk.UcCookie = SecretProtector.Protect(s.UcCookie);
            onDisk.AliyunRefreshToken = SecretProtector.Protect(s.AliyunRefreshToken);
            onDisk.AliyunAccessToken = SecretProtector.Protect(s.AliyunAccessToken);
            onDisk.XunleiPanToken = SecretProtector.Protect(s.XunleiPanToken);
            onDisk.XunleiCaptchaToken = SecretProtector.Protect(s.XunleiCaptchaToken);
            onDisk.XunleiRefreshToken = SecretProtector.Protect(s.XunleiRefreshToken);
            onDisk.XunleiWebRefreshToken = SecretProtector.Protect(s.XunleiWebRefreshToken);
            onDisk.AliyunDevicePrivateKey = SecretProtector.Protect(s.AliyunDevicePrivateKey);
            // 落过盘就置位：下次 Load 才能区分"用户主动关掉了"与"老配置里没这个节点"
            // （见 ClipboardAutoParseSet 的注释）。只置副本，调用方对象保持原值。
            onDisk.ClipboardAutoParseSet = true;

            string tmpPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // 先写临时文件再原子替换：避免写一半断电/异常留下半截 XML，
                // 下次启动 Load 直接抛异常、用户设置全丢。
                using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Ser.Serialize(fs, onDisk);
                    fs.Flush(true);
                }

                // 一次 Replace，不再“先删后移”：删除与移动之间断电会同时丢旧配置。
                if (File.Exists(FilePath))
                    File.Replace(tmpPath, FilePath, null);
                else
                    File.Move(tmpPath, FilePath);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                // 🚨 2026-12-05：设置/凭证保存失败原先只写 LastError（无人读）—— 用户看到「已保存」，
                //    重开程序却全丢。这里必须落 Detail：写盘失败、权限、磁盘满都能在日志里查到。
                GeZi.FileLog.Write(GeZi.Core.Support.LogLevel.Detail,
                    "[state] 设置保存失败: " + ex.GetType().Name + " " + ex.Message
                    + " path=" + FilePath);
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* 清理写失败留下的临时文件；原配置未被替换，失败原因已记进 Detail 日志 */ }
            }
        }

        /// <summary>
        /// 复制一份用于落盘的对象（XmlSerializer 往返，等同于逐字段深拷贝）。
        /// <para>
        /// 用序列化往返而不是手写 60 个字段：手写副本漏一个字段就是「设置保存后悄悄丢值」，
        /// 而且每加一个设置就要记得同步两处 —— 那正是这次要消掉的坏结构。
        /// </para>
        /// </summary>
        private static AppSettings CloneForSave(AppSettings s)
        {
            using (var ms = new MemoryStream())
            {
                Ser.Serialize(ms, s);
                ms.Position = 0;
                return (AppSettings)Ser.Deserialize(ms);
            }
        }
    }
}
