// ReSharper disable once CheckNamespace
namespace BD.WTTS.Models;

/// <summary>
/// <see cref="DomainPattern"/> 表达式辅助
/// </summary>
static class DomainPatternHelper
{
    /// <summary>
    /// 表达式中是否存在必须用完整 URL 才能匹配的项目
    /// </summary>
    /// <remarks>
    /// <see cref="DomainPattern"/> 逐项(分号分隔)解析：以 '/' 开头的项是正则项，编译体是 <c>s[1..]</c>
    /// （只有开头的 '/' 是分隔符，结尾的 '/' 属于正则正文，会参与匹配）；
    /// 其余项按 <c>^{转义后的前缀}</c> 匹配。
    /// 因此判定依据是「编译体里是否含 '/'」：含 '/' 的项可能要求路径，只按 host 匹配会漏掉；
    /// 不含 '/' 的项（例如 <c>/^api\.example\.com$</c>）锚定主机，走完整 URL 反而匹配不到。
    /// </remarks>
    public static bool ContainsPathItem(string domainPattern)
    {
        foreach (var item in domainPattern.Split(DomainPattern.GeneralSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // 正则项的编译体是 s[1..]，开头的 '/' 只是分隔符，不能算进正文
            var body = item.StartsWith('/') ? item[1..] : item;
            if (body.Contains('/'))
                return true;
        }
        return false;
    }
}
