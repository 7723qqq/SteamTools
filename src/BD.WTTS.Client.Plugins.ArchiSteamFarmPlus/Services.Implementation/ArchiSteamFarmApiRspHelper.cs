namespace BD.WTTS.Services.Implementation;

/// <summary>
/// ASF IPC 响应与 <see cref="ApiRspCode"/> 之间的映射
/// </summary>
internal static class ArchiSteamFarmApiRspHelper
{
    /// <summary>
    /// 计算 IPC 响应的状态码
    /// </summary>
    /// <param name="success">响应正文 <c>GenericResponse.Success</c> 字段的值</param>
    /// <param name="statusCode">HTTP 响应状态码</param>
    /// <remarks>
    /// ASF 的控制器在 HTTP 200 下也会用 <c>Success = false</c> 表示业务失败，
    /// 例如 <c>Api/Bot/{botNames}</c> 删除失败、<c>Api/ASF</c> 保存配置失败、<c>Api/ASF/Exit</c> 退出失败。
    /// 响应状态码的 200~299 会被判定为成功，所以不能直接使用 HTTP 状态码，
    /// 否则失败的操作（删除 Bot、保存配置）会被当成成功。
    /// </remarks>
    internal static ApiRspCode GetApiRspCode(bool success, HttpStatusCode statusCode)
    {
        if (success)
            return ApiRspCode.OK;

        // 2xx 表示 HTTP 传输成功，失败来自响应正文
        if ((int)statusCode is >= 200 and <= 299)
            return ApiRspCode.Fail;

        return (ApiRspCode)statusCode;
    }
}
