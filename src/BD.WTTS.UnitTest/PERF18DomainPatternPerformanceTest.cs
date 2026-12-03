using BD.WTTS.Models;

namespace BD.WTTS.UnitTest;

/// <summary>
/// PERF18 P1 / P3：域名匹配热路径回归测试
/// </summary>
/// <remarks>
/// <para>
/// P1：<see cref="DomainPatternHelper"/> 的两个 <c>new Regex</c> 加了 <see cref="RegexOptions.Compiled"/>。
/// 只加 Compiled，<b>不能</b>加 <see cref="RegexOptions.CultureInvariant"/> —— 实测没有额外收益
/// （39.0 vs 38.9 ns），而它会改变非 ASCII 大小写折叠语义，属于行为变更。
/// </para>
/// <para>
/// P3：<see cref="DomainPatternHelper.TryGetMatch{T}(KeyValuePair{DomainPattern, T}[], string, out T)"/>
/// 的参数由 <see cref="IEnumerable{T}"/> 改为按排序顺序物化好的数组。
/// 经由接口取 <see cref="SortedDictionary{TKey, TValue}"/> 的枚举器会装箱（实测 184 B），
/// 直接遍历具体类型时它的枚举器每次还会分配内部 <c>Stack</c>（实测 88 B），
/// 按下标遍历数组才是 0 分配。
/// </para>
/// </remarks>
[NonParallelizable]
public sealed class PERF18DomainPatternPerformanceTest
{
    static Regex[] GetMatchers(string domainPattern)
    {
        var field = typeof(DomainPatternHelper).GetField("matchers", BindingFlags.NonPublic | BindingFlags.Static)!;
        var cache = (ConcurrentDictionary<string, Regex[]>)field.GetValue(null)!;
        return cache[domainPattern];
    }

    /// <summary>
    /// 每个编译出来的匹配器都必须是 Compiled + IgnoreCase，且没有 CultureInvariant
    /// </summary>
    [TestCase("store.steampowered.com")] // 非正则项，需要边界
    [TestCase("steamcommunity.com/market/")] // 以边界字符结尾，保持前缀语义
    [TestCase("*.steampowered.com")] // 通配符
    [TestCase("/^api\\.example\\.com$")] // 正则项
    [TestCase("store.steampowered.com;/^api\\.example\\.com/")] // 多项
    public void MatchersAreCompiledAndKeepIgnoreCaseWithoutCultureInvariant(string domainPattern)
    {
        // 预热 matchers 缓存
        DomainPatternHelper.IsMatch(domainPattern, "warmup.example.com");

        var regexs = GetMatchers(domainPattern);
        Assert.That(regexs, Is.Not.Empty);
        foreach (var regex in regexs)
        {
            Assert.Multiple(() =>
            {
                Assert.That(regex.Options.HasFlag(RegexOptions.Compiled), Is.True, "必须编译");
                Assert.That(regex.Options.HasFlag(RegexOptions.IgnoreCase), Is.True, "大小写不敏感保持不变");
                Assert.That(regex.Options.HasFlag(RegexOptions.CultureInvariant), Is.False,
                    "不能加 CultureInvariant：会改变非 ASCII 大小写折叠语义");
            });
        }
    }

    /// <summary>
    /// 查找不得按次分配：修复前每次查找装箱 184 B
    /// </summary>
    [Test]
    public void TryGetMatchDoesNotAllocatePerLookup()
    {
        var configs = new SortedDictionary<DomainPattern, string>
        {
            [new DomainPattern("store.steampowered.com")] = "store",
            [new DomainPattern("*.steamcommunity.com")] = "community",
            [new DomainPattern("steamcommunity.com/market")] = "market",
            [new DomainPattern("/^api\\.example\\.com$")] = "api",
        }.ToArray();

        const int Iterations = 2000;

        // 预热：JIT 分层编译与 matchers 缓存都要先建好，否则一次性分配会被算进结果
        for (var i = 0; i < Iterations; i++)
        {
            DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com", out _);
            DomainPatternHelper.TryGetMatch(configs, "no-match.example.com", out _);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++)
        {
            DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com", out _);
            DomainPatternHelper.TryGetMatch(configs, "no-match.example.com", out _);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // 修复前每次查找 184 B（2000×2 次约 736 KB）；修复后应为 0。
        // 留出余量给一次性的 JIT 分层提升，但不允许出现按次分配。
        Assert.That(allocated, Is.LessThan(Iterations * 2 * 8),
            $"每次查找不应分配，实测 {allocated} B / {Iterations * 2} 次");
    }

    /// <summary>
    /// 零分配不能靠改变匹配结果换来：命中与未命中都要与逐项判定一致
    /// </summary>
    [Test]
    public void TryGetMatchStillReturnsTheFirstMatchingConfig()
    {
        var store = new DomainPattern("store.steampowered.com");
        var community = new DomainPattern("*.steamcommunity.com");
        var configs = new SortedDictionary<DomainPattern, string>
        {
            [store] = "store",
            [community] = "community",
        }.ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com", out var exact), Is.True);
            Assert.That(exact, Is.EqualTo("store"));

            Assert.That(DomainPatternHelper.TryGetMatch(configs, "bbs.steamcommunity.com", out var wildcard), Is.True);
            Assert.That(wildcard, Is.EqualTo("community"));

            Assert.That(DomainPatternHelper.TryGetMatch(configs, "store.steampowered.com.evil.com", out var suffix), Is.False);
            Assert.That(suffix, Is.Null);
        });
    }
}
