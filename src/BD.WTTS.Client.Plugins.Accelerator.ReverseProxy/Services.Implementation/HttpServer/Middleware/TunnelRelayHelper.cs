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
            }
        }

        await Task.WhenAll(ObserveAsync(upstreamToClient), ObserveAsync(clientToUpstream)).ConfigureAwait(false);
    }

    static async Task CopyUpstreamToClientAsync(Stream connection, PipeWriter output, CancellationToken cancellationToken)
    {
        while (true)
        {
            var memory = output.GetMemory();
            var bytesRead = await connection.ReadAsync(memory, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
                break;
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
            if (!buffer.IsEmpty)
            {
                if (buffer.IsSingleSegment)
                {
                    await connection.WriteAsync(buffer.First, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    foreach (var segment in buffer)
                    {
                        if (!segment.IsEmpty)
                            await connection.WriteAsync(segment, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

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
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
