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
        // Steam 侧的确认现在是带复选框的 TaskDialog（ShowTaskDialogAsync），Basic 侧仍是 MessageBox.ShowAsync，
        // 两个平台都只能弹一次确认。
        Assert.Multiple(() =>
        {
            Assert.That(CountConfirmCalls(SteamMethod("DeleteAccountInfo")), Is.EqualTo(1),
                "Steam 删除账号只能有一次确认。");
            Assert.That(CountConfirmCalls(BasicMethod("DeleteAccountInfo")), Is.EqualTo(1),
                "Basic 删除账号只能有一次确认，两平台确认深度必须一致。");
        });
    }

    [Test]
    public void DeletingASteamAccountPassesTheRuntimeCheckBoxState()
    {
        var call = FindCall(SteamMethod("DeleteAccountInfo"), "DeleteLocalUserData");
        Assert.That(call, Is.GreaterThan(0), "删除账号必须调用 DeleteLocalUserData 移除 loginusers.vdf 里的记录。");
        // isDeleteUserData 必须来自对话框里的复选框：硬编码 false（0x16 = ldc.i4.0）会永久失去
        // 「连同 userdata/<id32> 一起删除」的能力，硬编码 true（0x17 = ldc.i4.1）会让默认删除变成不可恢复。
        var preceding = CallPrecedingByte(SteamMethod("DeleteAccountInfo"), call);
        Assert.That(preceding, Is.Not.EqualTo((byte)0x16),
            "isDeleteUserData 不得硬编码 false，否则勾选复选框也不会删除本地 Steam 缓存数据。");
        Assert.That(preceding, Is.Not.EqualTo((byte)0x17),
            "isDeleteUserData 不得硬编码 true，否则默认就会不可恢复地删除 userdata/<id32>。");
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

    /// <summary>
    /// 「取消 = 不删除」的控制流不变量：删除动作必须排在确认判定之后，且两者之间有条件跳转把守。
    /// </summary>
    /// <remarks>
    /// 只断言 <see cref="ShouldDeleteAccount"/> 的谓词行为不够：把 <c>DeleteLocalUserData</c> /
    /// <c>Accounts.Remove</c> / <c>SteamUsers.RemoveKey</c> 挪到确认判定之前，现有的调用次数与实参断言仍然通过。
    /// </remarks>
    [Test]
    public void DeletingIsGuardedByTheConfirmationResult()
    {
        var method = SteamMethod("DeleteAccountInfo");
        var confirm = FindConfirmCall(method);
        var decide = FindCall(method, "ShouldDeleteAccount");
        var deleteUserData = FindCall(method, "DeleteLocalUserData");
        var removeAccount = FindCall(method, "Remove");
        var removeKey = FindCall(method, "RemoveKey");

        Assert.Multiple(() =>
        {
            Assert.That(confirm, Is.GreaterThan(0), "删除账号必须先弹确认框。");
            Assert.That(decide, Is.GreaterThan(confirm), "确认结果必须先经过 ShouldDeleteAccount 判定。");
            Assert.That(deleteUserData, Is.GreaterThan(decide), "移除 loginusers.vdf 记录必须排在确认判定之后。");
            Assert.That(removeAccount, Is.GreaterThan(decide), "从账号列表移除必须排在确认判定之后。");
            Assert.That(removeKey, Is.GreaterThan(decide), "从 Steam 用户缓存移除必须排在确认判定之后。");
            Assert.That(FindConditionalBranch(method, decide, deleteUserData), Is.Not.Null,
                "确认判定与删除之间必须有条件跳转，否则取消时仍会执行删除。");
        });
    }

    /// <summary>
    /// 结束 Steam 进程失败时必须在写 vdf / 启动 Steam 之前中止并提示。
    /// </summary>
    [Test]
    public void SteamSwitchAbortsBeforeWritingWhenKillingSteamFails()
    {
        var method = SteamMethod("SwapToAccountCore");
        var kill = FindCall(method, "KillPlatformProcess");
        var setUser = FindCall(method, "SetSteamCurrentUserAsync");
        var updateUserData = FindCall(method, "UpdateLocalUserData");
        var run = FindCall(method, "RunPlatformProcess");
        // 三个写入动作都不存在时用 int.MaxValue 兜底，让下面的断言给出可读的失败信息而不是抛 InvalidOperationException
        var firstWrite = new[] { setUser, updateUserData, run }.Where(static offset => offset > 0)
            .DefaultIfEmpty(int.MaxValue).Min();

        Assert.Multiple(() =>
        {
            Assert.That(kill, Is.GreaterThan(0), "切换必须先结束 Steam 进程。");
            Assert.That(setUser, Is.GreaterThan(kill), "写 AutoLoginUser 必须排在结束进程之后。");
            Assert.That(updateUserData, Is.GreaterThan(kill), "写 loginusers.vdf 必须排在结束进程之后。");
            Assert.That(run, Is.GreaterThan(kill), "启动 Steam 必须排在结束进程之后。");
            Assert.That(FindConditionalBranch(method, kill, firstWrite), Is.Not.Null,
                "结束进程的结果必须被判断，否则失败时仍会写 vdf 并启动 Steam。");
            Assert.That(FindCall(method, "get_Error_EndProcessFailed_", kill, firstWrite), Is.GreaterThan(0),
                "结束进程失败必须提示 Error_EndProcessFailed_（与 Basic 侧同一条资源）。");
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
    /// 统计方法体里弹出的确认对话框次数：Steam 侧用带复选框的 TaskDialog，Basic 侧用 MessageBox。
    /// </summary>
    static int CountConfirmCalls(MethodInfo method) =>
        CountCalls(method, "ShowTaskDialogAsync") + CountCalls(method, "ShowAsync");

    /// <summary>
    /// 返回方法体里第一个确认对话框调用的指令偏移，没有则返回 -1。
    /// </summary>
    static int FindConfirmCall(MethodInfo method)
    {
        var taskDialog = FindCall(method, "ShowTaskDialogAsync");
        return taskDialog > 0 ? taskDialog : FindCall(method, "ShowAsync");
    }

    /// <summary>
    /// 返回方法体里第一个对指定名称方法的调用指令偏移，没有则返回 -1。
    /// </summary>
    /// <param name="afterOffset">只接受偏移大于该值的调用，默认 -1 即不限制。</param>
    /// <param name="beforeOffset">只接受偏移小于该值的调用。</param>
    static int FindCall(MethodInfo method, string calleeName, int afterOffset = -1, int beforeOffset = int.MaxValue)
    {
        foreach (var (offset, callee) in EnumerateCalls(method))
            if (callee.Name == calleeName && offset > afterOffset && offset < beforeOffset)
                return offset;
        return -1;
    }

    /// <summary>
    /// 返回 (afterOffset, beforeOffset) 区间内第一个条件跳转指令的偏移，没有则返回 null。
    /// </summary>
    /// <remarks>
    /// 只认 brfalse/brtrue（短与长两种形式），并要求跳转目标落在方法体内，藉此过滤掉操作数字节造成的误判。
    /// </remarks>
    static int? FindConditionalBranch(MethodInfo method, int afterOffset, int beforeOffset)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        for (var i = afterOffset + 1; i < beforeOffset && i + 1 < il.Length; i++)
        {
            int target;
            switch (il[i])
            {
                case 0x2C: // brfalse.s
                case 0x2D: // brtrue.s
                    target = i + 2 + (sbyte)il[i + 1];
                    break;
                case 0x39: // brfalse
                case 0x3A: // brtrue
                    if (i + 5 > il.Length) return null;
                    target = i + 5 + BitConverter.ToInt32(il, i + 1);
                    break;
                default:
                    continue;
            }

            if (target >= 0 && target <= il.Length)
                return i;
        }

        return null;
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
