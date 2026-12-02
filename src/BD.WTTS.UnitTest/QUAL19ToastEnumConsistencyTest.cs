using System.Globalization;
using System.Text.RegularExpressions;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL19 回归测试：IPC 侧的 Toast 枚举必须与 <c>ref/Common</c> 的同名枚举取值一一对应。
/// <para>
/// <c>IPCMainProcessServiceImpl.Toast</c> 在两套枚举之间用裸数值强转
/// （<c>(BD.Common.Enums.ToastIcon)icon</c>），没有编译期或测试期约束，
/// 任一侧插入或调整成员都会静默显示成另一个图标。
/// </para>
/// <para>
/// <c>ToastIcon</c> 两边都能被测试工程反射到，用运行时类型比较；
/// <c>ToastLength</c> 的两份副本声明在不同的程序集里，但命名空间与类型名完全相同
/// （<c>BD.Common.Enums.ToastLength</c>），而测试工程只引用到 <c>ref/Common</c> 的那一份
/// （<c>BD.WTTS.Client.IPC</c> 只被反向代理工程引用），因此这一对用源码解析比较。
/// </para>
/// </summary>
public sealed class QUAL19ToastEnumConsistencyTest
{
    const string CommonToastAssemblyName = "BD.Common.Toast";

    [Test]
    public void IpcToastIconAndCommonToastIconHaveSameMembers()
    {
        var ipcIconType = typeof(IPCToastService.ToastIcon);
        var commonIconType = typeof(BD.Common.Enums.ToastIcon);

        var ipcMembers = GetEnumMembers(ipcIconType);
        var commonMembers = GetEnumMembers(commonIconType);

        Assert.Multiple(() =>
        {
            Assert.That(ipcMembers, Is.Not.Empty, $"{ipcIconType} 没有任何成员");
            Assert.That(ipcMembers.Keys, Is.EqualTo(commonMembers.Keys),
                $"{ipcIconType} 与 {commonIconType} 的成员名称不一致，裸数值强转会显示错图标");
            Assert.That(ipcMembers.Values, Is.EqualTo(commonMembers.Values),
                $"{ipcIconType} 与 {commonIconType} 的成员数值不一致，裸数值强转会显示错图标");
            Assert.That(Enum.GetUnderlyingType(ipcIconType), Is.EqualTo(Enum.GetUnderlyingType(commonIconType)),
                $"{ipcIconType} 与 {commonIconType} 的底层类型不一致");
        });
    }

    [Test]
    public void IpcToastServiceUsesItsOwnNestedToastIcon()
    {
        var iconTypes = typeof(IPCToastService).GetMethods()
            .SelectMany(x => x.GetParameters())
            .Select(x => x.ParameterType)
            .Where(x => x.Name == nameof(IPCToastService.ToastIcon))
            .Distinct()
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(iconTypes, Is.Not.Empty, "IPCToastService 没有任何带图标参数的方法");
            Assert.That(iconTypes, Is.All.EqualTo(typeof(IPCToastService.ToastIcon)),
                "IPC 契约的图标参数必须使用 IPCToastService.ToastIcon，它会被强转成 BD.Common.Enums.ToastIcon");
        });
    }

    [Test]
    public void IpcToastLengthAndCommonToastLengthHaveSameMembers()
    {
        var ipcMembers = ReadEnumMembersFromSource(
            FindRepoFile("src", "BD.WTTS.Client.IPC", "Enums", "ToastLength.cs"),
            nameof(ToastLength));
        var commonMembers = ReadEnumMembersFromSource(
            FindRepoFile("ref", "Common", "src", "BD.Common.Toast", "Enums", "ToastLength.cs"),
            nameof(ToastLength));

        Assert.Multiple(() =>
        {
            Assert.That(ipcMembers, Is.Not.Empty, "IPC 工程的 ToastLength 没有任何成员");
            Assert.That(ipcMembers.Keys, Is.EqualTo(commonMembers.Keys),
                "两份 ToastLength 的成员名称不一致");
            Assert.That(ipcMembers.Values, Is.EqualTo(commonMembers.Values),
                "两份 ToastLength 的成员数值不一致");
        });
    }

    [Test]
    public void IpcToastServiceUsesCommonToastLength()
    {
        // 生产契约用的是 ref/Common 的那份；BD.WTTS.Client.IPC 里同名同命名空间的副本当前没有生产引用
        // （删除属于死代码清理，需另行确认，本测试只锁定现状）
        var lengthTypes = typeof(IPCToastService).GetMethods()
            .SelectMany(x => x.GetParameters())
            .Select(x => x.ParameterType)
            .Where(x => x.Namespace == "BD.Common.Enums" && x.Name == nameof(ToastLength))
            .Distinct()
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(lengthTypes, Is.Not.Empty, "IPCToastService 没有任何带时长参数的方法");
            Assert.That(lengthTypes.Select(x => x.Assembly.GetName().Name), Is.All.EqualTo(CommonToastAssemblyName),
                $"IPC 契约的时长参数应来自 {CommonToastAssemblyName}；换用另一份副本需要同步修改本测试");
        });
    }

    static SortedDictionary<string, long> GetEnumMembers(Type type)
    {
        var members = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var name in Enum.GetNames(type))
        {
            members[name] = Convert.ToInt64(Enum.Parse(type, name), CultureInfo.InvariantCulture);
        }
        return members;
    }

    static SortedDictionary<string, long> ReadEnumMembersFromSource(string filePath, string enumName)
    {
        var source = File.ReadAllText(filePath);
        // 去掉注释，避免把文档注释里的文字当成成员
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        source = Regex.Replace(source, @"//[^\n]*", string.Empty);

        var match = Regex.Match(source,
            $@"enum\s+{Regex.Escape(enumName)}\s*(?::\s*[^{{}}]+)?\{{(?<body>[^{{}}]*)\}}");
        Assert.That(match.Success, Is.True, $"{filePath} 中找不到 enum {enumName}");

        var members = new SortedDictionary<string, long>(StringComparer.Ordinal);
        long next = 0;
        foreach (var item in match.Groups["body"].Value.Split(','))
        {
            var text = item.Trim();
            if (text.Length == 0)
                continue;

            var parts = text.Split('=', 2);
            var name = parts[0].Trim();
            // 与 C# 语义一致：显式赋值用给定值，隐式赋值取上一个成员的值加一
            var value = parts.Length == 2
                ? long.Parse(parts[1].Trim(), CultureInfo.InvariantCulture)
                : next;
            members[name] = value;
            next = value + 1;
        }
        return members;
    }

    static string FindRepoFile(params string[] relativeParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativeParts));
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {Path.Combine(relativeParts)}。");
    }
}
