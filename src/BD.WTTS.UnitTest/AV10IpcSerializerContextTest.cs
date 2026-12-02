using System.Reflection;
using BD.WTTS.Serialization;
using dotnetCampus.Ipc.CompilerServices.Attributes;
using dotnetCampus.Ipc.Serialization;

namespace BD.WTTS.UnitTest;

/// <summary>
/// AV10 回归测试：Native AOT 下 IPC 契约用到的每个类型都必须有源生成的 JSON 元数据。
/// <para>
/// <see cref="GeneratedIpcJsonSerializer"/> 只接受已注册源生成上下文（含库内置上下文）里的类型，
/// 未注册的类型在序列化或反序列化时抛 <see cref="NotSupportedException"/>。
/// IPC 调用失败要到运行时才暴露，所以用测试锁住上下文的覆盖范围。
/// </para>
/// <para>
/// 覆盖范围是测试工程能引用到的程序集（<c>BD.WTTS.Client</c> 等）。
/// <c>IReverseProxyService</c> / <c>ICertificateManager</c> 位于反向代理工程，
/// 由该工程自己的 <c>AcceleratorIpcJsonSerializerContext</c> 覆盖，测试工程无法引用。
/// </para>
/// </summary>
public sealed class AV10IpcSerializerContextTest
{
    static readonly MethodInfo GetTypeInfoMethod =
        typeof(GeneratedIpcJsonSerializer).GetMethod("GetTypeInfo", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingMethodException(nameof(GeneratedIpcJsonSerializer), "GetTypeInfo");

    static IEnumerable<Assembly> GetContractAssemblies()
    {
        var clientAssembly = typeof(IPCPlatformService).Assembly;
        yield return clientAssembly;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = assembly.GetName().Name;
            if (name != null &&
                name.StartsWith("BD.WTTS.", StringComparison.Ordinal) &&
                assembly != clientAssembly)
            {
                yield return assembly;
            }
        }
    }

    static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(static x => x != null)!;
        }
    }

    /// <summary>
    /// 取契约里真正需要传输的类型，<c>void</c> / <c>Task</c> / <c>ValueTask</c> 不参与序列化。
    /// </summary>
    static Type? Unwrap(Type type)
    {
        if (type == typeof(void) || type == typeof(Task) || type == typeof(ValueTask))
            return null;

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(Task<>) || definition == typeof(ValueTask<>))
                return Unwrap(type.GetGenericArguments()[0]);
        }

        return type;
    }

    static IEnumerable<(Type Type, string Member)> GetContractTypes()
    {
        foreach (var assembly in GetContractAssemblies())
        {
            foreach (var type in GetLoadableTypes(assembly))
            {
                if (!type.IsInterface || type.GetCustomAttribute<IpcPublicAttribute>() == null)
                    continue;

                foreach (var contract in new[] { type }.Concat(type.GetInterfaces()))
                {
                    foreach (var method in contract.GetMethods())
                    {
                        if (Unwrap(method.ReturnType) is { } returnType)
                            yield return (returnType, $"{type.Name}.{method.Name}()");

                        foreach (var parameter in method.GetParameters())
                        {
                            if (Unwrap(parameter.ParameterType) is { } parameterType)
                                yield return (parameterType, $"{type.Name}.{method.Name}({parameter.Name})");
                        }
                    }

                    foreach (var property in contract.GetProperties())
                    {
                        if (Unwrap(property.PropertyType) is { } propertyType)
                            yield return (propertyType, $"{type.Name}.{property.Name}");
                    }
                }
            }
        }
    }

    static bool HasGeneratedMetadata(Type type)
    {
        try
        {
            GetTypeInfoMethod.Invoke(null, new object[] { type });
            return true;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// 链接进来的上下文通过 ModuleInitializer 注册，引用一次即可确保已注册。
    /// 两个上下文对应生产 AOT 构建里主进程与子进程各自的注册集合。
    /// </summary>
    static void EnsureContextRegistered()
    {
        Assert.That(PlatformIpcJsonSerializerContext.Default, Is.Not.Null);
        Assert.That(AcceleratorIpcJsonSerializerContext.Default, Is.Not.Null);
    }

    [Test]
    public void EveryIpcContractTypeHasGeneratedJsonMetadata()
    {
        EnsureContextRegistered();

        var contractTypes = GetContractTypes().ToArray();
        Assert.That(contractTypes, Is.Not.Empty, "没有找到任何 IPC 契约类型，测试本身失效。");

        var missing = contractTypes
            .Where(static x => !HasGeneratedMetadata(x.Type))
            .Select(static x => $"{x.Type.FullName}（{x.Member}）")
            .Distinct()
            .ToArray();

        Assert.That(missing, Is.Empty,
            "以下 IPC 契约类型缺少源生成的 JSON 元数据，Native AOT 下 IPC 调用会抛 NotSupportedException：");
    }

    /// <summary>
    /// <c>IPCPlatformService.ReadRegistryKey / SetRegistryKey / DeleteRegistryKey</c> 的
    /// <see cref="Microsoft.Win32.RegistryView"/> 参数在主进程未提权时会经 IPC 转发给提权进程，
    /// 必须能按声明类型序列化与反序列化。
    /// </summary>
    [Test]
    public void RegistryViewRoundTripsThroughTheGeneratedIpcSerializer()
    {
        EnsureContextRegistered();

        var element = GeneratedIpcJsonSerializer.Instance.SerializeToElement(
            Microsoft.Win32.RegistryView.Registry64, typeof(Microsoft.Win32.RegistryView));

        Assert.That(element.IsNull, Is.False);
        Assert.That(element.RawValueOnSystemTextJson?.GetInt32(),
            Is.EqualTo((int)Microsoft.Win32.RegistryView.Registry64));

        var value = GeneratedIpcJsonSerializer.Instance.Deserialize<Microsoft.Win32.RegistryView>(element);
        Assert.That(value, Is.EqualTo(Microsoft.Win32.RegistryView.Registry64));
    }
}
