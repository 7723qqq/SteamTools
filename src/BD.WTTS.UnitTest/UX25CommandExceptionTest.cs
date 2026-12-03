using System.Reactive.Concurrency;
using ReactiveUI.Reactive;
using ReactiveUI.Reactive.Builder;

namespace BD.WTTS.UnitTest;

/// <summary>
/// UX25：命令异常路径依赖的 ReactiveUI 语义。
/// <para>
/// 命令体抛出的异常不会自己冒泡：<c>ReactiveCommand</c> 只在 <c>ThrownExceptions</c> 有订阅者时把异常交给订阅者，
/// 否则交给 <c>RxState.DefaultExceptionHandler</c>，默认处理器会在主线程调度器上重新抛出 <c>UnhandledErrorException</c>，
/// 从调度器回调逃逸后终止进程（见 <c>Startup.GlobalExceptionHandler</c> 里的兜底）。
/// </para>
/// <para>
/// 因此生产代码必须同时满足两点：命令用 <c>CreateFromTask</c> 创建（<c>ReactiveCommand.Create</c> 传入
/// <c>Func&lt;Task&gt;</c> 会绑定到 <c>Create&lt;TResult&gt;(Func&lt;TResult&gt;)</c>，命令立即完成、
/// 返回的 Task 无人观察，失败完全静默），并且订阅 <c>ThrownExceptions</c>。
/// 这里锁定这两点依赖的语义，ReactiveUI 升级后行为变化时能立刻发现。
/// </para>
/// </summary>
[NonParallelizable]
public sealed class UX25CommandExceptionTest
{
    [OneTimeSetUp]
    public void InitializeReactiveUI()
        => RxAppBuilder.CreateReactiveUIBuilder().WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();

    [Test]
    public async Task CreateFromTaskDeliversCommandExceptionsToThrownExceptions()
    {
        var command = ReactiveCommand.CreateFromTask(() => Task.FromException(new InvalidOperationException("boom")));
        var received = new TaskCompletionSource<Exception>();
        using var subscription = command.ThrownExceptions.Subscribe(ex => received.TrySetResult(ex));
        using var execution = command.Execute().Subscribe();

        var captured = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(captured, Is.TypeOf<InvalidOperationException>());
        Assert.That(captured.Message, Is.EqualTo("boom"));
    }

    [Test]
    public async Task CreateFromTaskWithParameterDeliversCommandExceptionsToThrownExceptions()
    {
        var command = ReactiveCommand.CreateFromTask<string>(static _ => Task.FromException(new InvalidOperationException("boom")));
        var received = new TaskCompletionSource<Exception>();
        using var subscription = command.ThrownExceptions.Subscribe(ex => received.TrySetResult(ex));
        using var execution = command.Execute("https://example.com").Subscribe();

        var captured = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(captured, Is.TypeOf<InvalidOperationException>());
    }

    /// <summary>
    /// <c>ReactiveCommand.Create(Func&lt;Task&gt;)</c> 绑定到 <c>Create&lt;TResult&gt;(Func&lt;TResult&gt;)</c>：
    /// 命令把 Task 当成结果返回，Task 的异常永远不会进入 <c>ThrownExceptions</c>，失败完全静默。
    /// 这正是 UX25 把 <c>SelectASFProgramLocationAsync</c> 等改成 <c>CreateFromTask</c> 的原因。
    /// </summary>
    [Test]
    public async Task CreateWithFuncTaskNeverDeliversExceptionsToThrownExceptions()
    {
        var command = ReactiveCommand.Create(() => Task.FromException(new InvalidOperationException("boom")));
        var delivered = false;
        Task? result = null;
        using var subscription = command.ThrownExceptions.Subscribe(_ => delivered = true);
        using var execution = command.Execute().Subscribe(task => result = task);

        await Task.Delay(200);

        Assert.That(delivered, Is.False);
        // 命令确实把失败的 Task 当成结果返回了，只是没有人观察它
        Assert.That(result, Is.Not.Null);
        Assert.That(result!.IsFaulted, Is.True);
        // 测试进程里自行观察，避免留下未观察的任务异常
        _ = result.Exception;
    }
}
