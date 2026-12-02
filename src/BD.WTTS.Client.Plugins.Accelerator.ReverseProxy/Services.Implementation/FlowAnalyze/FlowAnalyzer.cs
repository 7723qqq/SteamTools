// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.FlowAnalyze/FlowAnalyzer.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed class FlowAnalyzer : IFlowAnalyzer
{
    const int INTERVAL_SECONDS = 5;
    const int CounterCount = 64;

    readonly FlowQueues readQueues = new(INTERVAL_SECONDS);
    readonly FlowQueues writeQueues = new(INTERVAL_SECONDS);

    /// <summary>
    /// 收到数据
    /// </summary>
    /// <param name="flowType"></param>
    /// <param name="length"></param>
    public void OnFlow(FlowType flowType, int length)
    {
        if (length <= 0)
            return;
        if (flowType == FlowType.Read)
            readQueues.OnFlow(length);
        else
            writeQueues.OnFlow(length);
    }

    /// <summary>
    /// 获取流量分析
    /// </summary>
    /// <returns></returns>
    public FlowStatistics GetFlowStatistics() => new()
    {
        TotalRead = readQueues.GetTotalBytes(),
        TotalWrite = writeQueues.GetTotalBytes(),
        ReadRate = readQueues.GetRate(),
        WriteRate = writeQueues.GetRate(),
    };

    sealed class FlowQueues
    {
        readonly Counter[] counters = new Counter[CounterCount];
        readonly int intervalSeconds;

        public FlowQueues(int intervalSeconds)
        {
            this.intervalSeconds = intervalSeconds;
        }

        public void OnFlow(int length)
        {
            var ticks = Environment.TickCount64 / 1000;
            ref var counter = ref counters[(uint)Environment.CurrentManagedThreadId % CounterCount];
            if (Volatile.Read(ref counter.Ticks) != ticks)
            {
                Volatile.Write(ref counter.Ticks, ticks);
                Volatile.Write(ref counter.Length, 0);
            }
            Interlocked.Add(ref counter.Length, length);
            Interlocked.Add(ref counter.TotalBytes, length);
        }

        public long GetTotalBytes()
        {
            long total = 0;
            for (var i = 0; i < counters.Length; i++)
                total += Volatile.Read(ref counters[i].TotalBytes);
            return total;
        }

        public double GetRate()
        {
            var now = Environment.TickCount64 / 1000;
            long length = 0;
            for (var i = 0; i < counters.Length; i++)
            {
                ref var counter = ref counters[i];
                var ticks = Volatile.Read(ref counter.Ticks);
                if (ticks != 0 && now - ticks < intervalSeconds)
                    length += Volatile.Read(ref counter.Length);
            }
            return length / (double)intervalSeconds;
        }

        // 独占 64 字节缓存行，消除多线程统计时的伪共享与全局计数器争用
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        struct Counter
        {
            [FieldOffset(0)]
            public long Ticks;

            [FieldOffset(8)]
            public long Length;

            [FieldOffset(16)]
            public long TotalBytes;
        }
    }
}
