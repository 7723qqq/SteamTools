#if LINUX
using AppResources = BD.WTTS.Client.Resources.Strings;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed partial class LinuxPlatformServiceImpl : IPlatformService
{
    const string TAG = "LinuxPlatformS";

    public LinuxPlatformServiceImpl()
    {
        // 平台服务依赖关系过于复杂，在构造函数中不得注入任何服务，由函数中延时加载调用服务
    }

    public string? SystemUserPassword { get; set; }

    public async ValueTask<string?> GetSystemUserPasswordIgnoreCacheAsync(sbyte retry)
    {
        TextBoxWindowViewModel vm = null!;
        for (sbyte i = 0; i < retry; i++)
        {
            vm = new()
            {
                Title = AppResources.LinuxSudoTips,
                InputType = TextBoxWindowViewModel.TextBoxInputType.Password,
            };
            var pwd = await TextBoxWindowViewModel.ShowDialogAsync(vm);
            // 用户取消(返回 null)或未输入密码(返回空串)时不写入缓存，保持 null 让下次仍会弹窗
            if (string.IsNullOrEmpty(pwd))
            {
                return SystemUserPassword;
            }
            if (VerifySystemUserPassword(pwd))
            {
                return SystemUserPassword = pwd;
            }
        }
        vm.Title = AppResources.LocalAuth_ProtectionAuth_PasswordError;
        vm.InputType = TextBoxWindowViewModel.TextBoxInputType.ReadOnlyText;
        vm.Show();
        return SystemUserPassword;
    }

    /// <summary>
    /// 验证系统用户密码是否正确
    /// </summary>
    /// <param name="password">系统用户密码</param>
    /// <returns>密码正确返回 <see langword="true"/>，否则返回 <see langword="false"/></returns>
    static bool VerifySystemUserPassword(string password)
    {
        // sudo 的提示与错误信息写入 stderr，不能通过 stdout 判断密码是否正确，必须检查退出码
        // -k 忽略已缓存的凭据，确保每次都实际校验密码；密码通过 stdin 传入，避免出现在命令行中
        try
        {
            using var p = new Process();
            p.StartInfo.FileName = Process2.BinBash;
            p.StartInfo.ArgumentList.Add("-c");
            p.StartInfo.ArgumentList.Add("sudo -S -k true");
            p.StartInfo.RedirectStandardOutput = true;
            p.StartInfo.RedirectStandardInput = true;
            p.StartInfo.UseShellExecute = false;
            p.Start();
            p.StandardInput.WriteLine(password);
            p.StandardInput.Close();
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Exception e)
        {
            e.LogAndShowT(TAG, msg: $"{nameof(VerifySystemUserPassword)} fail.");
            return false;
        }
    }
}
#endif