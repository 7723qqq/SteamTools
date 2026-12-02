using System.Net;

namespace BD.WTTS.UnitTest;

/// <summary>
/// ASF IPC 响应状态码映射回归测试
/// </summary>
/// <remarks>
/// ASF 的控制器在 HTTP 200 下也会用 <c>Success = false</c> 表示业务失败：
/// <c>Api/Bot/{botNames}</c> 删除失败、<c>Api/Bot/{botNames}/GamesToRedeemInBackground</c> 清除失败、
/// <c>Api/ASF</c> 保存全局配置失败、<c>Api/ASF/Exit</c> 退出失败。
/// <c>IApiRsp.IsSuccess</c> 判定 200~299 为成功，所以修复前这些失败会被当成成功
/// （删除 Bot 后界面仍然提示成功并从列表移除）。
/// </remarks>
public sealed class AS13ArchiSteamFarmApiRspTest
{
    [TestCase(true, HttpStatusCode.OK, ApiRspCode.OK)]
    [TestCase(false, HttpStatusCode.OK, ApiRspCode.Fail)] // HTTP 200 + Success=false 是业务失败
    [TestCase(false, HttpStatusCode.Accepted, ApiRspCode.Fail)]
    [TestCase(false, HttpStatusCode.NoContent, ApiRspCode.Fail)]
    [TestCase(false, HttpStatusCode.BadRequest, ApiRspCode.BadRequest)]
    [TestCase(false, HttpStatusCode.Unauthorized, ApiRspCode.Unauthorized)]
    public void GetApiRspCodeMapsBusinessFailure(bool success, HttpStatusCode statusCode, ApiRspCode expected)
        => Assert.That(ArchiSteamFarmApiRspHelper.GetApiRspCode(success, statusCode), Is.EqualTo(expected));

    /// <summary>
    /// 修复前：(ApiRspCode)rsp.StatusCode 在 HTTP 200 + Success=false 时得到 200，IsSuccess 为 true
    /// </summary>
    [TestCase(false, HttpStatusCode.OK)]
    [TestCase(false, HttpStatusCode.Accepted)]
    [TestCase(false, HttpStatusCode.NoContent)]
    public void BusinessFailureOnSuccessStatusCodeIsNotSuccess(bool success, HttpStatusCode statusCode)
    {
        var code = ArchiSteamFarmApiRspHelper.GetApiRspCode(success, statusCode);
        var rsp = ApiRspHelper.Code<string>(code, "failed", null);
        Assert.That(rsp.IsSuccess, Is.False);
    }

    /// <summary>
    /// HTTP 状态码本身表示失败时保留原状态码，行为不变
    /// </summary>
    [TestCase(HttpStatusCode.BadRequest)]
    [TestCase(HttpStatusCode.Unauthorized)]
    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.ServiceUnavailable)]
    public void FailureStatusCodeIsNotSuccess(HttpStatusCode statusCode)
    {
        var code = ArchiSteamFarmApiRspHelper.GetApiRspCode(false, statusCode);
        var rsp = ApiRspHelper.Code<string>(code, "failed", null);
        Assert.That(rsp.IsSuccess, Is.False);
        Assert.That(code, Is.EqualTo((ApiRspCode)statusCode));
    }

    [Test]
    public void SuccessResponseIsSuccess()
    {
        var code = ArchiSteamFarmApiRspHelper.GetApiRspCode(true, HttpStatusCode.OK);
        var rsp = ApiRspHelper.Code<string>(code, null, "ok");
        Assert.That(rsp.IsSuccess, Is.True);
    }

    /// <summary>
    /// 缺陷取证：修复前直接用 HTTP 状态码，HTTP 200 + Success=false 会被判定为成功
    /// </summary>
    [Test]
    public void OldStatusCodeMappingWouldReportBusinessFailureAsSuccess()
    {
        var oldCode = (ApiRspCode)HttpStatusCode.OK;
        Assert.That(ApiRspHelper.Code<string>(oldCode, "failed", null).IsSuccess, Is.True);

        var newCode = ArchiSteamFarmApiRspHelper.GetApiRspCode(false, HttpStatusCode.OK);
        Assert.That(ApiRspHelper.Code<string>(newCode, "failed", null).IsSuccess, Is.False);
    }
}
