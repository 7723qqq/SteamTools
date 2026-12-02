using BD.WTTS.Properties;
using BD.WTTS.UI.Views.Pages;
using CreateHttpHandlerArgs = System.ValueTuple<
    bool,
    System.Net.DecompressionMethods,
    System.Net.CookieContainer,
    System.Net.IWebProxy?,
    int>;

namespace BD.WTTS.Plugins;

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
[CompositionExport(typeof(IPlugin))]
#endif
public sealed class Plugin : PluginBase<Plugin>, IPlugin
{
    const string moduleName = AssemblyInfo.ArchiSteamFarmPlus;

    public override Guid Id => Guid.Parse(AssemblyInfo.ArchiSteamFarmPlusId);

    public sealed override string UniqueEnglishName => moduleName;

    public override string Name => BDStrings.ArchiSteamFarmPlus;

    public override string? NameResourceKey => nameof(BD.WTTS.Client.Resources.Strings.ArchiSteamFarmPlus);

    protected sealed override string? AuthorOriginalString => null;

    public sealed override string Description => BD.WTTS.Client.Resources.Strings.L10nAsf_Text105;

    public override string? DescriptionResourceKey => nameof(BD.WTTS.Client.Resources.Strings.L10nAsf_Text105);

    public sealed override object? Icon => Resources.asf;

    public override IEnumerable<MenuTabItemViewModel>? GetMenuTabItems()
    {
        yield return new MenuTabItemViewModel(this, nameof(BDStrings.ArchiSteamFarmPlus))
        {
            PageType = typeof(MainFramePage),
            IsResourceGet = true,
            //IconKey = "GameConsole",
            IconKey = Icon
        };
    }

    public override void ConfigureDemandServices(IServiceCollection services, Startup startup)
    {
        if (startup.HasSteam)
        {
            // ASF Service
            services.AddArchiSteamFarmService();
        }
    }

    public override void ConfigureRequiredServices(IServiceCollection services, Startup startup)
    {
        //ArchiSteamFarm.Web.WebBrowser.CreateHttpHandlerDelegate = CreateHttpHandler;
    }

    /// <summary>
    /// 用于 <see cref="ArchiSteamFarm"/> 的 <see cref="HttpMessageHandler"/>
    /// </summary>
    /// <param name="args"></param>
    /// <returns></returns>
    static HttpMessageHandler? CreateHttpHandler(CreateHttpHandlerArgs args)
    {
        var proxy = args.Item4;
        var useProxy = GeneralHttpClientFactory.UseWebProxy(proxy);
        var setMaxConnectionsPerServer = !(args.Item5 < 1);  // https://github.com/dotnet/runtime/blob/v6.0.0/src/libraries/System.Net.Http/src/System/Net/Http/SocketsHttpHandler/SocketsHttpHandler.cs#L157
#if NETCOREAPP2_1_OR_GREATER
        {
            var handler = new SocketsHttpHandler()
            {
                AllowAutoRedirect = args.Item1,
                AutomaticDecompression = args.Item2,
                CookieContainer = args.Item3,
            };
            if (useProxy)
            {
                handler.Proxy = proxy;
                handler.UseProxy = true;
            }
            if (setMaxConnectionsPerServer)
            {
                handler.MaxConnectionsPerServer = args.Item5;
            }
            return handler;
        }
#elif ANDROID
        var handler = PlatformHttpMessageHandlerBuilder.CreateAndroidClientHandler(new()
        {
            AllowAutoRedirect = args.Item1,
            AutomaticDecompression = args.Item2,
            CookieContainer = args.Item3,
        });
        if (useProxy)
        {
            handler.Proxy = proxy;
            handler.UseProxy = true;
        }
        if (setMaxConnectionsPerServer)
        {
            handler.MaxConnectionsPerServer = args.Item5;
        }
        return handler;
#else
        return null!;
#endif
    }

    public override void OnAddAutoMapper(IMapperConfigurationExpression cfg)
    {

    }

    public override IEnumerable<(Action<IServiceCollection>? @delegate, bool isInvalid, string name)>? GetConfiguration(bool directoryExists)
    {
        yield return GetConfiguration<ASFSettings_>(directoryExists);
    }

    public override async ValueTask OnExit()
    {
        if (ArchiSteamFarmServiceImpl.ASFProcessId is { } processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                // 进程号会被系统回收复用，必须确认目标仍然是 ASF，否则会结束掉无关进程
                if (IsArchiSteamFarmProcess(process, ArchiSteamFarmServiceImpl.ASFProcessExecuteFilePath))
                    process.Kill();
            }
            catch (ArgumentException)
            {
                // 进程已经退出
            }
            catch (Exception ex)
            {
                Log.Error(nameof(Plugin), ex, nameof(OnExit));
            }
        }
        await base.OnExit();
    }

    /// <summary>
    /// 判断进程是否为启动 ASF 时使用的可执行文件
    /// </summary>
    /// <param name="process">进程号对应的进程</param>
    /// <param name="executeFilePath">启动 ASF 进程时使用的可执行文件路径</param>
    static bool IsArchiSteamFarmProcess(Process process, string? executeFilePath)
    {
        try
        {
            var fileName = process.MainModule?.FileName;
            if (string.IsNullOrEmpty(executeFilePath) || string.IsNullOrEmpty(fileName))
                return false;
            return string.Equals(Path.GetFullPath(fileName), Path.GetFullPath(executeFilePath), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // 读取进程模块信息失败（权限不足等）时无法确认目标进程，放弃结束
            return false;
        }
    }
}
