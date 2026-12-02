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
    /// <see cref="DomainPattern"/> 逐项(分号分隔)解析：以 '/' 开头的是正则项，其余项按前缀匹配。
    /// 只要某一项含 '/'（正则项，或带路径的域名），只按 host 匹配就永远匹配不到，必须用完整 URL 匹配；
    /// 仅当所有项都是纯域名时才能走 host 快速路径。
    /// </remarks>
    public static bool ContainsPathItem(string domainPattern)
    {
        foreach (var item in domainPattern.Split(DomainPattern.GeneralSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (item.Contains('/'))
                return true;
        }
        return false;
    }
}
