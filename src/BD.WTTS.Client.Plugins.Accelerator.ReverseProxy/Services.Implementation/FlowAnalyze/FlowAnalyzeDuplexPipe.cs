// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.FlowAnalyze/FlowAnalyzeDuplexPipe.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 直接装饰 <see cref="IDuplexPipe"/> 统计读写字节数，避免经由 Stream 适配引入额外缓冲拷贝与异步状态机分配
/// </summary>
sealed class FlowAnalyzeDuplexPipe : IDuplexPipe, IAsyncDisposable
{
    public PipeReader Input { get; }

    public PipeWriter Output { get; }

    public FlowAnalyzeDuplexPipe(IDuplexPipe duplexPipe, IFlowAnalyzer flowAnalyzer)
    {
        Input = new FlowAnalyzePipeReader(duplexPipe.Input, flowAnalyzer);
        Output = new FlowAnalyzePipeWriter(duplexPipe.Output, flowAnalyzer);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    sealed class FlowAnalyzePipeReader : PipeReader
    {
        readonly PipeReader inner;
        readonly IFlowAnalyzer flowAnalyzer;
        ReadOnlySequence<byte> lastBuffer;

        public FlowAnalyzePipeReader(PipeReader inner, IFlowAnalyzer flowAnalyzer)
        {
            this.inner = inner;
            this.flowAnalyzer = flowAnalyzer;
        }

        public override bool TryRead(out ReadResult result)
        {
            if (inner.TryRead(out result))
            {
                lastBuffer = result.Buffer;
                return true;
            }
            lastBuffer = default;
            return false;
        }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            var vt = inner.ReadAsync(cancellationToken);
            if (vt.IsCompletedSuccessfully)
            {
                var result = vt.Result;
                lastBuffer = result.Buffer;
                return new ValueTask<ReadResult>(result);
            }
            return AwaitReadAsync(vt);
        }

        protected override ValueTask<ReadResult> ReadAtLeastAsyncCore(int minimumSize, CancellationToken cancellationToken)
        {
            var vt = inner.ReadAtLeastAsync(minimumSize, cancellationToken);
            if (vt.IsCompletedSuccessfully)
            {
                var result = vt.Result;
                lastBuffer = result.Buffer;
                return new ValueTask<ReadResult>(result);
            }
            return AwaitReadAsync(vt);
        }

        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<ReadResult>))]
        async ValueTask<ReadResult> AwaitReadAsync(ValueTask<ReadResult> pending)
        {
            var result = await pending.ConfigureAwait(false);
            lastBuffer = result.Buffer;
            return result;
        }

        public override void AdvanceTo(SequencePosition consumed)
        {
            RecordConsumed(consumed);
            inner.AdvanceTo(consumed);
        }

        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
        {
            RecordConsumed(consumed);
            inner.AdvanceTo(consumed, examined);
        }

        void RecordConsumed(SequencePosition consumed)
        {
            var readBytes = GetConsumedBytes(consumed);
            lastBuffer = default;
            if (readBytes > 0)
                flowAnalyzer.OnFlow(FlowType.Read, (int)Math.Min(readBytes, int.MaxValue));
        }

        long GetConsumedBytes(SequencePosition consumed)
        {
            if (lastBuffer.IsEmpty || consumed.Equals(lastBuffer.Start))
                return 0;
            if (consumed.Equals(lastBuffer.End))
                return lastBuffer.Length;
            return lastBuffer.Slice(lastBuffer.Start, consumed).Length;
        }

        public override void CancelPendingRead() => inner.CancelPendingRead();

        public override void Complete(Exception? exception = null)
        {
            lastBuffer = default;
            inner.Complete(exception);
        }

        public override ValueTask CompleteAsync(Exception? exception = null)
        {
            lastBuffer = default;
            return inner.CompleteAsync(exception);
        }
    }

    sealed class FlowAnalyzePipeWriter : PipeWriter
    {
        readonly PipeWriter inner;
        readonly IFlowAnalyzer flowAnalyzer;

        public FlowAnalyzePipeWriter(PipeWriter inner, IFlowAnalyzer flowAnalyzer)
        {
            this.inner = inner;
            this.flowAnalyzer = flowAnalyzer;
        }

        public override bool CanGetUnflushedBytes => inner.CanGetUnflushedBytes;

        public override long UnflushedBytes => inner.UnflushedBytes;

        public override Memory<byte> GetMemory(int sizeHint = 0) => inner.GetMemory(sizeHint);

        public override Span<byte> GetSpan(int sizeHint = 0) => inner.GetSpan(sizeHint);

        public override void Advance(int bytes)
        {
            if (bytes > 0)
                flowAnalyzer.OnFlow(FlowType.Wirte, bytes);
            inner.Advance(bytes);
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
            => inner.FlushAsync(cancellationToken);

        public override ValueTask<FlushResult> WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            if (source.Length > 0)
                flowAnalyzer.OnFlow(FlowType.Wirte, source.Length);
            return inner.WriteAsync(source, cancellationToken);
        }

        public override void CancelPendingFlush() => inner.CancelPendingFlush();

        public override void Complete(Exception? exception = null) => inner.Complete(exception);

        public override ValueTask CompleteAsync(Exception? exception = null) => inner.CompleteAsync(exception);
    }
}