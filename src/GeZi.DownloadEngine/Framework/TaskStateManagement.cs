using GeZi.DownloadEngine.Framework.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace GeZi.DownloadEngine.Framework;

public class TaskStateManagement
{
    private readonly ConcurrentQueue<Exception> _exceptions = new ConcurrentQueue<Exception>();
    protected readonly ILogger Logger;

    /// <summary>
    /// Gets the System.AggregateException that caused the ConcurrentStream
    /// to end prematurely. If the ConcurrentStream completed successfully
    /// or has not yet thrown any exceptions, this will return null.
    /// </summary>
    public AggregateException Exception { get; private set; }

    /// <summary>
    ///  Gets a value that indicates whether the task has completed.
    ///  Result is true if the task has completed (that is, the task is in one of the three final
    ///  states: TaskStatus.RanToCompletion, TaskStatus.Faulted or TaskStatus.Canceled); 
    ///  otherwise, false.
    /// </summary>
    public bool IsCompleted => Status == TaskStatus.RanToCompletion || Status == TaskStatus.Faulted || Status == TaskStatus.Canceled;

    /// <summary>
    /// Gets whether this ConcurrentStream.Task instance has completed execution
    /// due to being canceled.
    /// Result is true if the task has completed due to being canceled; otherwise false.
    /// </summary>
    public bool IsCanceled => Status == TaskStatus.Canceled;

    /// <summary>
    /// Gets whether the task ran to completion.
    /// Result is  true if the task ran to completion; otherwise false.
    /// </summary>
    public bool IsCompletedSuccessfully => Status == TaskStatus.RanToCompletion;

    /// <summary>
    /// Gets whether the ConcurrentStream.Task completed due to an unhandled exception.
    /// Reslt is true if the task has thrown an unhandled exception; otherwise false.
    /// </summary>    
    public bool IsFaulted => Status == TaskStatus.Faulted;

    /// <summary>
    /// Gets the TaskStatus of this task.
    /// </summary>
    public TaskStatus Status { get; private set; } = TaskStatus.Created;

    /// <summary>
    /// 故障类别（T05）：<see cref="StreamFaultKind.Write"/> / <see cref="StreamFaultKind.FlushTimeout"/> …
    /// 上层据此决定失败文案与重试策略，不再只有一条笼统的 AggregateException。
    /// </summary>
    public StreamFaultKind FaultKind { get; private set; } = StreamFaultKind.None;

    public TaskStateManagement(ILogger logger = null)
    {
        Logger = logger;
    }

    internal void StartState() => Status = TaskStatus.Running;
    internal void CancelState() => Status = TaskStatus.Canceled;
    internal void SetException(Exception exp, [CallerMemberName] string callerName = null)
    {
        SetException(exp, StreamFaultKind.Unknown, callerName);
    }

    internal void SetException(Exception exp, StreamFaultKind kind, [CallerMemberName] string callerName = null)
    {
        Logger?.LogCritical(exp, $"任务状态记录在 {callerName} 处捕获到异常（类别 {kind}）");
        FaultKind = kind;
        Status = TaskStatus.Faulted;
        _exceptions.Enqueue(exp);
        Exception = new AggregateException(_exceptions);
    }
}
