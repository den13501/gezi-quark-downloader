using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Framework;

/// <summary>
///     Class for streaming data with throttling support.
/// </summary>
internal class ThrottledStream : Stream
{
    public const long Infinite = long.MaxValue;
    private readonly Stream _baseStream;
    private long _bandwidthLimit;
    private Bandwidth _bandwidth;

    /// <summary>
    /// 非 null 时走**全局限速**（所有分片共享一个令牌桶），
    /// 否则沿用原来的「每片均分」本地域。
    /// 见 <see cref="GlobalRateLimiter"/> 里为什么必须改成全局。
    /// </summary>
    private readonly GlobalRateLimiter _globalLimiter;

    /// <summary>
    ///     Initializes a new instance of the <see cref="T:ThrottledStream" /> class.
    /// </summary>
    /// <param name="baseStream">The base stream.</param>
    /// <param name="bandwidthLimit">The maximum bytes per second that can be transferred through the base stream.</param>
    /// <exception cref="ArgumentNullException">Thrown when <see cref="baseStream" /> is a null reference.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="BandwidthLimit" /> is a negative value.</exception>
    public ThrottledStream(Stream baseStream, long bandwidthLimit)
        : this(baseStream, bandwidthLimit, null)
    {
    }

    /// <summary>
    /// 带全局限速器的构造：<paramref name="globalLimiter"/> 非 null 时，
    /// <paramref name="bandwidthLimit"/> 被忽略，节流全部交给全局令牌桶。
    /// </summary>
    public ThrottledStream(Stream baseStream, long bandwidthLimit, GlobalRateLimiter globalLimiter)
    {
        if (bandwidthLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bandwidthLimit),
                bandwidthLimit, "The maximum number of bytes per second can't be negative.");
        }

        _baseStream = baseStream ?? throw new ArgumentNullException(nameof(baseStream));
        _globalLimiter = globalLimiter;
        BandwidthLimit = bandwidthLimit;
    }

    /// <summary>
    ///     Bandwidth Limit (in B/s)
    /// </summary>
    /// <value>The maximum bytes per second.</value>
    public long BandwidthLimit
    {
        get => _bandwidthLimit;
        set
        {
            _bandwidthLimit = value <= 0 ? Infinite : value;
            _bandwidth ??= new Bandwidth();
            _bandwidth.BandwidthLimit = _bandwidthLimit;
        }
    }

    /// <inheritdoc />
    public override bool CanRead => _baseStream.CanRead;

    /// <inheritdoc />
    public override bool CanSeek => _baseStream.CanSeek;

    /// <inheritdoc />
    public override bool CanWrite => _baseStream.CanWrite;

    /// <inheritdoc />
    public override long Length => _baseStream.Length;

    /// <inheritdoc />
    public override long Position
    {
        get => _baseStream.Position;
        set => _baseStream.Position = value;
    }

    /// <inheritdoc />
    public override void Flush()
    {
        _baseStream.Flush();
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        return _baseStream.Seek(offset, origin);
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        _baseStream.SetLength(value);
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrottleBlocking(count);
        return _baseStream.Read(buffer, offset, count);
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count,
        CancellationToken cancellationToken)
    {
        await Throttle(count).ConfigureAwait(false);
        return await _baseStream.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ThrottleBlocking(count);
        _baseStream.Write(buffer, offset, count);
    }

    /// <inheritdoc />
    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        await Throttle(count).ConfigureAwait(false);
        await _baseStream.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
    }

    public override void Close()
    {
        _baseStream.Close();
        base.Close();
    }

    private async Task Throttle(int transmissionVolume)
    {
        if (transmissionVolume <= 0) return;

        // 全局限速优先：所有分片共用一个令牌桶，额度能互相借用。
        if (_globalLimiter != null)
        {
            await _globalLimiter.AcquireAsync(transmissionVolume, CancellationToken.None)
                .ConfigureAwait(false);
            return;
        }

        // 老路径（每片均分），仅在没有全局限速器时使用。
        if (BandwidthLimit > 0)
        {
            _bandwidth.CalculateSpeed(transmissionVolume);
            await Sleep(_bandwidth.PopSpeedRetrieveTime()).ConfigureAwait(false);
        }
    }

    private async Task Sleep(int time)
    {
        if (time > 0)
        {
            await Task.Delay(time).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 同步路径的节流（T12，2026-12-04）。
    ///
    /// <para>
    /// 原来的同步 <c>Read</c>/<c>Write</c> 是 <c>Throttle(count).Wait()</c>：
    /// 在一个可能带 <c>SynchronizationContext</c> 的线程上阻塞等 Task，是典型的
    /// sync-over-async 死锁面。现在同步路径**真正阻塞**（<c>Thread.Sleep</c>），
    /// 只有全局限速器那一步必须等异步令牌桶，用 <c>GetAwaiter().GetResult()</c>
    /// （不在上下文里排队）而不是 <c>Wait()</c>。
    /// </para>
    /// <para>
    /// ⚠️ 同步路径只给兼容调用方用；引擎自己走异步路径，不受影响。
    /// </para>
    /// </summary>
    private void ThrottleBlocking(int transmissionVolume)
    {
        if (transmissionVolume <= 0) return;

        if (_globalLimiter != null)
        {
            _globalLimiter.AcquireAsync(transmissionVolume, CancellationToken.None)
                .GetAwaiter().GetResult();
            return;
        }

        if (BandwidthLimit > 0)
        {
            _bandwidth.CalculateSpeed(transmissionVolume);
            int waitMs = _bandwidth.PopSpeedRetrieveTime();
            if (waitMs > 0) Thread.Sleep(waitMs);
        }
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return _baseStream.ToString();
    }
}