using System;

namespace GeZi.DownloadEngine.Resume
{
    /// <summary>
    /// 「源文件指纹」的判定规则。
    /// <para>
    /// 指纹格式 <c>总长|网盘序号|源文件Fid</c>，由 UI 层用本地必然有值的三元组拼出来
    /// （见 <c>GeZi.Core.Support.SourceKey</c>）。这里只负责**怎么比**。
    /// </para>
    /// <para>
    /// 🚨 2026-11-22：总长那一段可能是 <c>?</c>（记录建下来时还不知道文件多大，
    /// 比如刚点下载就崩了、或取链没返回大小）。原来拿整串做字符串比较，
    /// <c>?|3|fid</c> 与 <c>8666546176|3|fid</c> 就被判成「换了另一个文件」，
    /// 几 GB 的续传进度白丢、从头重下 —— 用户眼里就是「续传又坏了」。
    /// 只要「网盘 + Fid」一致、总长有一侧未知，就是同一个文件：
    /// 长度本身还有 <see cref="ResumeState.TotalBytes"/> 那道校验兜着，串不了进度。
    /// </para>
    /// </summary>
    public static class SourceKeyRule
    {
        /// <summary>
        /// 两枚指纹是不是同一个源文件。任一侧为空 = 无法证明 → false（交由调用方决定要不要保守处理）。
        /// </summary>
        public static bool Same(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return false;
            if (string.Equals(a, b, StringComparison.Ordinal))
                return true;

            string[] pa = a.Split('|');
            string[] pb = b.Split('|');
            if (pa.Length != 3 || pb.Length != 3)
                return false;

            // 总长两侧都已知时它必须一致；有一侧是 "?" 就只比「网盘 + Fid」。
            if (IsKnownLength(pa[0]) && IsKnownLength(pb[0])
                && !string.Equals(pa[0], pb[0], StringComparison.Ordinal))
                return false;

            return string.Equals(pa[1], pb[1], StringComparison.Ordinal)
                && string.Equals(pa[2], pb[2], StringComparison.Ordinal);
        }

        private static bool IsKnownLength(string s)
        {
            return !string.IsNullOrEmpty(s) && s != "?";
        }
    }
}
