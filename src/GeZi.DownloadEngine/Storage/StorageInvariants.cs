// GeZi 鸽子下载器 — 多网盘下载器
// Copyright (C) 2026  GeZi contributors
//
// 本程序是自由软件：你可以再分发和/或修改它，依据 GNU Affero 通用公共许可证
// 第 3 版（或更新版本）的条款，由自由软件基金会发布。
// 本程序基于「希望它有用」的目的分发，但不提供任何担保。
// 详见 <https://www.gnu.org/licenses/>。

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace GeZi.DownloadEngine.Storage;

/// <summary>
/// 落盘层的不变量（T39）。
///
/// <para><b>要防的是什么</b>：写入偏移跑出文件范围、已刷盘偏移越过总长、待写字节数变负 ——
/// 这三种情况一旦发生，FileStream 会抛异常或者把数据写到别的位置，
/// 而调用方往往只看到「这片下完了」，最后拼出「长度对、内容错」的文件。</para>
///
/// <para><b>为什么不会拖累正式版</b>：<see cref="ValidateWrite"/> / <see cref="ValidateProgress"/>
/// 只做纯计算、只返回违规清单，<b>从不抛异常</b>；真正会抛的
/// <see cref="EnsureWriteInRange"/> / <see cref="EnsureProgress"/> 带
/// <c>[Conditional("DEBUG")]</c>，Release 编译后<b>调用点整个消失</b>，
/// 连一次方法调用和一次字符串拼接都不会发生。</para>
/// </summary>
public static class StorageInvariants
{
    /// <summary>
    /// 校验一次写入是否落在文件内。
    /// <paramref name="totalBytes"/> &lt;= 0 表示「总长未知」，此时只检查非负与非零长度。
    /// </summary>
    public static List<string> ValidateWrite(long position, int length, long totalBytes)
    {
        var errors = new List<string>(2);

        if (position < 0)
        {
            errors.Add("写入偏移为负：" + position);
        }

        if (length <= 0)
        {
            errors.Add("写入长度为 " + length + "（应大于 0）");
        }

        if (totalBytes > 0 && position >= 0 && length > 0 && position + length > totalBytes)
        {
            errors.Add("写入越界：[" + position + ", " + (position + length - 1)
                       + "] 超出文件长度 " + totalBytes);
        }

        return errors;
    }

    /// <summary>校验进度账：已刷盘偏移与待写字节数都不能是负数，且已刷盘不得越过总长。</summary>
    public static List<string> ValidateProgress(long flushed, long pendingBytes, long totalBytes)
    {
        var errors = new List<string>(2);

        if (flushed < 0)
        {
            errors.Add("已刷盘偏移为负：" + flushed);
        }

        if (pendingBytes < 0)
        {
            errors.Add("待写字节数为负：" + pendingBytes);
        }

        if (totalBytes > 0 && flushed > totalBytes)
        {
            errors.Add("已刷盘偏移 " + flushed + " 越过文件总长 " + totalBytes);
        }

        return errors;
    }

    /// <summary>开发期断言：写入必须在文件内。Release 版调用点不存在。</summary>
    [Conditional("DEBUG")]
    public static void EnsureWriteInRange(string where, long position, int length, long totalBytes)
    {
        List<string> errors = ValidateWrite(position, length, totalBytes);
        if (errors.Count == 0)
        {
            return;
        }

        string message = "[落盘不变量] " + where + "：" + string.Join("；", errors);
        Debug.WriteLine(message);
        throw new InvalidOperationException(message);
    }

    /// <summary>开发期断言：进度账必须自洽。Release 版调用点不存在。</summary>
    [Conditional("DEBUG")]
    public static void EnsureProgress(string where, long flushed, long pendingBytes, long totalBytes)
    {
        List<string> errors = ValidateProgress(flushed, pendingBytes, totalBytes);
        if (errors.Count == 0)
        {
            return;
        }

        string message = "[落盘不变量] " + where + "：" + string.Join("；", errors);
        Debug.WriteLine(message);
        throw new InvalidOperationException(message);
    }
}
