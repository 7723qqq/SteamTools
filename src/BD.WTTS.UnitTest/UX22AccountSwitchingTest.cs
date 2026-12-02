using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using BD.WTTS.UI;

namespace BD.WTTS.UnitTest;

/// <summary>
/// UX22 账号切换与删除确认回归测试：Steam 删除账号的确认语义、两平台确认深度、结束进程句柄释放。
/// </summary>
/// <remarks>
/// GameAccount 插件没有向测试程序集开放 internal，所以这里的判定方法与 IL 检查都通过反射完成，
/// 不执行任何真实的删除或结束进程操作。
/// </remarks>
public sealed class UX22AccountSwitchingTest
{
    [Test]
    public void CancellingTheConfirmationNeverDeletesTheSteamAccount()
    {
        Assert.That(
            ShouldDeleteAccount(MessageBox.Result.Cancel, @"C:\Steam", @"C:\Steam"),
            Is.False,
            "取消确认框必须等于不删除账号。");
    }

    [Test]
    public void ConfirmingDeletesTheSteamAccount()
    {
        Assert.That(
            ShouldDeleteAccount(MessageBox.Result.OK, @"C:\Steam", @"C:\Steam"),
            Is.True,
            "唯一一次确认点了确定才允许删除。");
    }

    [Test]
    public void ConfirmationIsIgnoredWhenTheSteamPathChangedWhileTheDialogWasOpen()
    {
        Assert.That(
            ShouldDeleteAccount(MessageBox.Result.OK, @"C:\Steam", @"D:\Steam"),
            Is.False,
            "确认期间 Steam 路径被改动时不能删除，否则会写到错误的 Steam 目录。");
    }

    [Test]
    public void BothPlatformsAskExactlyOnceBeforeDeletingAnAccount()
    {
        // 修复前 Steam 侧会问两次，且第二次的「取消」仍然删除账号。
        Assert.Multiple(() =>
        {
            Assert.That(CountCalls(SteamMethod("DeleteAccountInfo"), "ShowAsync"), Is.EqualTo(1),
                "Steam 删除账号只能有一次确认。");
            Assert.That(CountCalls(BasicMethod("DeleteAccountInfo"), "ShowAsync"), Is.EqualTo(1),
                "Basic 删除账号只能有一次确认，两平台确认深度必须一致。");
        });
    }

    [Test]
    public void DeletingASteamAccountKeepsTheLocalSteamUserData()
    {
        var call = FindCall(SteamMethod("DeleteAccountInfo"), "DeleteLocalUserData");
        Assert.That(call, Is.GreaterThan(0), "删除账号必须调用 DeleteLocalUserData 移除 loginusers.vdf 里的记录。");
        // 0x16 = ldc.i4.0，即 isDeleteUserData: false；递归删除 userdata/<id32> 不可逆，不能在只确认「删除记录」时执行。
        Assert.That(CallPrecedingByte(SteamMethod("DeleteAccountInfo"), call), Is.EqualTo((byte)0x16),
            "删除账号只能移除账号记录，必须保留本地 Steam 缓存数据（isDeleteUserData: false）。");
    }

    [Test]
    public void BothKillProcessCopiesDisposeEveryProcessHandle()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CallsProcessDispose(IpcKillProcesses()),
                Is.True,
                "IPC 路径的 KillProcesses 必须释放 Process 句柄。");
            Assert.That(CallsProcessDispose(BasicMethod("KillPlatformProcessCore")),
                Is.True,
                "Basic 路径的 KillPlatformProcessCore 必须释放 Process 句柄。");
        });
    }

    static bool ShouldDeleteAccount(MessageBox.Result confirmResult, string? pathBeforeConfirm, string? pathAfterConfirm)
    {
        var method = typeof(SteamPlatformSwitcher).GetMethod("ShouldDeleteAccount",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, "SteamPlatformSwitcher.ShouldDeleteAccount 不存在，删除确认判定失去回归保护。");
        return (bool)method!.Invoke(null, new object?[] { confirmResult, pathBeforeConfirm, pathAfterConfirm })!;
    }

    static MethodInfo SteamMethod(string name)
    {
        var method = typeof(SteamPlatformSwitcher).GetMethod(name,
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, $"SteamPlatformSwitcher.{name} 不存在。");
        return method!;
    }

    static MethodInfo BasicMethod(string name)
    {
        var method = typeof(BasicPlatformSwitcher).GetMethod(name,
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, $"BasicPlatformSwitcher.{name} 不存在。");
        return method!;
    }

    static MethodInfo IpcKillProcesses()
    {
        var method = typeof(IPCPlatformService).GetMethod("KillProcesses",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, "IPCPlatformService.KillProcesses 不存在。");
        return method!;
    }

    /// <summary>
    /// 统计方法体里对指定名称方法的调用次数。
    /// </summary>
    static int CountCalls(MethodInfo method, string calleeName) =>
        EnumerateCalls(method).Count(call => call.Callee.Name == calleeName);

    /// <summary>
    /// 返回方法体里第一个对指定名称方法的调用指令偏移，没有则返回 -1。
    /// </summary>
    static int FindCall(MethodInfo method, string calleeName)
    {
        foreach (var (offset, callee) in EnumerateCalls(method))
            if (callee.Name == calleeName)
                return offset;
        return -1;
    }

    static byte CallPrecedingByte(MethodInfo method, int callOffset)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        Assert.That(callOffset, Is.GreaterThan(0));
        return il[callOffset - 1];
    }

    static bool CallsProcessDispose(MethodInfo method) =>
        EnumerateCalls(method).Any(static call => call.Callee.Name == nameof(IDisposable.Dispose) &&
            (call.Callee.DeclaringType == typeof(Process) ||
             call.Callee.DeclaringType == typeof(Component) ||
             call.Callee.DeclaringType == typeof(IDisposable)));

    static IEnumerable<(int Offset, MethodBase Callee)> EnumerateCalls(MethodInfo method)
    {
        var body = method.GetMethodBody();
        if (body == null)
            yield break;

        var il = body.GetILAsByteArray()!;
        var module = method.Module;
        for (var i = 0; i + 4 < il.Length; i++)
        {
            // 0x28 = call，0x6F = callvirt
            if (il[i] is not (0x28 or 0x6F))
                continue;

            MethodBase? callee = null;
            try
            {
                callee = module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
            }
            catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or MissingMethodException)
            {
                // 字节流里不是合法的方法令牌，按字节对齐继续扫描即可
            }

            if (callee != null)
                yield return (i, callee);
        }
    }
}
