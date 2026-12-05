// GeZi 鸽子下载器 — 多网盘下载器
// Copyright (C) 2026  GeZi contributors
//
// 本程序是自由软件：你可以再分发和/或修改它，依据 GNU Affero 通用公共许可证
// 第 3 版（或更新版本）的条款，由自由软件基金会发布。
// 本程序基于「希望它有用」的目的分发，但不提供任何担保。
// 详见 <https://www.gnu.org/licenses/>。

using System;
using System.IO;

namespace GeZi.DownloadEngine.Framework;

/// <summary>
/// 目标文件句柄的安全层：**漏一次 Dispose 不能变成进程秒退**。
///
/// <para>
/// 2026-11-22 实测崩溃：用户 E: 盘（移动硬盘）在下载途中整块掉线，写盘流在那之后
/// 没有被确定性释放。GC 跑到
/// <c>FileStream.Finalize → Dispose → FlushWrite → WriteCore</c>，
/// 又抛同一个 <see cref="IOException"/>「文件所在的卷被外部更改」。
/// **终结器里抛异常没有任何 catch 能拦住**，AppDomain 直接终止进程 ——
/// 用户看到的就是「下载中整个软件突然没了」，日志里只剩一条
/// <c>[异常] 读写文件失败…（AppDomain.UnhandledException）</c>。
/// </para>
///
/// <para>
/// 两道闸门：
/// <list type="bullet">
/// <item>创建后立刻 <see cref="GC.SuppressFinalize(object)"/>：漏 Dispose 时只丢那 1 MB
///   未落盘缓冲（这些数据本来也已经随盘丢了），句柄由 SafeFileHandle 自己的终结器关掉，
///   不会再抛 —— 失败退化成「丢一块」，而不是「进程死」。</item>
/// <item>释放一律走 <see cref="DisposeQuietly"/>：先尽量 Flush，再把 Dispose 的异常吞掉。
///   调用方走到这里时已经在处理「这一轮失败了」，释放再抛只会把失败升级成崩溃
///   （红线：失败永不判死）。</item>
/// </list>
/// </para>
/// </summary>
internal static class SafeFileStream
{
    /// <summary>
    /// 开一个目标文件句柄，并卸掉 FileStream 的终结器（理由见类型注释）。
    /// </summary>
    public static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share,
        int bufferSize, FileOptions options)
    {
        var stream = new FileStream(path, mode, access, share, bufferSize, options);
        GC.SuppressFinalize(stream);
        return stream;
    }

    /// <summary>尽力刷盘再释放，任何异常都不外传。</summary>
    public static void DisposeQuietly(Stream stream)
    {
        if (stream == null) return;

        try { stream.Flush(); } catch { /* DisposeQuietly 的契约就是「任何异常都不外传」：Flush 失败最多丢最后一段，由长度 / 哈希校验兜底。 */ }
        try { stream.Dispose(); } catch { /* 同上：释放失败没有补救动作，且不能因为收尾异常把调用方的成功结果翻成失败。 */ }
    }
}
