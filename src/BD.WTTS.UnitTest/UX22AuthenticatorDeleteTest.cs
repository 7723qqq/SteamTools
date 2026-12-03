using System.Reactive.Concurrency;
using BD.Common.Services;
using BD.WTTS.Repositories.Abstractions;
using BD.WTTS.UI.ViewModels;
using Moq;
using ReactiveUI.Reactive.Builder;
using Strings = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.UnitTest;

/// <summary>
/// UX22 令牌删除与空态文案回归测试：云端删除失败不得假成功、确认文案必须说明云端副本残留、搜索无结果空态。
/// </summary>
[NonParallelizable]
public sealed class UX22AuthenticatorDeleteTest
{
    readonly Mock<IAccountPlatformAuthenticatorRepository> repository = new();

    [OneTimeSetUp]
    public void InitializeReactiveUI()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();
        // 视图模型构造与 Toast/剪贴板都在首次使用时通过 Ioc 解析服务。
        Ioc.Fallback = (type, _) => type switch
        {
            _ when type == typeof(IAccountPlatformAuthenticatorRepository) => repository.Object,
            _ when type == typeof(IClipboardPlatformService) => Mock.Of<IClipboardPlatformService>(),
            _ when type == typeof(IToast) => Mock.Of<IToast>(),
            _ => null,
        };
    }

    [OneTimeTearDown]
    public void ResetIocFallback() => Ioc.Fallback = null;

    [TestCase(false, false, true)]
    [TestCase(true, true, true)]
    [TestCase(true, false, false)]
    public void LocalDeleteSuccessIsOnlyReportedWhenNoCloudCopyIsLeft(bool hasCloudCopy, bool cloudCopyDeleted, bool expected)
    {
        // 修复前云端删除失败后仍会弹「本地令牌数据删除成功」，用户以为令牌已彻底销毁。
        Assert.That(
            AuthenticatorHomePageViewModel.ShouldShowLocalDeleteSuccess(hasCloudCopy, cloudCopyDeleted),
            Is.EqualTo(expected));
    }

    [Test]
    public void DeleteConfirmationStatesThatOnlyTheLocalTokenIsRemoved()
    {
        var content = AuthenticatorHomePageViewModel.GetDeleteConfirmContent();

        Assert.Multiple(() =>
        {
            Assert.That(content, Does.StartWith(Strings.LocalAuth_DeleteAuthTip2));
            Assert.That(content, Does.Contain(AuthenticatorHomePageViewModel.LocalOnlyDeleteTip),
                "确认框必须写明云端删除失败时只会删除本地令牌、云端副本仍然保留。");
        });
    }

    [Test]
    public void CloudDeleteFailureMessageStatesThatTheCloudCopyRemains()
    {
        var message = AuthenticatorHomePageViewModel.GetCloudDeleteFailedMessage();

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.StartWith(Strings.Error_DelCloudData));
            Assert.That(message, Does.Contain(AuthenticatorHomePageViewModel.LocalOnlyDeleteTip));
            Assert.That(message, Does.Not.Contain(Strings.Success_LocalAuthDelSuccessful),
                "云端副本没删掉时不能出现本地删除成功的文案。");
        });
    }

    [Test]
    public void SearchingWithoutMatchesShowsNoSearchResultInsteadOfNoTokens()
    {
        using var vm = new AuthenticatorHomePageViewModel();

        Assert.That(vm.NoResultText, Is.EqualTo(Strings.LocalAuth_NoAuthTip),
            "没有搜索词时仍然显示「没有令牌」。");

        vm.SearchText = "不存在的令牌";

        Assert.That(vm.NoResultText, Is.EqualTo(AuthenticatorHomePageViewModel.NoSearchResultText),
            "有搜索词但没有匹配行时必须显示「无搜索结果」。");
        Assert.That(vm.NoResultText, Is.Not.EqualTo(Strings.LocalAuth_NoAuthTip));
    }
}
