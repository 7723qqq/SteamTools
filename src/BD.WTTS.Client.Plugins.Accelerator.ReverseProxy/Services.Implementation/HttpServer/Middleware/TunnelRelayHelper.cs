using System.IO.Pipelines;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 双向隧道转发辅助类，确保半关闭传播与双端任务完整收尾后再释放连接流
/// </summary>
static class TunnelRelayHelper
{
    public static async Task RelayAsync(Stream connection, IDuplexPipe transport, CancellationToken cancellationToken)
    {
        Perf36Counters.RecordRelaySession();

        using var relayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var upstreamToClient = CopyUpstreamToClientAsync(connection, transport.Output, relayCts.Token);
        var clientToUpstream = CopyClientToUpstreamAsync(transport.Input, connection, relayCts.Token);

        var completed = await Task.WhenAny(upstreamToClient, clientToUpstream).ConfigureAwait(false);
        if (ReferenceEquals(completed, clientToUpstream))
        {
            if (connection is NetworkStream networkStream)
            {
                try
                {
                    networkStream.Socket.Shutdown(SocketShutdown.Send);
                }
                catch
                {
                    // 对端可能已关闭或重置连接，半关闭失败不影响另一方向的排空收尾，忽略即可
                }
            }
        }
        else
        {
            try
            {
                await transport.Output.CompleteAsync().ConfigureAwait(false);
            }
            catch
            {
                // 管道可能已被对端完成或已取消，完成失败不影响另一方向的排空收尾，忽略即可
            }
        }

        if (completed.IsFaulted || completed.IsCanceled)
        {
            await relayCts.CancelAsync().ConfigureAwait(false);
        }
        else
        {
            // 给对端一个短暂的排空窗口以完成尾包发送，超时后取消另一方向避免挂起
            var other = ReferenceEquals(completed, clientToUpstream) ? upstreamToClient : clientToUpstream;
            using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            drainCts.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await other.WaitAsync(drainCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await relayCts.CancelAsync().ConfigureAwait(false);
            }
            catch
            {
                // 另一方向的失败由下面的 ObserveAsync 统一观察，这里只关心排空是否结束，忽略即可
            }
        }

        await Task.WhenAll(ObserveAsync(upstreamToClient), ObserveAsync(clientToUpstream)).ConfigureAwait(false);
    }

    static async Task CopyUpstreamToClientAsync(Stream connection, PipeWriter output, CancellationToken cancellationToken)
    {
        while (true)
        {
            var memory = output.GetMemory();
            // GetMemory() 的缓冲长度在 Advance / Flush 之后不再可用，先取出来供埋点使用
            var memoryLength = memory.Length;
            var bytesRead = await connection.ReadAsync(memory, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
                break;
            Perf36Counters.RecordUpstreamRound(bytesRead, memoryLength);
            output.Advance(bytesRead);
            var flushResult = await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (flushResult.IsCompleted)
                break;
        }
    }

    static async Task CopyClientToUpstreamAsync(PipeReader input, Stream connection, CancellationToken cancellationToken)
    {
        while (true)
        {
            var result = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            var buffer = result.Buffer;
            var segments = 0;
            if (!buffer.IsEmpty)
            {
                if (buffer.IsSingleSegment)
                {
                    await connection.WriteAsync(buffer.First, cancellationToken).ConfigureAwait(false);
                    segments = 1;
                }
                else
                {
                    foreach (var segment in buffer)
                    {
                        if (!segment.IsEmpty)
                        {
                            await connection.WriteAsync(segment, cancellationToken).ConfigureAwait(false);
                            segments++;
                        }
                    }
                }
            }

            Perf36Counters.RecordDownstreamRound(buffer.Length, segments);
            input.AdvanceTo(buffer.End);
            if (result.IsCompleted)
                break;
        }
    }

    static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 转发被 relayCts 取消属于正常收尾，忽略即可
        }
        catch (IOException)
        {
            // 连接被对端关闭或重置属于隧道正常结束，忽略即可
        }
        catch (ObjectDisposedException)
        {
            // 收尾阶段连接流可能已被释放，忽略即可
        }
    }
}
