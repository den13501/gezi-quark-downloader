// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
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
using System.Runtime.InteropServices;

namespace GeZi.Core.Support
{
    /// <summary>
    /// 把文件删到**回收站**而不是直接抹掉（T24，2026-12-04）。
    ///
    /// <para>
    /// 为什么不用 <c>File.Delete</c>：清理孤儿续传记录这类操作，判据是我们自己推的
    /// （「没有对应任务 + 超过 30 天」），万一判错，用户还有一次从回收站捡回来的机会。
    /// 直接删 = 不可恢复。
    /// </para>
    /// <para>
    /// 用 shell 的 <c>SHFileOperation</c>（FOF_ALLOWUNDO）而不是自己搬文件：
    /// 回收站的位置、命名、跨卷语义都由系统负责，程序不需要知道。
    /// </para>
    /// </summary>
    public static class RecycleBin
    {
        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

        /// <summary>
        /// 删到回收站。返回 false = 没删成（文件不存在也算 false），调用方应保留记录并记日志。
        /// <para>⚠️ 只能在有桌面会话的进程里用；失败不影响主流程。</para>
        /// </summary>
        public static bool TryDelete(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            try
            {
                if (!System.IO.File.Exists(path) && !System.IO.Directory.Exists(path))
                    return false;

                // pFrom 必须是「双 null 结尾」的多字符串，否则 shell 会把后面内存当成第二个路径。
                var op = new SHFILEOPSTRUCT
                {
                    hwnd = IntPtr.Zero,
                    wFunc = FO_DELETE,
                    pFrom = path + "\0\0",
                    fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI),
                };

                int rc = SHFileOperation(ref op);
                return rc == 0 && !op.fAnyOperationsAborted;
            }
            catch
            {
                return false;
            }
        }
    }
}
