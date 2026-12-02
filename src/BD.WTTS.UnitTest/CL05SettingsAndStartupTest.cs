using BD.WTTS.Settings;
using BD.WTTS.Settings.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace BD.WTTS.UnitTest;

/// <summary>
/// CL05 回归测试：设置项基础设施与启动流程
/// </summary>
/// <remarks>
/// <para>1. 字典设置项的索引器赋值对已存在的键抛出 <see cref="ArgumentException"/>。</para>
/// <para>2. 配置文件损坏时 <see cref="ISettings{TSettings}.Load"/> 仍须返回可用的 DI 注册委托，
/// 启动流程依赖此约定注册设置项。</para>
/// </remarks>
[NonParallelizable]
public sealed class CL05SettingsAndStartupTest
{
    [Test]
    public void DictionaryIndexerSetterOverwritesExistingKey()
    {
        var monitor = new FixtureOptionsMonitor<FixtureSettings>(new FixtureSettings());
        Ioc.Fallback = (serviceType, _) =>
            serviceType == typeof(IOptionsMonitor<FixtureSettings>) ? monitor : null;
        try
        {
            var property = new SettingsProperty<string, string, Dictionary<string, string>, FixtureSettings>(
                @default: default,
                autoSave: false,
                propertyName: nameof(FixtureSettings.Values));

            IDictionary<string, string> dictionary = property;
            dictionary["first"] = "1";

            // 索引器赋值必须覆盖已有键，之前实现调用 Dictionary.Add 会抛出 ArgumentException
            Assert.DoesNotThrow(() => dictionary["first"] = "2");
            Assert.Multiple(() =>
            {
                Assert.That(dictionary["first"], Is.EqualTo("2"));
                Assert.That(dictionary, Has.Count.EqualTo(1));
            });
        }
        finally
        {
            Ioc.Fallback = null;
        }
    }

    [Test]
    public void InvalidSettingsFileStillRegistersTheOptionsMonitor()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var settingsDirectory = directory.CreateSubdirectory("Settings");
            File.WriteAllText(
                Path.Combine(settingsDirectory.FullName, GeneralSettings_.Name + ".json"),
                "{ this is not a valid settings document");

            var isInvalid = ISettings<GeneralSettings_>.Load(
                directoryExists: true,
                out var @delegate,
                out var options,
                directory.FullName);

            Assert.Multiple(() =>
            {
                Assert.That(isInvalid, Is.True);
                // 启动流程依赖此约定：无效配置同样要注册设置项，否则访问设置时缺少 IOptionsMonitor
                Assert.That(@delegate, Is.Not.Null);
                Assert.That(options, Is.Not.Null);
            });

            var services = new ServiceCollection();
            @delegate!(services);
            using var provider = services.BuildServiceProvider();

            Assert.Multiple(() =>
            {
                Assert.That(provider.GetService<IOptionsMonitor<GeneralSettings_>>(), Is.SameAs(options));
                Assert.That(provider.GetService<IOptions<GeneralSettings_>>(), Is.SameAs(options));
                Assert.That(options!.CurrentValue, Is.Not.Null);
                Assert.That(Directory.GetFiles(settingsDirectory.FullName, "*.load.bak"), Is.Not.Empty);
            });
        }
        finally
        {
            directory.Delete(true);
        }
    }

    sealed class FixtureSettings
    {
        public Dictionary<string, string>? Values { get; set; }
    }

    sealed class FixtureOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; } = value;

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
