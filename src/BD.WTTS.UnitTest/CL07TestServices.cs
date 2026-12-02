using BD.WTTS.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace BD.WTTS.UnitTest;

/// <summary>
/// CL07 回归测试共用的依赖注入配置
/// </summary>
/// <remarks>
/// <para>
/// <see cref="GeneralSettings"/> 的静态构造函数会从 <see cref="Ioc"/> 解析
/// <c>IOptionsMonitor&lt;GeneralSettings_&gt;</c>，因此测试必须先配置容器。
/// </para>
/// <para>
/// 这里把 <c>MessagePopupNotification</c> 预置为 <see langword="false"/>，
/// 让 <see cref="NoticeService.VerifyNotificationsHasRead"/> 不进入系统通知分支，
/// 测试因此既不需要注册通知服务，也不会写回用户的设置文件。
/// </para>
/// </remarks>
internal static class CL07TestServices
{
    static readonly object sync = new();
    static bool configured;

    public static void EnsureConfigured()
    {
        lock (sync)
        {
            if (configured)
                return;
            configured = true;

            // Ioc.ConfigureServices 内部使用 CompareExchange，重复调用是幂等的。
            Ioc.ConfigureServices(services =>
            {
                services.AddOptions();
                services.AddLogging();
                services.Configure<GeneralSettings_>(static settings =>
                {
                    settings.MessagePopupNotification = false;
                });
            });
        }
    }
}
