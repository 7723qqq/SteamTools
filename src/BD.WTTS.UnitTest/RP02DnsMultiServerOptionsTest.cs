using System.Collections;
using System.Reflection;
using BD.WTTS.Services.Implementation;
using DnsClient;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 多 DNS 服务器查询参数回归测试
/// </summary>
/// <remarks>
/// <see cref="DnsQueryAndServerOptions"/> 自带 <c>Timeout=5s</c>、<c>Retries=2</c>，会覆盖
/// <see cref="LookupClientOptions"/> 上配置的 2s 超时与 0 重试。而 Retries 的语义是「单个名称服务器的
/// 重试次数」，所以 <see cref="IDnsAnalysisService.DNS_Dnspods"/> 这类双服务器数组在服务器无响应时
/// 最长会阻塞 2×(2+1)×5s≈30s，而不是单服务器路径的 2s。
/// </remarks>
public sealed class RP02DnsMultiServerOptionsTest
{
    static readonly IPAddress[] servers = new[] { IPAddress.Parse("192.0.2.1"), IPAddress.Parse("192.0.2.2") };

    static TimeSpan ConfiguredTimeout => (TimeSpan)typeof(DnsAnalysisServiceImpl)
        .GetField("DnsLookupTimeout", BindingFlags.Static | BindingFlags.NonPublic)!
        .GetValue(null)!;

    [Test]
    public void MultiServerOptionsKeepConfiguredTimeoutAndNoRetries()
    {
        var method = typeof(DnsAnalysisServiceImpl)
            .GetMethod("CreateMultiServerOptions", BindingFlags.Static | BindingFlags.NonPublic)!;
        var options = (DnsQueryAndServerOptions)method.Invoke(null, new object[] { servers })!;

        Assert.Multiple(() =>
        {
            Assert.That(options.Timeout, Is.EqualTo(ConfiguredTimeout), "多服务器查询必须使用与单服务器一致的超时");
            Assert.That(options.Retries, Is.Zero, "每个服务器只试一次，避免无响应时成倍阻塞");
            Assert.That(options.UseCache, Is.False);
        });
    }

    [Test]
    public async Task MultiServerLookupCachesOptionsWithConfiguredTimeout()
    {
        var dns = new DnsAnalysisServiceImpl();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        // 已取消的令牌让查询立即结束（DnsClient 会把取消包装成 DnsResponseException），
        // 这里只关心解析流程按多服务器参数创建并缓存
        var enumerator = dns.AnalysisDomainIpAsync("rp02-timeout.example.test", servers, false, cancel.Token)
            .GetAsyncEnumerator(cancel.Token);
        try
        {
            await enumerator.MoveNextAsync();
        }
        catch (Exception)
        {
        }
        finally
        {
            await enumerator.DisposeAsync();
        }

        var field = typeof(DnsAnalysisServiceImpl)
            .GetField("multiServerOptions", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var cached = (IDictionary)field.GetValue(dns)!;
        Assert.That(cached.Count, Is.EqualTo(1));

        var options = (DnsQueryAndServerOptions)cached.Values.Cast<DnsQueryAndServerOptions>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(options.Timeout, Is.EqualTo(ConfiguredTimeout));
            Assert.That(options.Retries, Is.Zero);
        });
    }
}
