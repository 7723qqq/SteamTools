using System.Text.Json;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 内置平台定义必须使用 <c>PlatformAccount</c> 真正拥有的属性名。
/// 历史上 Discord 写成 PathListToClear、GOG/Discord 写成 UniqueIdFile，
/// 反序列化时会被静默忽略：Discord 切换账号时 ClearPaths 为 null 会在结束进程后抛空引用，
/// GOG/Discord 因 UniqueIdPath 为空无法保存账号。
/// </summary>
public sealed class GM12PlatformsJsonTest
{
    const int UniqueIdTypeRegKey = 2;

    static string FindPlatformsJson()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName,
                "src", "BD.WTTS.Client.Plugins.GameAccount", "UI", "Assets", "Platforms.json");
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException("从测试输出目录向上找不到 Platforms.json。");
    }

    [Test]
    public void EveryBundledPlatformUsesKnownPropertyNames()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(FindPlatformsJson()));
        var platforms = document.RootElement.EnumerateArray().ToArray();
        Assert.That(platforms, Is.Not.Empty);

        foreach (var platform in platforms)
        {
            var name = platform.GetProperty("FullName").GetString();

            Assert.Multiple(() =>
            {
                Assert.That(platform.TryGetProperty("PathListToClear", out _), Is.False,
                    $"{name} 仍在使用模型不存在的 PathListToClear");
                Assert.That(platform.TryGetProperty("UniqueIdFile", out _), Is.False,
                    $"{name} 仍在使用模型不存在的 UniqueIdFile");
                Assert.That(platform.TryGetProperty("ClearPaths", out var clearPaths) && clearPaths.GetArrayLength() > 0,
                    Is.True, $"{name} 缺少 ClearPaths，切换账号时会在结束进程后抛空引用");
                Assert.That(platform.TryGetProperty("UniqueIdPath", out var uniqueIdPath) &&
                    !string.IsNullOrWhiteSpace(uniqueIdPath.GetString()),
                    Is.True, $"{name} 缺少 UniqueIdPath，无法保存账号");
            });

            // REGKEY 类型的唯一 Id 由注册表读取，代码会去掉前 4 个字符（"REG:" 前缀）
            if (platform.GetProperty("UniqueIdType").GetInt32() == UniqueIdTypeRegKey)
            {
                Assert.That(platform.GetProperty("UniqueIdPath").GetString(), Does.StartWith("REG:"),
                    $"{name} 的 REGKEY 唯一 Id 缺少 REG: 前缀");
            }
        }
    }
}
