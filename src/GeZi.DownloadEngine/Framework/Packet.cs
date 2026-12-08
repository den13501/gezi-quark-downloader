using System;
using GeZi.Core.Support;

namespace GeZi.DownloadEngine.Framework;

internal class Packet : IDisposable, ISizeableObject
{
    public volatile bool IsDisposed = false;
    public byte[] Data { get; set; }
    public int Length { get; set; }
    public long Position { get; set; }
    public long EndOffset => Position + Length;

    /// <summary>
    /// <see cref="Data"/> 是否来自 <see cref="ByteArrayPool"/>。
    /// 只有池化借来的数组才在 <see cref="Dispose"/> 时归还 —— 直接 new 的、或调用方
    /// 自己复用的缓冲区（例如 ChunkDownloader 的读缓冲）绝不能归还，否则会被别人复写。
    /// </summary>
    public bool Pooled;

    public Packet(long position, byte[] data, int len)
    {
        Position = position;
        Data = data;
        Length = len;
    }

    public void Dispose()
    {
        IsDisposed = true;
        if (Pooled)
        {
            Pooled = false;
            ByteArrayPool.Return(Data);
        }
        Data = null;
        Position = 0;
    }
}
