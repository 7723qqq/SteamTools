using System.Diagnostics;
using BD.WTTS.Models;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 无边框窗口页的 <c>IsHasProcessExits</c>：既要判定"目标窗口所属进程仍存活且不是本进程"，
/// 也不能在每次调用时泄漏一个 <c>Process.GetCurrentProcess()</c> 进程句柄。
/// <para>
/// 绑定的是生产程序集 BD.WTTS.Client 里的 <c>BD.WTTS.Models.HandleWindowExtensions</c>：
/// GameTools 那份同名的源码副本已删除（QUAL27），本测试不再链接任何源码，
/// 显式以静态方法调用，避免与扩展方法形式的调用产生歧义。
/// </para>
/// </summary>
[NonParallelizable]
public sealed class GM12HandleWindowExtensionsTest
{
    static NativeWindowModel Window(Process? process, string? name) =>
        new(IntPtr.Zero, "title", "class", process, null, name);

    static Process StartOwnedChild()
    {
        var start = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows())
        {
            start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            start.ArgumentList.Add("/d");
            start.ArgumentList.Add("/q");
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("set /p finish=");
        }
        else
        {
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("read finish");
        }
        return Process.Start(start) ?? throw new InvalidOperationException("Owned shell did not start.");
    }

    [Test]
    public void LiveForeignProcessIsReportedAsAlive()
    {
        using var child = StartOwnedChild();
        try
        {
            Assert.That(HandleWindowExtensions.IsHasProcessExits(Window(child, child.ProcessName)), Is.False);
        }
        finally
        {
            child.Kill();
            child.WaitForExit(5000);
        }
    }

    [Test]
    public void ExitedOrMissingProcessIsReportedAsGone()
    {
        var exited = StartOwnedChild();
        // 进程退出后再读 ProcessName 会抛 InvalidOperationException，必须先取好名称
        var exitedName = exited.ProcessName;
        exited.StandardInput.WriteLine();
        exited.StandardInput.Flush();
        Assert.That(exited.WaitForExit(5000), Is.True, "子进程应当退出");
        using (exited)
        {
            Assert.That(HandleWindowExtensions.IsHasProcessExits(Window(exited, exitedName)), Is.True);
        }

        // 窗口没有关联进程时同样视为"没有进程"
        Assert.That(HandleWindowExtensions.IsHasProcessExits(Window(null, "anything")), Is.True);
    }

    [Test]
    public void CurrentProcessIsNeverTreatedAsKillable()
    {
        using var current = Process.GetCurrentProcess();
        Assert.That(HandleWindowExtensions.IsHasProcessExits(Window(current, current.ProcessName)), Is.True);
    }

    /// <summary>
    /// 被测类型必须来自生产程序集，而不是链接进测试工程的源码副本：
    /// GameTools 的副本删除后，<c>BorderlessGamePageViewModel.KillWindow</c> 里的 <c>SelectWindow.Kill()</c>
    /// 解析到的就是这份实现。
    /// </summary>
    [Test]
    public void TheExtensionMethodsComeFromTheProductionAssembly()
    {
        var type = typeof(HandleWindowExtensions);
        Assert.Multiple(() =>
        {
            Assert.That(type.Assembly, Is.SameAs(typeof(NativeWindowModel).Assembly));
            Assert.That(type.Assembly, Is.Not.SameAs(typeof(GM12HandleWindowExtensionsTest).Assembly));
        });
    }

    /// <summary>
    /// 反复调用不应让当前进程的句柄表增长。
    /// 实测说明：把生产代码还原成修复前写法（不释放 <c>Process.GetCurrentProcess()</c>）后本用例同样通过——
    /// .NET 读取 <c>ProcessName</c> 时使用临时句柄并自行释放，所以这里量不到操作系统句柄泄漏，
    /// <c>using</c> 的价值是确定性的资源释放而不是修复一个可测量的泄漏。本用例是卫生性检查，
    /// 锁定的是上面三个行为断言。
    /// </summary>
    [Test]
    public void RepeatedCallsDoNotGrowTheProcessHandleTable()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("句柄计数仅在 Windows 上可用");

        using var child = StartOwnedChild();
        try
        {
            var window = Window(child, child.ProcessName);
            // 预热一次，排除首次调用带来的 JIT 与缓存开销
            Assert.That(HandleWindowExtensions.IsHasProcessExits(window), Is.False);

            int before, after;
            using (var current = Process.GetCurrentProcess())
                before = current.HandleCount;

            for (var i = 0; i < 200; i++)
                Assert.That(HandleWindowExtensions.IsHasProcessExits(window), Is.False);

            using (var current = Process.GetCurrentProcess())
                after = current.HandleCount;

            Assert.That(after - before, Is.LessThan(20), $"当前进程句柄数从 {before} 增长到 {after}");
        }
        finally
        {
            child.Kill();
            child.WaitForExit(5000);
        }
    }
}
