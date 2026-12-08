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
using System.IO;

namespace GeZi.Core.Storage
{
    /// <summary>
    /// 原子落盘：唯一临时文件 → Flush(true) → 一次 Replace/Move。
    /// <para>
    /// 🚨 2026-12-04（T27）：`AdvisorStore` / `FavoriteStore` / `HistoryStore` 三处
    /// 原来各写了一遍同样的「临时文件 + 落盘 + 改名」逻辑，而且前两处**写盘失败完全静默**
    /// —— 用户在只读目录/磁盘满时保存收藏，界面说「已保存」，重启全没了。
    /// 统一到这里，并把失败原因带出去，由调用方决定写日志还是提示。
    /// </para>
    /// <para>
    /// 为什么必须是「唯一临时文件 + 一次 Replace」：老写法「删原文件再 Move」
    /// 在两步之间断电会同时丢掉旧数据和新数据。
    /// </para>
    /// <para>
    /// 注意：这里只负责**字节落盘**，序列化由调用方在 <paramref name="write"/> 里做。
    /// 需要「落盘前把敏感字段换成密文」的（HistoryStore），加密/恢复留在调用方，
    /// 不能塞进来 —— 那是数据语义，不是写盘策略。
    /// </para>
    /// </summary>
    public static class AtomicFile
    {
        /// <summary>
        /// 把 <paramref name="write"/> 写出的内容原子地落到 <paramref name="path"/>。
        /// 成功返回 true；失败返回 false 并带出异常（临时文件会被清理）。
        /// </summary>
        public static bool Write(string path, Action<FileStream> write, out Exception error)
        {
            error = null;
            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(fs);
                    fs.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(tmp, path, path + ".bak", true);
                else
                    File.Move(tmp, path);
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                // 失败已写进 error 交给调用方落日志；这里只剩删临时文件，删不掉无从补救。
                try { if (!string.IsNullOrEmpty(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }
    }
}
