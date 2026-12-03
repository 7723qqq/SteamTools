using System.Collections;
using System.Reflection;
using System.Text;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL30 命令注册结果快照（拆分 <c>Startup.ConfigureCommands</c> 之前先建立）。
/// <para>
/// <c>ConfigureCommands</c> 只构造命令对象并绑定动作，不执行任何动作，因此可以在测试里直接调用真实的
/// 生产方法，把整棵命令树（子命令注册顺序、每个命令的选项顺序、选项名称 / 描述 / 必需性 / 默认值工厂 /
/// 别名、是否绑定了动作）打印成文本与基线逐字比对。
/// </para>
/// <para>
/// 这个快照对"把一个长方法拆成每个命令一个方法"是免疫的：只要注册顺序与语义不变，文本就不变；
/// 一旦有人在拆分时调整了注册顺序、漏掉一个选项或漏绑动作，这里立刻失败。
/// </para>
/// <para>
/// 基线按编译配置各录一份：<c>debug</c> 命令来自 <c>#if DEBUG</c>，只在 Debug 下注册，
/// 因此 Release 的命令树少一个子命令。这里用 <c>#if DEBUG</c> 选基线，两种配置都逐字比对；
/// <see cref="DebugOnlyCommandPresenceMatchesTheBuildConfiguration"/> 另外守住
/// "测试程序集与被测程序集的编译配置一致"，避免拿错基线时静默通过。
/// </para>
/// <para>
/// 设置环境变量 <c>QUAL30_DUMP=1</c> 时把当前实际结果写到测试输出目录的
/// <c>qual30-command-tree.txt</c>。有意改动注册结果时，必须在 Debug 与 Release 下各跑一次 dump
/// 并分别更新两份基线。
/// </para>
/// </summary>
[NonParallelizable]
public sealed class QUAL30CommandRegistrationSnapshotTest
{
    /// <summary>
    /// <see cref="Startup"/> 是抽象类，且构造函数会把实例写入静态字段（其它测试同样这么做）。
    /// 这里只需要一个能调用 <c>ConfigureCommands</c> 的实例，三个抽象成员都不会被调用。
    /// </summary>
    sealed class SnapshotStartup : Startup
    {
        public SnapshotStartup() : base([])
        {
        }

        protected override void ConfigureDemandServices(IServiceCollection services) { }

        protected override void ConfigureRequiredServices(IServiceCollection services) { }

        protected override void StartUIApplication() { }

        protected override ActiveUserRecordDTO GetActiveUserRecord() => default!;
    }

    static bool DumpMode => Environment.GetEnvironmentVariable("QUAL30_DUMP") == "1";

    static string DumpPath => Path.Combine(AppContext.BaseDirectory, "qual30-command-tree.txt");

    static object BuildRootCommand()
    {
        var method = typeof(Startup).GetMethod("ConfigureCommands",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.That(method, Is.Not.Null, "Startup.ConfigureCommands 不存在，命令注册入口被改名或删除。");

        // RootCommand 由方法签名给出，用 Activator 构造，测试本身不依赖 System.CommandLine 的具体版本
        var rootCommandType = method!.GetParameters()[0].ParameterType;
        object rootCommand;
        try
        {
            rootCommand = Activator.CreateInstance(rootCommandType, "QUAL30 snapshot")!;
        }
        catch (MissingMethodException)
        {
            rootCommand = Activator.CreateInstance(rootCommandType)!;
        }
        method.Invoke(new SnapshotStartup(), [rootCommand]);
        return rootCommand;
    }

    [Test]
    public void CommandTreeMatchesTheSnapshot()
    {
        var actual = Dump(BuildRootCommand());

        if (DumpMode)
        {
            File.WriteAllText(DumpPath, actual);
            Assert.Pass($"命令树已写入 {DumpPath}");
        }

        Assert.That(Normalize(actual), Is.EqualTo(Normalize(ExpectedCommandTree)));
    }

    /// <summary>
    /// 注册顺序单独再断言一次：命令树快照里顺序只是隐含在文本中，这里给出可读的期望列表，
    /// 让"顺序被调整"这种回归在失败信息里一眼可见。
    /// </summary>
    [Test]
    public void SubcommandsAreRegisteredInTheExpectedOrder()
    {
        var names = GetEnumerable(BuildRootCommand(), "Subcommands")
            .Select(static x => (string?)Get(x, "Name"))
            .ToArray();

        Assert.That(names, Is.EqualTo(ExpectedSubcommandOrder));
    }

    /// <summary>
    /// 基线用 <c>#if DEBUG</c> 选择，必须保证被测程序集与测试程序集是同一个配置编译出来的，
    /// 否则会拿错基线；<c>debug</c> 命令是否存在就是最直接的探针。
    /// </summary>
    [Test]
    public void DebugOnlyCommandPresenceMatchesTheBuildConfiguration()
    {
        var names = GetEnumerable(BuildRootCommand(), "Subcommands")
            .Select(static x => (string?)Get(x, "Name"))
            .ToArray();

#if DEBUG
        Assert.That(names, Does.Contain("debug"),
            "Debug 配置下必须注册 #if DEBUG 的 debug 命令；被测程序集可能不是 Debug 编译的。");
#else
        Assert.That(names, Does.Not.Contain("debug"),
            "Release 配置下不得出现 #if DEBUG 的 debug 命令；被测程序集可能不是 Release 编译的。");
#endif
    }

#if DEBUG
    const string ExpectedCommandTree =
"""
subcommands=11
command debug | description=调试 | aliases= | action=set
  option -args | description=测试参数 | aliases= | required=False | value=String | default=factory
command main | description= | aliases= | action=set
command devtools | description= | aliases= | action=set
  option -disable_gpu | description=禁用 GPU 硬件加速 | aliases= | required=False | value=Boolean | default=factory
  option -use_wgl | description=使用 Native OpenGL（仅 Windows） | aliases= | required=False | value=Boolean | default=factory
  option -use_localhost | description=使用本机服务端 | aliases= | required=False | value=Boolean | default=factory
  option -steamrun | description=Steam 内启动 | aliases= | required=False | value=Boolean | default=factory
command c | description=common | aliases= | action=set
  option -silence | description=静默启动（不弹窗口） | aliases= | required=False | value=Boolean | default=factory
  option -steamrun | description=Steam 内启动 | aliases= | required=False | value=Boolean | default=factory
command steam | description=Steam 相关操作 | aliases= | action=set
  option -account | description=指定对应 Steam 用户名 | aliases= | required=False | value=String | default=none
command app | description=运行 Steam 应用 | aliases= | action=set
  option -id | description=指定一个 Steam 游戏 Id | aliases= | required=True | value=Int32 | default=none
  option -achievement | description=打开成就解锁窗口 | aliases= | required=False | value=Boolean | default=factory
  option -cloudmanager | description=打开云存档管理窗口 | aliases= | required=False | value=Boolean | default=factory
  option -silence | description=挂运行服务，不加载窗口，内存占用更小 | aliases= | required=False | value=Boolean | default=factory
command show | description=显示信息 | aliases= | action=set
  option -cert | description=显示当前根证书信息 | aliases= | required=False | value=Boolean | default=factory
command proxy | description=启用代理服务，静默启动（不弹窗口） | aliases= | action=set
  option -on | description=开启代理服务 | aliases= | required=False | value=Boolean | default=factory
  option -off | description=关闭代理服务 | aliases= | required=False | value=Boolean | default=factory
command shutdown | description=安全结束正在运行的程序 | aliases= | action=set
command sudo | description=使用管理员权限启动 IPC 服务进程 | aliases= | action=set
  option -n | description=IPC 管道名 | aliases= | required=False | value=String | default=none
  option -p | description=主进程 Id | aliases= | required=False | value=String | default=none
command plugins | description=插件使用的 IPC 服务进程 | aliases= | action=set
  option -l | description=AppServicesLevel | aliases= | required=False | value=UInt32 | default=none
  option -m | description=需要加载的模块名称 | aliases= | required=False | value=String | default=none
  option -a | description=需要解析的参数，使用 HttpUtility.UrlDecode 解码 | aliases= | required=False | value=String | default=none
  option -n | description=IPC 管道名 | aliases= | required=False | value=String | default=none
  option -p | description=主进程 Id | aliases= | required=False | value=String | default=none
""";
#else
    const string ExpectedCommandTree =
"""
subcommands=10
command main | description= | aliases= | action=set
command devtools | description= | aliases= | action=set
  option -disable_gpu | description=禁用 GPU 硬件加速 | aliases= | required=False | value=Boolean | default=factory
  option -use_wgl | description=使用 Native OpenGL（仅 Windows） | aliases= | required=False | value=Boolean | default=factory
  option -use_localhost | description=使用本机服务端 | aliases= | required=False | value=Boolean | default=factory
  option -steamrun | description=Steam 内启动 | aliases= | required=False | value=Boolean | default=factory
command c | description=common | aliases= | action=set
  option -silence | description=静默启动（不弹窗口） | aliases= | required=False | value=Boolean | default=factory
  option -steamrun | description=Steam 内启动 | aliases= | required=False | value=Boolean | default=factory
command steam | description=Steam 相关操作 | aliases= | action=set
  option -account | description=指定对应 Steam 用户名 | aliases= | required=False | value=String | default=none
command app | description=运行 Steam 应用 | aliases= | action=set
  option -id | description=指定一个 Steam 游戏 Id | aliases= | required=True | value=Int32 | default=none
  option -achievement | description=打开成就解锁窗口 | aliases= | required=False | value=Boolean | default=factory
  option -cloudmanager | description=打开云存档管理窗口 | aliases= | required=False | value=Boolean | default=factory
  option -silence | description=挂运行服务，不加载窗口，内存占用更小 | aliases= | required=False | value=Boolean | default=factory
command show | description=显示信息 | aliases= | action=set
  option -cert | description=显示当前根证书信息 | aliases= | required=False | value=Boolean | default=factory
command proxy | description=启用代理服务，静默启动（不弹窗口） | aliases= | action=set
  option -on | description=开启代理服务 | aliases= | required=False | value=Boolean | default=factory
  option -off | description=关闭代理服务 | aliases= | required=False | value=Boolean | default=factory
command shutdown | description=安全结束正在运行的程序 | aliases= | action=set
command sudo | description=使用管理员权限启动 IPC 服务进程 | aliases= | action=set
  option -n | description=IPC 管道名 | aliases= | required=False | value=String | default=none
  option -p | description=主进程 Id | aliases= | required=False | value=String | default=none
command plugins | description=插件使用的 IPC 服务进程 | aliases= | action=set
  option -l | description=AppServicesLevel | aliases= | required=False | value=UInt32 | default=none
  option -m | description=需要加载的模块名称 | aliases= | required=False | value=String | default=none
  option -a | description=需要解析的参数，使用 HttpUtility.UrlDecode 解码 | aliases= | required=False | value=String | default=none
  option -n | description=IPC 管道名 | aliases= | required=False | value=String | default=none
  option -p | description=主进程 Id | aliases= | required=False | value=String | default=none
""";
#endif

    /// <summary>
    /// 子命令注册顺序（Windows：<c>sudo</c> 来自 <c>#if WINDOWS</c>，<c>linux</c> 来自 <c>#if LINUX</c>
    /// 因此都不受配置影响；<c>debug</c> 只在 Debug 下注册，所以顺序按配置各录一份）。
    /// </summary>
#if DEBUG
    static readonly string[] ExpectedSubcommandOrder =
    [
        "debug",
        "main",
        "devtools",
        "c",
        "steam",
        "app",
        "show",
        "proxy",
        "shutdown",
        "sudo",
        "plugins",
    ];
#else
    static readonly string[] ExpectedSubcommandOrder =
    [
        "main",
        "devtools",
        "c",
        "steam",
        "app",
        "show",
        "proxy",
        "shutdown",
        "sudo",
        "plugins",
    ];
#endif

    /// <summary>
    /// 基线写在源码的原始字符串字面量里，行尾取决于文件本身的换行符；统一成 \n 再比对。
    /// </summary>
    static string Normalize(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    static string Dump(object rootCommand)
    {
        var sb = new StringBuilder();
        var subcommands = GetEnumerable(rootCommand, "Subcommands");
        sb.AppendLine($"subcommands={subcommands.Count}");
        foreach (var subcommand in subcommands)
        {
            sb.AppendLine($"command {Get(subcommand, "Name")} | description={Get(subcommand, "Description")} | aliases={Join(Get(subcommand, "Aliases"))} | action={(Get(subcommand, "Action") is null ? "none" : "set")}");
            foreach (var option in GetEnumerable(subcommand, "Options"))
            {
                sb.AppendLine($"  option {Get(option, "Name")} | description={Get(option, "Description")} | aliases={Join(Get(option, "Aliases"))} | required={Get(option, "Required")} | value={ValueTypeName(option)} | default={(Get(option, "DefaultValueFactory") is null ? "none" : "factory")}");
            }
        }
        return sb.ToString().TrimEnd();
    }

    static string ValueTypeName(object option)
    {
        var type = option.GetType();
        var genericArgument = type.IsGenericType ? type.GetGenericArguments().FirstOrDefault() : null;
        return genericArgument?.Name ?? type.Name;
    }

    static string Join(object? value) => value is IEnumerable enumerable
        ? string.Join(",", enumerable.Cast<object?>().Select(static x => x?.ToString()))
        : "<none>";

    static object? Get(object target, string propertyName)
    {
        var property = target.GetType().GetProperty(propertyName,
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);
        if (property == null)
            return "<missing>";
        try
        {
            return property.GetValue(target);
        }
        catch
        {
            // 读取失败同样要稳定地体现在快照里，而不是让用例抛异常
            return "<error>";
        }
    }

    static List<object> GetEnumerable(object target, string propertyName)
    {
        var value = Get(target, propertyName);
        if (value is not IEnumerable enumerable)
            return [];
        return enumerable.Cast<object>().ToList();
    }
}
