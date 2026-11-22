using System;

namespace GeZi.DownloadEngine
{
    /// <summary>
    /// 「一个字节都不进来了」：产物级停滞看门狗判定这条链已经取不动数据。
    /// </summary>
    /// <remarks>
    /// 🚨 2026-11-22：和 4xx 那一类完全不同 —— 全程没有任何状态码，
    /// 连接被 CDN 静静关掉或分片请求被反复拒绝，重试又永远没有终点，
    /// 于是任务停在 99.x% 不报成功也不报失败（issue #33/#21）。
    /// 判据放在 <see cref="Framework.DownloadService"/> 里按**已收字节数**算，
    /// 不依赖读循环是否还活着，所以 worker 卡在 ReadAsync 里也照样能兜住。
    /// </remarks>
    public sealed class LinkStalledException : Exception
    {
        public LinkStalledException(string message) : base(message) { }

        public LinkStalledException(string message, Exception inner) : base(message, inner) { }
    }
}
