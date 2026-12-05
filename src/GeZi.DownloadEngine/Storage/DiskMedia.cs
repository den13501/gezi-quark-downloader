// GeZi 鸽子下载器 — 多网盘下载器
// Copyright (C) 2026  GeZi contributors
//
// 本程序是自由软件：你可以再分发和/或修改它，依据 GNU Affero 通用公共许可证
// 第 3 版（或更新版本）的条款，由自由软件基金会发布。
// 本程序基于「希望它有用」的目的分发，但不提供任何担保。
// 详见 <https://www.gnu.org/licenses/>。

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GeZi.DownloadEngine.Storage;

/// <summary>物理磁盘介质类型。</summary>
public enum DiskMediaKind
{
    /// <summary>探测失败或无法判断。</summary>
    Unknown = 0,

    /// <summary>机械硬盘（寻道有代价）。</summary>
    Hdd = 1,

    /// <summary>固态硬盘（无寻道代价）。</summary>
    Ssd = 2,
}

/// <summary>
/// 探测目标磁盘是机械盘还是固态盘，用来给下载任务自动挑选落盘策略。
///
/// <para><b>为什么需要这个</b>：随机写（多连接各写最终位置）在固态盘上是免费的速度，
/// 在机械盘上却是灾难——256 条连接各写一个偏移 = 每秒上千次磁头寻道。
/// 顺序写对两种盘都友好，但有 32 MB 重排窗口的内存代价。所以让程序自己判断，
/// 用户不需要懂这些。</para>
///
/// <para><b>实现选择</b>：只用 <c>IOCTL_STORAGE_QUERY_PROPERTY</c> +
/// <c>StorageDeviceSeekPenaltyProperty</c>，零额外依赖。
/// ⚠️ 打开卷设备必须用 <c>FILE_READ_ATTRIBUTES(0x80)</c>，
/// 用 <c>GENERIC_READ</c> 会拿到 err=5 拒绝访问（实测）。</para>
///
/// <para>探测失败一律返回 <see cref="DiskMediaKind.Unknown"/>，
/// 调用方应保守地退回顺序写。</para>
/// </summary>
public static class DiskMedia
{
    /// <summary>
    /// 诊断用：把盘型判定强制成指定值（命令行 <c>--force-hdd</c> / <c>--force-ssd</c>）。
    ///
    /// <para>
    /// 2026-12-05 加：用户只有固态盘，看不到「机械盘」分支的界面效果
    /// （同时下载压到 1、播放按钮收起）。强制后 <c>TreatsAsHdd</c> / <c>StorageModeForPath</c>
    /// 也会跟着走机械盘分支，所见即所得。默认 null = 按真实探测。
    /// </para>
    /// </summary>
    public static DiskMediaKind? Forced { get; set; }
    private const uint IoctlStorageQueryProperty = 0x2D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    // STORAGE_PROPERTY_ID：0 = StorageDeviceProperty（厂商/总线类型），7 = 寻道惩罚。
    private const int StorageDeviceProperty = 0;
    private const int PropertyStandardQuery = 0;
    // STORAGE_BUS_TYPE：7 = BusTypeUsb。USB 硬盘盒/U 盘都在这一类。
    private const int BusTypeUsb = 7;

    /// <summary>
    /// 从卷设备问出它落在哪块物理盘上（<c>VOLUME_DISK_EXTENTS</c>）。
    /// <para>
    /// 2026-11-21 新增：卷路径问不到 seek penalty 时（USB 桥接、RAID 卡、部分虚拟盘都是这样），
    /// 换成物理盘路径再问一次往往就通了。没有这条路，那些机器会被判成
    /// <see cref="DiskMediaKind.Unknown"/>，然后一路按固态处理 —— 512 路随机写机械盘。
    /// </para>
    /// </summary>
    private const uint IoctlVolumeGetDiskExtents = 0x00560000;

    // 打开卷 / 物理盘只需读取属性权限，不要用 GENERIC_READ（会 err=5）。
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct StoragePropertyQuery
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceSeekPenaltyDescriptor
    {
        public uint Version;
        public uint Size;
        [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty;
    }

    /// <summary>
    /// <c>STORAGE_DEVICE_DESCRIPTOR</c> 的定长头部（后面的 VendorId/ProductId 字符串不取）。
    /// <para>布局来自 winioctl.h，字段顺序不能动：BusType 固定在偏移 28。</para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StorageDeviceDescriptor
    {
        public uint Version;
        public uint Size;
        public byte DeviceType;
        public byte DeviceTypeModifier;
        [MarshalAs(UnmanagedType.U1)] public bool RemovableMedia;
        [MarshalAs(UnmanagedType.U1)] public bool CommandQueueing;
        public uint VendorIdOffset;
        public uint ProductIdOffset;
        public uint ProductRevisionOffset;
        public uint SerialNumberOffset;
        public int BusType;
        public uint RawPropertiesLength;
    }

    /// <summary><c>StorageDeviceDescriptor.BusType</c> 的字节偏移（4+4+1+1+1+1+4+4+4+4）。</summary>
    private const int BusTypeOffset = 28;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        ref StoragePropertyQuery lpInBuffer, int nInBufferSize,
        ref DeviceSeekPenaltyDescriptor lpOutBuffer, int nOutBufferSize,
        out int lpBytesReturned, IntPtr lpOverlapped);

    /// <summary>无输入缓冲区的重载，用于 <c>IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS</c> 这类查询。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControlRaw(
        SafeFileHandle hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, int nInBufferSize,
        IntPtr lpOutBuffer, int nOutBufferSize,
        out int lpBytesReturned, IntPtr lpOverlapped);

    /// <summary>按盘符缓存，避免每次下载都查一遍设备。</summary>
    private static readonly ConcurrentDictionary<char, DiskMediaKind> Cache =
        new ConcurrentDictionary<char, DiskMediaKind>();

    /// <summary>每个盘符的探测结论是否已经打过日志（避免每个任务刷一遍）。</summary>
    private static readonly ConcurrentDictionary<char, bool> LoggedDrives =
        new ConcurrentDictionary<char, bool>();

    /// <summary>按盘符缓存「是不是 USB 总线」，只缓存 true（确定走 USB 才记）。</summary>
    private static readonly ConcurrentDictionary<char, bool> UsbCache =
        new ConcurrentDictionary<char, bool>();

    /// <summary>
    /// 探测指定文件路径所在的磁盘介质。
    /// 路径不存在也能探测（只看盘符）。UNC / 无盘符路径返回 <see cref="DiskMediaKind.Unknown"/>。
    /// </summary>
    public static DiskMediaKind DetectForPath(string path)
    {
        if (Forced.HasValue) return Forced.Value;
        if (string.IsNullOrEmpty(path)) return DiskMediaKind.Unknown;

        char drive;
        try
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':')
                return DiskMediaKind.Unknown;   // UNC \\server\share 之类，判断不了
            drive = char.ToUpperInvariant(root[0]);
            if (drive < 'A' || drive > 'Z') return DiskMediaKind.Unknown;
        }
        catch (ArgumentException)
        {
            return DiskMediaKind.Unknown;
        }

        return DetectCached(drive);
    }

    /// <summary>探测指定盘符。</summary>
    public static DiskMediaKind DetectForDrive(char drive)
    {
        if (Forced.HasValue) return Forced.Value;
        char d = char.ToUpperInvariant(drive);
        if (d < 'A' || d > 'Z') return DiskMediaKind.Unknown;
        return DetectCached(d);
    }

    /// <summary>
    /// 只缓存**确定的**结论。
    ///
    /// <para>
    /// 🚨 2026-11-21 修：原来用 <c>Cache.GetOrAdd(drive, ProbeDrive)</c>，连
    /// <see cref="DiskMediaKind.Unknown"/> 一起缓存 —— 一次探测失败就把这个盘钉死成未知，
    /// 之后插了硬盘盒、换了盘、驱动加载完了都还是未知，只能重启程序。
    /// 探测本身是两次 IOCTL、微秒级，未命中时重探的代价可以忽略。
    /// </para>
    /// </summary>
    private static DiskMediaKind DetectCached(char drive)
    {
        DiskMediaKind cached;
        if (Cache.TryGetValue(drive, out cached)) return cached;

        DiskMediaKind kind = ProbeDrive(drive);
        if (kind != DiskMediaKind.Unknown)
            Cache[drive] = kind;
        return kind;
    }

    /// <summary>
    /// 这块盘该不该按机械盘对待。**探测失败时返回 <c>true</c>**。
    ///
    /// <para>
    /// 🚨 2026-11-21 新增，取代调用点里满地的 <c>kind == DiskMediaKind.Hdd</c>。
    /// 原因是误判代价不对称：
    /// </para>
    /// <list type="bullet">
    /// <item>固态误判成机械盘 → 并发被限到 128、可能走顺序写。SSD 在这个量级照样跑得动，
    /// 损失有限；</item>
    /// <item>机械盘误判成固态 → 512 路随机写。按寻道 10 ms 估算，上限只有个位数 MB/s，
    /// 是「能用」和「不能用」的区别。</item>
    /// </list>
    /// <para>
    /// 所以拿不准的时候一律站机械盘这边。同理，UNC 路径和无盘符路径（<c>Unknown</c>）
    /// 也按机械盘处理 —— 网络位置和挂载点背后是什么盘谁也不知道。
    /// </para>
    /// </summary>
    public static bool TreatsAsHdd(string path)
    {
        return DetectForPath(path) != DiskMediaKind.Ssd;
    }

    /// <summary>
    /// 这块盘是不是挂在 USB 上（USB 移动硬盘盒、U 盘、读卡器）。
    ///
    /// <para>
    /// 🚨 2026-11-22 新增，起因是一次真实的掉盘事故：用户的外接盘在下载途中
    /// 「卷被外部更改」整块消失，而程序当时把它当成了固态 —— 512 路随机写、
    /// 1 MB 缓冲、三个任务同时灌同一块盘，写队列连续 5 小时没能排空
    /// （215 次「刷盘等待超过 30 秒强制放行」）。USB-SATA 桥在深队列 +
    /// 单条命令长时间不返回时会做端口复位，Windows 那边看到的就是设备被移除。
    /// </para>
    /// <para>
    /// 判定走 <c>StorageDeviceProperty</c> 的 <c>BusType</c>（USB = 7），
    /// 不信 <see cref="DriveInfo.DriveType"/> —— USB 移动硬盘在 Windows 里
    /// 普遍报成 <c>Fixed</c>，用 DriveType 会把它们全漏掉。
    /// 探不到一律返回 false（不额外改变行为，未知路径已由 <see cref="TreatsAsHdd"/> 兜住）。
    /// </para>
    /// </summary>
    public static bool IsUsbAttached(string path)
    {
        char drive = DriveOf(path);
        if (drive == '\0') return false;

        bool cached;
        if (UsbCache.TryGetValue(drive, out cached)) return cached;

        bool usb = ProbeUsbBus(drive);
        if (usb) UsbCache[drive] = true;   // 只缓存确定结论，与 DetectCached 同一策略
        return usb;
    }

    /// <summary>
    /// 自动模式下该给这块盘选哪种落盘。
    ///
    /// <list type="bullet">
    /// <item>机械盘 / 探测不出（<see cref="TreatsAsHdd"/>）→ 顺序写，磁头不跳；</item>
    /// <item>嘴里报「无寻道代价」但实际走 USB（廉价桥、U 盘、SMR 盒）→ 也走顺序写。
    ///   这类设备的实际随机写代价不可信，而顺序写不会更慢；</item>
    /// <item>其余（内置 NVMe/SATA 固态）→ 共写，还能边下边看。</item>
    /// </list>
    ///
    /// <para>
    /// ⚠️ 注意这里**只管落盘方式，不管并发**：并发压制看的是 <see cref="TreatsAsHdd"/>，
    /// 不要因为「USB 就走顺序写」顺手把并发也砍到 128 —— 那会把 h2 的连接窗口砍没，
    /// 实测 128 路只够喂 2 条连接，上限约 5~7 MB/s（见 ROUNDS 2026-11-21）。
    /// </para>
    /// </summary>
    /// <summary>
    /// 这个任务实际该用的落盘方式。
    /// </summary>
    /// <remarks>
    /// 2026-11-22：**顺序写已下架**（用户拍板）。原因：分片落盘在机械盘上是上百个文件
    /// 的随机写（100 IOPS × 64KB ≈ 6 MB/s），而旧的内存窗口内核又会卡队头 ——
    /// 两边都不如共写 + 写合并批。所以产品里恒走共写。
    /// <para>
    /// 顺序写的实现全部保留（<see cref="SequentialFileStorage"/>、<c>FragmentMergeStorage</c>、
    /// 窗口公式、配置开关），以后要重新启用，只要把这个方法改回
    /// <c>return AutoModeForPath(path);</c>，再把设置页那两个单选加回来。
    /// </para>
    /// </remarks>
    public static StorageMode StorageModeForPath(string path)
    {
        return StorageMode.Shared;
    }

    /// <summary>
    /// 按介质推荐落盘方式（2026-11-22 起产品不再调用，仅供以后重新启用顺序写时使用）。
    /// </summary>
    public static StorageMode AutoModeForPath(string path)
    {
        if (TreatsAsHdd(path)) return StorageMode.Sequential;
        if (IsUsbAttached(path)) return StorageMode.Sequential;
        return StorageMode.Shared;
    }

    /// <summary>
    /// 给出该路径推荐的落盘策略（自动模式的唯一入口，2026-11-22 起不再恒返回共写）。
    /// </summary>
    public static StorageMode RecommendedModeForPath(string path)
    {
        return AutoModeForPath(path);
    }

    /// <summary>清空缓存（切换目标盘或用户手动改设置时用）。</summary>
    public static void ClearCache()
    {
        Cache.Clear();
        LoggedDrives.Clear();
        UsbCache.Clear();
    }

    /// <summary>
    /// 从任意路径里取出盘符（大写）；UNC、相对路径、无盘符一律返回 <c>'\0'</c>。
    /// 原来这段在 <see cref="DetectForPath"/> 和 <see cref="TryConsumeFirstProbeForPath"/>
    /// 里各写了一遍，现在多一个调用方，抽出来免得三份逻辑慢慢漂移。
    /// </summary>
    private static char DriveOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return '\0';

        try
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return '\0';
            char drive = char.ToUpperInvariant(root[0]);
            if (drive < 'A' || drive > 'Z') return '\0';
            return drive;
        }
        catch (ArgumentException)
        {
            return '\0';
        }
    }

    /// <summary>顺着卷找到物理盘，问它的总线类型是不是 USB。任何一步失败都返回 false。</summary>
    private static bool ProbeUsbBus(char drive)
    {
        string volumePath = "\\\\.\\" + drive + ":";
        SafeFileHandle volume = CreateFileW(
            volumePath, FileReadAttributes, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

        if (volume.IsInvalid)
        {
            volume.Dispose();
            return false;
        }

        try
        {
            int diskNumber = QueryPhysicalDiskNumber(volume);
            if (diskNumber < 0) return false;
            return QueryBusType("\\\\.\\PhysicalDrive" + diskNumber) == BusTypeUsb;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            volume.Dispose();
        }
    }

    /// <summary>问设备的 <c>STORAGE_BUS_TYPE</c>；问不出来返回 -1。</summary>
    private static int QueryBusType(string devicePath)
    {
        SafeFileHandle handle = CreateFileW(
            devicePath, FileReadAttributes, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return -1;
        }

        int bufferSize = Marshal.SizeOf(typeof(StorageDeviceDescriptor)) + 512;
        IntPtr inBuffer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(StoragePropertyQuery)));
        IntPtr outBuffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            var query = new StoragePropertyQuery
            {
                PropertyId = StorageDeviceProperty,
                QueryType = PropertyStandardQuery,
            };
            Marshal.StructureToPtr(query, inBuffer, false);

            int returned;
            bool ok = DeviceIoControlRaw(
                handle, IoctlStorageQueryProperty,
                inBuffer, Marshal.SizeOf(typeof(StoragePropertyQuery)),
                outBuffer, bufferSize,
                out returned, IntPtr.Zero);

            // 至少要拿到 BusType 那 4 个字节之前的内容，否则偏移不可信
            if (!ok || returned < BusTypeOffset + 4) return -1;
            return Marshal.ReadInt32(outBuffer, BusTypeOffset);
        }
        catch (Exception)
        {
            return -1;
        }
        finally
        {
            Marshal.FreeHGlobal(inBuffer);
            Marshal.FreeHGlobal(outBuffer);
            handle.Dispose();
        }
    }

    /// <summary>把介质类型翻译成给用户看的说明。</summary>
    public static string Describe(DiskMediaKind kind)
    {
        switch (kind)
        {
            case DiskMediaKind.Ssd: return "固态盘（无寻道代价）";
            case DiskMediaKind.Hdd: return "机械盘（有寻道代价）";
            default: return "未知介质（按机械盘处理，最保守）";
        }
    }

    /// <summary>
    /// 取路径所在盘符，并判断这个盘是不是第一次被探测（调用方据此决定要不要打日志，
    /// 避免同一块盘上每个任务都刷一条同样的提示）。
    /// </summary>
    public static bool TryConsumeFirstProbeForPath(string path, out char drive)
    {
        drive = '\0';
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return false;
            drive = char.ToUpperInvariant(root[0]);
        }
        catch (ArgumentException)
        {
            return false;
        }
        return LoggedDrives.TryAdd(drive, true);
    }

    private static DiskMediaKind ProbeDrive(char drive)
    {
        // 卷设备名：\\.\C:
        string volumePath = "\\\\.\\" + drive + ":";

        // ① 直接问卷：NVMe / SATA 的常见情况，这一步就够。
        DiskMediaKind kind = QuerySeekPenalty(volumePath);
        if (kind != DiskMediaKind.Unknown) return kind;

        // ② 卷问不出（USB 桥接、RAID 卡、虚拟盘最常见）→ 顺着卷找到物理盘再问一次。
        //
        // 🚨 2026-11-21 补：这段原来是空的 —— 注释写着「卷查不到就试物理盘」，
        // 实际直接 return Unknown。而调用方把 Unknown 当固态，于是这些机器
        // 一边被判定"介质未知"，一边按 512 路随机写在跑。
        //
        // 走 IOCTL_VOLUME_GET_VOLUME_EXTENTS 拿盘号，不引入 WMI：
        // 物理盘路径往往能拿到卷路径拿不到的 seek penalty 属性。
        SafeFileHandle volume = CreateFileW(
            volumePath, FileReadAttributes, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (!volume.IsInvalid)
        {
            try
            {
                int diskNumber = QueryPhysicalDiskNumber(volume);
                if (diskNumber >= 0)
                {
                    DiskMediaKind viaPhysical = QuerySeekPenalty("\\\\.\\PhysicalDrive" + diskNumber);
                    if (viaPhysical != DiskMediaKind.Unknown) return viaPhysical;
                }
            }
            finally
            {
                volume.Dispose();
            }
        }

        // ③ 两条路都不通 → 交给调用方按机械盘保守处理（见 TreatsAsHdd）。
        return DiskMediaKind.Unknown;
    }

    /// <summary>
    /// 问出这个卷落在第几号物理盘。失败返回 -1。
    /// <para>
    /// 只取第一个 extent：跨盘动态卷（带区卷 / 跨区卷）极少见，
    /// 而且那种情况下按第一块盘处理也够用 —— 我们要的只是「有没有寻道代价」。
    /// </para>
    /// </summary>
    private static int QueryPhysicalDiskNumber(SafeFileHandle volume)
    {
        const int bufferSize = 1024;   // 够放 60+ 个 extent
        IntPtr buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            int returned;
            bool ok = DeviceIoControlRaw(
                volume, IoctlVolumeGetDiskExtents,
                IntPtr.Zero, 0,
                buffer, bufferSize,
                out returned, IntPtr.Zero);

            // VOLUME_DISK_EXTENTS 布局：NumberOfDiskExtents(DWORD) + DISK_EXTENT[]，
            // 每个 DISK_EXTENT = DiskNumber(DWORD) + StartingOffset(QWORD) + ExtentLength(QWORD)。
            if (!ok || returned < 24) return -1;
            int count = Marshal.ReadInt32(buffer, 0);
            if (count < 1) return -1;

            return Marshal.ReadInt32(buffer, 4);
        }
        catch (Exception)
        {
            return -1;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static DiskMediaKind QuerySeekPenalty(string devicePath)
    {
        SafeFileHandle handle = CreateFileW(
            devicePath, FileReadAttributes, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return DiskMediaKind.Unknown;
        }

        try
        {
            var query = new StoragePropertyQuery
            {
                PropertyId = StorageDeviceSeekPenaltyProperty,
                QueryType = PropertyStandardQuery,
            };

            var result = new DeviceSeekPenaltyDescriptor();
            bool ok = DeviceIoControl(
                handle, IoctlStorageQueryProperty,
                ref query, Marshal.SizeOf(typeof(StoragePropertyQuery)),
                ref result, Marshal.SizeOf(typeof(DeviceSeekPenaltyDescriptor)),
                out _, IntPtr.Zero);

            if (!ok) return DiskMediaKind.Unknown;

            // IncursSeekPenalty = true 表示「访问不同位置有额外代价」= 机械盘。
            // 固态盘（含 NVMe、部分 RAID 虚拟盘）返回 false。
            return result.IncursSeekPenalty ? DiskMediaKind.Hdd : DiskMediaKind.Ssd;
        }
        catch (Exception)
        {
            return DiskMediaKind.Unknown;
        }
        finally
        {
            handle.Dispose();
        }
    }
}
