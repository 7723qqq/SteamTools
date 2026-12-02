// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Http/LifetimeHttpHandlerCleaner.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// <see cref="LifetimeHttpHandler"/> 清理器
/// </summary>
sealed class LifetimeHttpHandlerCleaner
{
    /// <summary>
    /// 当前监视生命周期的记录的数量
    /// </summary>
    int trackingEntryCount = 0;

    /// <summary>
    /// 确保同时仅运行一个后台清理循环
    /// </summary>
    int cleanupRunning = 0;

    /// <summary>
    /// 监视生命周期的记录队列
    /// </summary>
    private readonly ConcurrentQueue<TrackingEntry> trackingEntries = new();

    /// <summary>
    /// 获取或设置清理的时间间隔
    /// 默认 10s
    /// </summary>
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromSeconds(10d);

    /// <summary>
    /// 添加要清除的 <see cref="LifetimeHttpHandler"/>
    /// </summary>
    /// <param name="handler"></param>
    public void Add(LifetimeHttpHandler handler)
    {
        var entry = new TrackingEntry(handler);
        trackingEntries.Enqueue(entry);
        Interlocked.Increment(ref trackingEntryCount);

        if (Interlocked.CompareExchange(ref cleanupRunning, 1, 0) == 0)
        {
            _ = RunCleanupLoopAsync();
        }
    }

    /// <summary>
    /// 启动清理作业
    /// </summary>
    async Task RunCleanupLoopAsync()
    {
        try
        {
            await Task.Yield();
            while (true)
            {
                if (Cleanup())
                {
                    Interlocked.Exchange(ref cleanupRunning, 0);
                    if (Volatile.Read(ref trackingEntryCount) > 0 &&
                        Interlocked.CompareExchange(ref cleanupRunning, 1, 0) == 0)
                    {
                        continue;
                    }
                    break;
                }
                await Task.Delay(CleanupInterval).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref cleanupRunning, 0);
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// 清理失效的拦截器
    /// 返回是否完全清理
    /// </summary>
    /// <returns></returns>
    bool Cleanup()
    {
        var cleanCount = Volatile.Read(ref trackingEntryCount);
        for (var i = 0; i < cleanCount; i++)
        {
            if (!trackingEntries.TryDequeue(out var entry))
            {
                break;
            }

            if (entry.CanDispose == false)
            {
                trackingEntries.Enqueue(entry);
                continue;
            }

            entry.Dispose();
            if (Interlocked.Decrement(ref trackingEntryCount) <= 0)
            {
                return true;
            }
        }
        return Volatile.Read(ref trackingEntryCount) <= 0;
    }

    public void DisposeAll()
    {
        while (trackingEntries.TryDequeue(out var entry))
        {
            Interlocked.Decrement(ref trackingEntryCount);
            entry.Dispose();
        }
    }

    /// <summary>
    /// 表示监视生命周期的记录
    /// </summary>
    sealed class TrackingEntry : IDisposable
    {
        /// <summary>
        /// 用于释放资源的对象
        /// </summary>
        readonly IDisposable disposable;

        /// <summary>
        /// 监视对象的弱引用
        /// </summary>
        readonly WeakReference weakReference;

        /// <summary>
        /// 获取是否可以释放资源
        /// </summary>
        /// <returns></returns>
        public bool CanDispose => weakReference.IsAlive == false;

        /// <summary>
        /// 监视生命周期的记录
        /// </summary>
        /// <param name="handler">激活状态的httpHandler</param>
        public TrackingEntry(LifetimeHttpHandler handler)
        {
            disposable = handler.InnerHandler!;
            weakReference = new WeakReference(handler);
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            try
            {
                disposable.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}