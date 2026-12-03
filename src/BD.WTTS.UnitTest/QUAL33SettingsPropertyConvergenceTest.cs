using BD.WTTS.Settings;
using BD.WTTS.Settings.Abstractions;
using System.Collections.Concurrent;
using System.Reflection;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL33 回归测试：Settings V4 分叉的内部收敛
/// </summary>
/// <remarks>
/// <para>
/// 收敛把 <c>SettingsProperty.cs</c> 与 <c>SettingsStructPropertyBase.cs</c> 里逐行相同的
/// 构造 / OnChange / SetValue / Save / RaiseValueChanged / Reset / ToString / Dispose
/// 下沉到 <see cref="SettingsPropertyCore{TValue, TSettings}"/>。这里锁定两件事：
/// 两条分支确实共用同一份实现，以及两条分支各自的行为与收敛前一致——
/// 尤其是引用类型「值等于默认值时向模型写 null」与值类型「原样写入」这处差异。
/// </para>
/// <para>
/// 所有用例都把 <c>autoSave</c> 设为 <see langword="false"/>，因此不会触碰
/// <see cref="ISettings"/> 的注册表与用户的设置文件。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class QUAL33SettingsPropertyConvergenceTest
{
    #region 夹具

    sealed class ClassFixtureSettings
    {
        string? text;

        public int TextWriteCount { get; private set; }

        public string? Text
        {
            get => text;
            set
            {
                text = value;
                TextWriteCount++;
            }
        }
    }

    sealed class StructFixtureSettings
    {
        int number;

        public int NumberWriteCount { get; private set; }

        public int Number
        {
            get => number;
            set
            {
                number = value;
                NumberWriteCount++;
            }
        }
    }

    sealed class DictionaryFixtureSettings
    {
        public Dictionary<string, string>? Values { get; set; }
    }

    sealed class ConcurrentDictionaryFixtureSettings
    {
        public ConcurrentDictionary<string, string>? Values { get; set; }
    }

    sealed class EnumerableFixtureSettings
    {
        public HashSet<string>? Values { get; set; }
    }

    sealed class FakeOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        Action<T, string?>? listener;

        public T CurrentValue { get; private set; } = value;

        public int SubscribeCount { get; private set; }

        public int UnsubscribeCount { get; private set; }

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener)
        {
            SubscribeCount++;
            this.listener = listener;
            return new Subscription(this);
        }

        public void Raise(T next)
        {
            CurrentValue = next;
            listener?.Invoke(next, null);
        }

        sealed class Subscription(FakeOptionsMonitor<T> owner) : IDisposable
        {
            public void Dispose()
            {
                owner.UnsubscribeCount++;
                owner.listener = null;
            }
        }
    }

    static (TProperty Property, TSettings Settings, FakeOptionsMonitor<TSettings> Monitor) Create<TProperty, TSettings>(
        Func<TProperty> factory,
        TSettings settings)
    {
        var monitor = new FakeOptionsMonitor<TSettings>(settings);
        Ioc.Fallback = (serviceType, _) =>
            serviceType == typeof(IOptionsMonitor<TSettings>) ? monitor : null;
        if (originalIocValue != null)
            IocValueField.SetValue(null, new OverlayServiceProvider(originalIocValue, typeof(IOptionsMonitor<TSettings>), monitor));
        return (factory(), settings, monitor);
    }

    /// <summary>
    /// <see cref="Ioc"/> 的服务容器字段，测试期间临时替换、结束后还原。
    /// </summary>
    static readonly FieldInfo IocValueField =
        typeof(Ioc).GetField("value", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(nameof(Ioc), "value");

    static IServiceProvider? originalIocValue;

    /// <summary>
    /// <c>CL07TestServices</c> 调用 <c>AddOptions()</c> 之后，容器能解析任意
    /// <c>IOptionsMonitor&lt;T&gt;</c>，<see cref="Ioc.Fallback"/> 就不会再被询问，
    /// 夹具监视器会被容器里的 <c>OptionsMonitor&lt;T&gt;</c> 顶掉。
    /// 这里把这一种类型的解析结果换成夹具监视器，其余类型原样转发给原容器。
    /// </summary>
    sealed class OverlayServiceProvider(IServiceProvider? inner, Type monitorType, object monitor) : IServiceProvider
    {
        public object? GetService(Type serviceType)
            => serviceType == monitorType ? monitor : inner?.GetService(serviceType);
    }

    [SetUp]
    public void SaveIocState()
    {
        originalIocValue = (IServiceProvider?)IocValueField.GetValue(null);
        Ioc.Fallback = null;
    }

    [TearDown]
    public void RestoreIocState()
    {
        Ioc.Fallback = null;
        IocValueField.SetValue(null, originalIocValue);
        originalIocValue = null;
    }

    #endregion

    #region 共用同一份实现

    [Test]
    public void BothBranchesDeriveFromTheSharedCore()
    {
        // 开放泛型的 BaseType 是用本类泛型参数构造的实例，必须比较泛型定义
        static Type? BaseDefinition(Type type) => type.BaseType?.GetGenericTypeDefinition();

        Assert.Multiple(() =>
        {
            Assert.That(BaseDefinition(typeof(SettingsProperty<,>)), Is.EqualTo(typeof(SettingsPropertyCore<,>)));
            Assert.That(BaseDefinition(typeof(SettingsStructPropertyBase<,>)), Is.EqualTo(typeof(SettingsPropertyCore<,>)));
            Assert.That(BaseDefinition(typeof(SettingsStructProperty<,>)), Is.EqualTo(typeof(SettingsStructPropertyBase<,>)));
        });
    }

    /// <summary>
    /// 下沉到共享实现的成员不得再出现在任何一条分支上，否则收敛会被悄悄撤销。
    /// </summary>
    [Test]
    public void TheSharedCoreOwnsEveryDeduplicatedMember()
    {
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;

        var shared = typeof(SettingsPropertyCore<,>).GetMethods(Declared).Select(x => x.Name).ToHashSet();
        Assert.Multiple(() =>
        {
            Assert.That(shared, Does.Contain("SetValue"));
            Assert.That(shared, Does.Contain("OnChange"));
            Assert.That(shared, Does.Contain("Save"));
            Assert.That(shared, Does.Contain("RaiseValueChanged"));
            Assert.That(shared, Does.Contain("Reset"));
            Assert.That(shared, Does.Contain("ToString"));
            Assert.That(shared, Does.Contain("Dispose"));
        });

        foreach (var branch in new[] { typeof(SettingsProperty<,>), typeof(SettingsStructPropertyBase<,>) })
        {
            var declared = branch.GetMethods(Declared).Select(x => x.Name).ToHashSet();
            Assert.Multiple(() =>
            {
                Assert.That(declared, Does.Not.Contain("SetValue"), $"{branch.Name} 又出现了重复的 SetValue");
                Assert.That(declared, Does.Not.Contain("OnChange"), $"{branch.Name} 又出现了重复的 OnChange");
                Assert.That(declared, Does.Not.Contain("Save"), $"{branch.Name} 又出现了重复的 Save");
                Assert.That(declared, Does.Not.Contain("RaiseValueChanged"), $"{branch.Name} 又出现了重复的 RaiseValueChanged");
                Assert.That(declared, Does.Not.Contain("Reset"), $"{branch.Name} 又出现了重复的 Reset");
                Assert.That(declared, Does.Not.Contain("ToString"), $"{branch.Name} 又出现了重复的 ToString");
                Assert.That(declared, Does.Not.Contain("Dispose"), $"{branch.Name} 又出现了重复的 Dispose");
            });
        }
    }

    [Test]
    public void OnlyTheReferenceTypeBranchOverridesTheValueHooks()
    {
        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var referenceType = typeof(SettingsProperty<,>).GetMethods(Declared).Select(x => x.Name).ToHashSet();
        var valueType = typeof(SettingsStructPropertyBase<,>).GetMethods(Declared).Select(x => x.Name).ToHashSet();

        Assert.Multiple(() =>
        {
            Assert.That(referenceType, Does.Contain("GetActualValue"));
            Assert.That(referenceType, Does.Contain("SetModelValue"));
            Assert.That(referenceType, Does.Contain("GetSetterValue"));
            // 值类型没有 null：既不需要「等于默认值时写 null」，也不需要字符串空白规范化
            Assert.That(valueType, Does.Not.Contain("GetActualValue"));
            Assert.That(valueType, Does.Not.Contain("SetModelValue"));
            Assert.That(valueType, Does.Not.Contain("GetSetterValue"));
        });
    }

    #endregion

    #region 引用类型分支的行为

    [Test]
    public void ReferenceTypeReadsTheModelValueOnConstruction()
    {
        var settings = new ClassFixtureSettings { Text = "model" };
        var (property, _, _) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            settings);

        Assert.Multiple(() =>
        {
            Assert.That(property.Value, Is.EqualTo("model"));
            Assert.That(property.PropertyName, Is.EqualTo(nameof(ClassFixtureSettings.Text)));
            Assert.That(property.AutoSave, Is.False);
            Assert.That(property.ToString(), Is.EqualTo("model"));
        });
    }

    [Test]
    public void ReferenceTypeWritesTheValueEqualToDefaultAsNull()
    {
        var settings = new ClassFixtureSettings { Text = "model" };
        var (property, _, _) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            settings);

        property.Value = "default";

        Assert.Multiple(() =>
        {
            Assert.That(settings.Text, Is.Null, "值等于默认值时应向模型写 null，避免把默认值持久化");
            Assert.That(property.Value, Is.EqualTo("default"), "读取仍然返回默认值");
        });
    }

    [Test]
    public void ReferenceTypeNormalizesWhitespaceStringsToNull()
    {
        var settings = new ClassFixtureSettings { Text = "model" };
        var (property, _, _) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            settings);

        property.Value = "   ";

        Assert.Multiple(() =>
        {
            Assert.That(settings.Text, Is.Null, "空白字符串应写入 null");
            Assert.That(property.Value, Is.EqualTo("default"), "空白字符串读取时应回退到默认值");
        });
    }

    [Test]
    public void ReferenceTypeResetWritesTheDefaultInsteadOfNull()
    {
        var settings = new ClassFixtureSettings { Text = "model" };
        var (property, _, _) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            settings);

        property.Value = "changed";
        property.Reset();

        Assert.Multiple(() =>
        {
            // Reset 走 SetModelValue 而不是 GetSetterValue，因此默认值会被写进模型
            Assert.That(settings.Text, Is.EqualTo("default"));
            Assert.That(property.Value, Is.EqualTo("default"));
        });
    }

    [Test]
    public void ReferenceTypeRaiseValueChangedKeepsTheDefaultMapping()
    {
        var settings = new ClassFixtureSettings { Text = "model" };
        var (property, _, _) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            settings);

        property.Value = "changed";
        property.RaiseValueChanged();
        Assert.That(settings.Text, Is.EqualTo("changed"));

        property.Reset();
        property.RaiseValueChanged();

        Assert.That(settings.Text, Is.Null, "当前值等于默认值时 RaiseValueChanged 也应写 null");
    }

    [Test]
    public void ReferenceTypeSkipsTheModelWriteWhenTheValueDoesNotChange()
    {
        var settings = new ClassFixtureSettings { Text = "model" };
        var (property, _, _) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            settings);

        property.Value = "changed";
        var writeCount = settings.TextWriteCount;

        property.Value = "changed";

        Assert.That(settings.TextWriteCount, Is.EqualTo(writeCount), "值相同不应再次写入模型");
    }

    #endregion

    #region 值类型分支的行为

    [Test]
    public void ValueTypeReadsTheModelValueOnConstruction()
    {
        var settings = new StructFixtureSettings { Number = 7 };
        var (property, _, _) = Create(
            () => new SettingsStructProperty<int, StructFixtureSettings>(5, false, nameof(StructFixtureSettings.Number)),
            settings);

        Assert.Multiple(() =>
        {
            Assert.That(property.Value, Is.EqualTo(7));
            Assert.That(property.PropertyName, Is.EqualTo(nameof(StructFixtureSettings.Number)));
            Assert.That(property.ToString(), Is.EqualTo("7"));
        });
    }

    /// <summary>
    /// 值类型分支不覆写 <c>GetSetterValue</c>：即使值等于默认值也原样写入模型，
    /// 这与引用类型分支「写 null」的行为不同，收敛后必须保持。
    /// </summary>
    [Test]
    public void ValueTypeWritesTheValueEqualToDefaultAsIs()
    {
        var settings = new StructFixtureSettings { Number = 7 };
        var (property, _, _) = Create(
            () => new SettingsStructProperty<int, StructFixtureSettings>(5, false, nameof(StructFixtureSettings.Number)),
            settings);

        property.Value = 5;

        Assert.Multiple(() =>
        {
            Assert.That(settings.Number, Is.EqualTo(5), "值类型没有 null，等于默认值的值必须原样写入模型");
            Assert.That(property.Value, Is.EqualTo(5));
        });
    }

    [Test]
    public void ValueTypeResetAndRaiseValueChangedWriteTheCurrentValue()
    {
        var settings = new StructFixtureSettings { Number = 7 };
        var (property, _, _) = Create(
            () => new SettingsStructProperty<int, StructFixtureSettings>(5, false, nameof(StructFixtureSettings.Number)),
            settings);

        property.Value = 9;
        settings.Number = 0;
        property.RaiseValueChanged();
        Assert.That(settings.Number, Is.EqualTo(9), "RaiseValueChanged 应把当前值写回模型");

        property.Reset();
        Assert.That(settings.Number, Is.EqualTo(5), "Reset 应把默认值写回模型");
    }

    [Test]
    public void ValueTypeSkipsTheModelWriteWhenTheValueDoesNotChange()
    {
        var settings = new StructFixtureSettings { Number = 7 };
        var (property, _, _) = Create(
            () => new SettingsStructProperty<int, StructFixtureSettings>(5, false, nameof(StructFixtureSettings.Number)),
            settings);

        property.Value = 9;
        var writeCount = settings.NumberWriteCount;

        property.Value = 9;

        Assert.That(settings.NumberWriteCount, Is.EqualTo(writeCount), "值相同不应再次写入模型");
    }

    #endregion

    #region 两条分支共有的行为

    [Test]
    public void BothBranchesFollowMonitorChanges()
    {
        var classSettings = new ClassFixtureSettings { Text = "model" };
        var (classProperty, _, classMonitor) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            classSettings);

        var structSettings = new StructFixtureSettings { Number = 7 };
        var (structProperty, _, structMonitor) = Create(
            () => new SettingsStructProperty<int, StructFixtureSettings>(5, false, nameof(StructFixtureSettings.Number)),
            structSettings);

        Assert.Multiple(() =>
        {
            Assert.That(classMonitor.SubscribeCount, Is.EqualTo(1));
            Assert.That(structMonitor.SubscribeCount, Is.EqualTo(1));
        });

        classMonitor.Raise(new ClassFixtureSettings { Text = "reloaded" });
        structMonitor.Raise(new StructFixtureSettings { Number = 11 });

        Assert.Multiple(() =>
        {
            Assert.That(classProperty.Value, Is.EqualTo("reloaded"));
            Assert.That(structProperty.Value, Is.EqualTo(11));
        });
    }

    [Test]
    public void BothBranchesUnsubscribeOnDispose()
    {
        var classSettings = new ClassFixtureSettings { Text = "model" };
        var (classProperty, _, classMonitor) = Create(
            () => new SettingsProperty<string, ClassFixtureSettings>("default", false, nameof(ClassFixtureSettings.Text)),
            classSettings);

        var structSettings = new StructFixtureSettings { Number = 7 };
        var (structProperty, _, structMonitor) = Create(
            () => new SettingsStructProperty<int, StructFixtureSettings>(5, false, nameof(StructFixtureSettings.Number)),
            structSettings);

        classProperty.Dispose();
        structProperty.Dispose();
        // 重复释放不应再次退订
        classProperty.Dispose();
        structProperty.Dispose();

        classMonitor.Raise(new ClassFixtureSettings { Text = "reloaded" });
        structMonitor.Raise(new StructFixtureSettings { Number = 11 });

        Assert.Multiple(() =>
        {
            Assert.That(classMonitor.UnsubscribeCount, Is.EqualTo(1));
            Assert.That(structMonitor.UnsubscribeCount, Is.EqualTo(1));
            Assert.That(classProperty.Value, Is.EqualTo("model"), "释放后不应再跟随配置变化");
            Assert.That(structProperty.Value, Is.EqualTo(7), "释放后不应再跟随配置变化");
        });
    }

    #endregion

    #region 分叉相对上游的修复不得回归

    [Test]
    public void DictionaryIndexerGetterReturnsDefaultInsteadOfThrowing()
    {
        var settings = new DictionaryFixtureSettings();
        var (property, _, _) = Create(
            () => new SettingsProperty<string, string, Dictionary<string, string>, DictionaryFixtureSettings>(
                default, false, nameof(DictionaryFixtureSettings.Values)),
            settings);

        IDictionary<string, string> dictionary = property;
        dictionary["first"] = "1";

        string? missing = null;
        Assert.DoesNotThrow(() => missing = dictionary["missing"]);
        Assert.That(missing, Is.Null, "读不存在的键应返回 default，而不是抛 KeyNotFoundException");
    }

    [Test]
    public void DictionaryIndexerSetterOverwritesOnConcurrentDictionary()
    {
        var settings = new ConcurrentDictionaryFixtureSettings();
        var (property, _, _) = Create(
            () => new SettingsProperty<string, string, ConcurrentDictionary<string, string>, ConcurrentDictionaryFixtureSettings>(
                default, false, nameof(ConcurrentDictionaryFixtureSettings.Values)),
            settings);

        IDictionary<string, string> dictionary = property;
        dictionary["first"] = "1";

        Assert.DoesNotThrow(() => dictionary["first"] = "2");
        Assert.Multiple(() =>
        {
            Assert.That(dictionary["first"], Is.EqualTo("2"));
            Assert.That(dictionary, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void EnumerablePropertyReportsCountAndIsReadOnly()
    {
        var settings = new EnumerableFixtureSettings();
        var (property, _, _) = Create(
            () => new SettingsProperty<string, HashSet<string>, EnumerableFixtureSettings>(
                default, false, nameof(EnumerableFixtureSettings.Values)),
            settings);

        ICollection<string> collection = property;

        Assert.Multiple(() =>
        {
            Assert.That(collection.Count, Is.Zero);
            Assert.That(collection.IsReadOnly, Is.False);
        });

        collection.Add("a");
        collection.Add("b");

        Assert.Multiple(() =>
        {
            Assert.That(collection.Count, Is.EqualTo(2));
            Assert.That(collection.IsReadOnly, Is.False);
        });
    }

    #endregion

    #region 源码守卫

    static DirectoryInfo FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WattToolkit.slnx")))
                return directory;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("从测试输出目录向上找不到仓库根目录。");
    }

    static string ReadInfrastructureFile(params string[] relative)
        => File.ReadAllText(Path.Combine([FindRepoRoot().FullName, "src", "BD.WTTS.Client", "Settings", "Infrastructure", .. relative]));

    [Test]
    public void TheForkReadmeDocumentsTheUpstreamDivergence()
    {
        var text = ReadInfrastructureFile("README.md");

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("ref/Common"), "必须写明分叉自 ref/Common");
            Assert.That(text, Does.Contain("BD.Common.Settings.V4"), "必须写明分叉自 BD.Common.Settings.V4");
            Assert.That(text, Does.Contain("TryAdd"), "必须列出字典索引器 TryAdd + 覆盖语义");
            Assert.That(text, Does.Contain("KeyNotFoundException"), "必须列出索引器 getter 的 try/catch 兜底");
            Assert.That(text, Does.Contain("notnull"), "必须列出 where TKey : notnull");
            Assert.That(text, Does.Contain("不得把客户端改为引用上游 V4"), "必须写明不得改为引用上游 V4");
        });
    }

    [Test]
    public void ThePropertySourcesPointBackToTheForkReadme()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReadInfrastructureFile("SettingsProperty.cs"), Does.Contain("README.md"));
            Assert.That(ReadInfrastructureFile("Abstractions", "SettingsStructPropertyBase.cs"), Does.Contain("README.md"));
            Assert.That(ReadInfrastructureFile("Abstractions", "SettingsPropertyCore.cs"), Does.Contain("README.md"));
        });
    }

    [Test]
    public void TheDuplicatedBodiesAreGoneFromBothBranches()
    {
        string[] duplicated =
        [
            "void OnChange(",
            "void SetValue(",
            "bool disposedValue",
            "IDisposable? disposable",
            "GetSynchronizationRoot<TSettings>()",
            "ISettings.TrySave(",
        ];

        var core = ReadInfrastructureFile("Abstractions", "SettingsPropertyCore.cs");
        var referenceType = ReadInfrastructureFile("SettingsProperty.cs");
        var valueType = ReadInfrastructureFile("Abstractions", "SettingsStructPropertyBase.cs");

        foreach (var fragment in duplicated)
        {
            Assert.Multiple(() =>
            {
                Assert.That(core, Does.Contain(fragment), $"共享实现必须包含 {fragment}");
                Assert.That(referenceType, Does.Not.Contain(fragment), $"SettingsProperty.cs 又出现了重复的 {fragment}");
                Assert.That(valueType, Does.Not.Contain(fragment), $"SettingsStructPropertyBase.cs 又出现了重复的 {fragment}");
            });
        }
    }

    #endregion
}
