using BD.WTTS.Models;
using BD.WTTS.Services;
using DynamicData;
using Mobius.Models;

namespace BD.WTTS.UnitTest;

/// <summary>
/// ACC03 加速服务核心缺陷回归测试
/// </summary>
public sealed class ACC03AcceleratorCoreServiceTest
{
    /// <summary>
    /// 分组的 <see cref="AccelerateProjectGroupDTO.Items"/> 为 null 时（MVVM 构建下默认值即为 null），
    /// 还原加速项目启用状态不应抛出空引用异常，修复前调用处为 <c>groups.SelectMany(s =&gt; s.Items!)</c>。
    /// </summary>
    [Test]
    public void FlattenGroupItemsSkipsGroupsWithoutItems()
    {
        var first = new AccelerateProjectDTO { Name = "first" };
        var second = new AccelerateProjectDTO { Name = "second" };
        var groups = new[]
        {
            new AccelerateProjectGroupDTO
            {
                Name = "with-items",
                Items = new List<AccelerateProjectDTO> { first, second },
            },
            new AccelerateProjectGroupDTO { Name = "null-items", Items = null },
            new AccelerateProjectGroupDTO
            {
                Name = "empty-items",
                Items = new List<AccelerateProjectDTO>(),
            },
        };

        var items = ProxyService.FlattenGroupItems(groups).ToArray();

        Assert.That(items, Is.EqualTo(new[] { first, second }));
    }

    /// <summary>
    /// 多个脚本同时有更新时必须全部标记，且不能因为 Replace 通知而漏掉后面的脚本。
    /// </summary>
    [Test]
    public void ApplyScriptUpdatesMarksEveryOutdatedScript()
    {
        var outdatedFirst = Guid.NewGuid();
        var upToDate = Guid.NewGuid();
        var outdatedSecond = Guid.NewGuid();
        var scripts = new SourceList<ScriptDTO>();
        scripts.AddRange(new[]
        {
            new ScriptDTO { Id = outdatedFirst, Version = "1.0" },
            new ScriptDTO { Id = upToDate, Version = "2.0" },
            new ScriptDTO { Id = outdatedSecond, Version = "3.0" },
        });
        var updates = new[]
        {
            new ScriptInfoDTO { Id = outdatedFirst, Version = "1.1", UpdateLink = "https://example.test/1.js" },
            new ScriptInfoDTO { Id = upToDate, Version = "2.0", UpdateLink = "https://example.test/2.js" },
            new ScriptInfoDTO { Id = outdatedSecond, Version = "3.1", UpdateLink = "https://example.test/3.js" },
        };

        Assert.DoesNotThrow(() => ProxyService.ApplyScriptUpdates(scripts, updates));

        var items = scripts.Items.ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(items[0].IsUpdate, Is.True);
            Assert.That(items[0].NewVersion, Is.EqualTo("1.1"));
            Assert.That(items[0].UpdateLink, Is.EqualTo("https://example.test/1.js"));
            Assert.That(items[1].IsUpdate, Is.False);
            Assert.That(items[2].IsUpdate, Is.True);
            Assert.That(items[2].NewVersion, Is.EqualTo("3.1"));
        });
    }

    /// <summary>
    /// 服务端未返回对应脚本时不应修改任何脚本。
    /// </summary>
    [Test]
    public void ApplyScriptUpdatesIgnoresUnknownScripts()
    {
        var scripts = new SourceList<ScriptDTO>();
        scripts.Add(new ScriptDTO { Id = Guid.NewGuid(), Version = "1.0" });

        Assert.DoesNotThrow(() => ProxyService.ApplyScriptUpdates(scripts, new[] { new ScriptInfoDTO { Id = Guid.NewGuid(), Version = "9.9" } }));

        Assert.That(scripts.Items.Single().IsUpdate, Is.False);
    }

    /// <summary>
    /// 两个游戏处于相同状态时比较器必须返回 0，否则不满足反对称性，
    /// 会让 <c>SortAndBind</c> 的排序结果不稳定。
    /// </summary>
    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void LastAccelerateTimeComparerTreatsEqualStatesAsEqual(bool accelerating, bool accelerated)
    {
        var time = DateTimeOffset.Now;
        var x = CreateGame(1, accelerating, accelerated, time);
        var y = CreateGame(2, accelerating, accelerated, time);
        var comparer = new LastAccelerateTimeComparer();

        Assert.Multiple(() =>
        {
            Assert.That(comparer.Compare(x, y), Is.Zero);
            Assert.That(comparer.Compare(y, x), Is.Zero);
        });
    }

    /// <summary>
    /// 状态不同时加速中的游戏排在前面，且两个方向的结果必须相反。
    /// </summary>
    [Test]
    public void LastAccelerateTimeComparerOrdersAcceleratingGameFirst()
    {
        var time = DateTimeOffset.Now;
        var accelerating = CreateGame(1, accelerating: true, accelerated: false, time);
        var idle = CreateGame(2, accelerating: false, accelerated: false, time);
        var comparer = new LastAccelerateTimeComparer();

        Assert.Multiple(() =>
        {
            Assert.That(comparer.Compare(accelerating, idle), Is.EqualTo(-1));
            Assert.That(comparer.Compare(idle, accelerating), Is.EqualTo(1));
        });
    }

    static XunYouGameViewModel CreateGame(int id, bool accelerating, bool accelerated, DateTimeOffset time) => new(new XunYouGame
    {
        Id = id,
        Name = $"game-{id}",
    })
    {
        IsAccelerating = accelerating,
        IsAccelerated = accelerated,
        LastAccelerateTime = time,
    };
}
