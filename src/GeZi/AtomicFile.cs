// GeZi —— 多網盤下載器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.IO;

namespace GeZi
{
    /// <summary>同目錄暫存、flush 後原子替換，並保留一份可復原備份。</summary>
    internal static class AtomicFile
    {
        public static string BackupPath(string path) => path + ".bak";

        public static void Write(string path, Action<Stream> writer)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("寫入路徑不可為空。", nameof(path));
            if (writer == null)
                throw new ArgumentNullException(nameof(writer));

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = BackupPath(path);
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    writer(fs);
                    fs.Flush(true);
                }

                if (File.Exists(path))
                    File.Replace(tmp, path, backup, true);
                else
                    File.Move(tmp, path);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* 清理失敗只留下暫存檔殘片，不影響原檔與拋出例外 */ }
                throw;
            }
        }
    }
}