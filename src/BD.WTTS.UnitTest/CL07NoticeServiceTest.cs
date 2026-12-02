using BD.WTTS.Models;
using BD.WTTS.Services;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 通知服务的回归测试
/// </summary>
/// <remarks>
/// <para>
/// <see cref="NoticeService.VerifyNotificationsHasRead"/> 此前只会把 <c>Unread</c> 置为
/// <see langword="true"/>，从不置回 <see langword="false"/>。
/// <c>MarkNotificationsHasRead</c> 绑定在通知浮窗的打开命令上（MainView.axaml），
/// 因此用户打开通知后角标清零，但每条通知的未读红点（NoticeFlyout.axaml 绑定 <c>Unread</c>）
/// 会一直保留，直到两小时后的下一次刷新整体替换列表。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class CL07NoticeServiceTest
{
    [OneTimeSetUp]
    public void OneTimeSetUp() => CL07TestServices.EnsureConfigured();

    [Test]
    public void VerifyNotificationsHasReadClearsUnreadFlagOfReadNotices()
    {
        using var service = new NoticeService();

        var unread = new OfficialMessageItemDTO
        {
            Title = "unread",
            PushTime = DateTimeOffset.Now,
        };
        service.Notices = [unread];

        // 第一次校验：推送时间晚于「上次查看时间」（默认值为 default），标记为未读。
        service.VerifyNotificationsHasRead();

        Assert.Multiple(() =>
        {
            Assert.That(unread.Unread, Is.True);
            Assert.That(service.UnreadNotificationsCount, Is.EqualTo(1));
        });

        // 第二次校验：推送时间不再晚于「上次查看时间」，未读标记必须被清除。
        unread.PushTime = default;
        service.VerifyNotificationsHasRead();

        Assert.Multiple(() =>
        {
            Assert.That(unread.Unread, Is.False, "已读通知的未读标记应被清除");
            Assert.That(service.UnreadNotificationsCount, Is.Zero);
        });
    }

    [Test]
    public void VerifyNotificationsHasReadRecomputesEveryNotice()
    {
        using var service = new NoticeService();

        var read = new OfficialMessageItemDTO
        {
            Title = "read",
            PushTime = default,
        };
        var unread = new OfficialMessageItemDTO
        {
            Title = "unread",
            PushTime = DateTimeOffset.Now,
        };
        service.Notices = [read, unread];

        service.VerifyNotificationsHasRead();

        Assert.Multiple(() =>
        {
            Assert.That(read.Unread, Is.False);
            Assert.That(unread.Unread, Is.True);
            Assert.That(service.UnreadNotificationsCount, Is.EqualTo(1));
        });

        // 两条都变成已读后，计数与标记都必须归零。
        unread.PushTime = default;
        service.VerifyNotificationsHasRead();

        Assert.Multiple(() =>
        {
            Assert.That(read.Unread, Is.False);
            Assert.That(unread.Unread, Is.False);
            Assert.That(service.UnreadNotificationsCount, Is.Zero);
        });
    }
}
