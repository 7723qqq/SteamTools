// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services;

partial interface IPlatformService
{
    #region SystemUserPassword

#if LINUX
    private const sbyte GetSystemUserPasswordRetry = 3;

    /// <summary>
    /// 获取或设置系统用户密码
    /// </summary>
    string? SystemUserPassword { get; set; }

    /// <summary>
    /// 获取系统用户密码（密码将缓存在 <see cref="SystemUserPassword"/> 中）
    /// </summary>
    /// <param name="retry"></param>
    /// <exception cref="PlatformNotSupportedException"></exception>
    async ValueTask<string?> GetSystemUserPasswordAsync(sbyte retry = GetSystemUserPasswordRetry)
    {
        if (SystemUserPassword == null)
        {
            try
            {
                // 用户取消或密码校验失败时返回 null，不写入缓存，下次仍会弹窗
                SystemUserPassword = await GetSystemUserPasswordIgnoreCacheAsync(retry);
            }
            catch (Exception ex)
            {
                // 对话框链路(ShowDialogAsync / vm.Show)无异常保护，在此兜底避免进程崩溃
                Log.Error(TAG, ex, "GetSystemUserPasswordAsync fail.");
            }
        }
        return SystemUserPassword;
    }

    /// <inheritdoc cref="GetSystemUserPasswordAsync(sbyte)"/>
    async void GetSystemUserPassword(sbyte retry = GetSystemUserPasswordRetry)
    {
        try
        {
            await GetSystemUserPasswordAsync(retry);
        }
        catch (Exception ex)
        {
            // async void 的异常会成为未处理异常并终止进程，必须在此捕获
            Log.Error(TAG, ex, "GetSystemUserPassword fail.");
        }
    }

    /// <summary>
    /// 获取系统用户密码（不进行缓存）
    /// </summary>
    /// <param name="retry"></param>
    /// <returns></returns>
    /// <exception cref="PlatformNotSupportedException"></exception>
    protected ValueTask<string?> GetSystemUserPasswordIgnoreCacheAsync(sbyte retry = GetSystemUserPasswordRetry)
        => throw new PlatformNotSupportedException();

#if DEBUG
    [Obsolete("use GetSystemUserPasswordAsync", true)]
    async void TryGetSystemUserPassword(sbyte retry = GetSystemUserPasswordRetry) => await GetSystemUserPasswordAsync(retry);
#endif
#endif

    #endregion
}