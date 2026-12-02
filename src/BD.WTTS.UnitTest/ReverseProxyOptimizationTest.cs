using System.Collections;
using System.Net.Sockets;
using System.Reflection;
using BD.WTTS.Models;
using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using Moq;

namespace BD.WTTS.UnitTest;

public sealed class ReverseProxyOptimizationTest
{
    [TestCase("", "example.com", false)]
    [TestCase("Example.COM", "example.com", true)]
    [TestCase("*.GitHub.com", "api.github.com", true)]
    [TestCase("*.github.com", "evilgithub.com", false)]
    public void ReverseProxyHttpClientHandlerIsMatchHandlesEmptyAndCaseInsensitiveHosts(string dnsName, string? domain, bool expected)
    {
        var method = typeof(ReverseProxyHttpClientHandler).GetMethod("IsMatch", BindingFlags.Static | BindingFlags.NonPublic)!;
        var actual = (bool)method.Invoke(null, new object?[] { dnsName, domain })!;
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public async Task DnsAnalysisServiceImplCachesSystemResolutionAndInvalidatesByHost()
    {
        var service = new DnsAnalysisServiceImpl();
        var cacheField = typeof(DnsAnalysisServiceImpl).GetField("dnsCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var cache = (IDictionary)cacheField.GetValue(service)!;

        var first = await service.AnalysisDomainIpAsync("localhost", null, isIPv6: false).ToArrayAsync();
        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Empty);
            Assert.That(cache.Count, Is.EqualTo(1));
        });

        // 命中缓存应返回同一批地址
        var second = await service.AnalysisDomainIpAsync("LOCALHOST", null, isIPv6: false).ToArrayAsync();
        Assert.Multiple(() =>
        {
            Assert.That(second, Is.EqualTo(first));
            Assert.That(cache.Count, Is.EqualTo(1));
        });

        service.InvalidateDns("localhost");
        Assert.That(cache.Count, Is.Zero);
    }

    [Test]
    public async Task ReverseProxyHttpClientHandlerForwardsLoopbackWithoutRequestContext()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer);
            var response = "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray();
            await stream.WriteAsync(response);
        });

        var resolver = new Mock<IDomainResolver>();
        var config = new DomainConfig { IPAddress = IPAddress.Loopback, TlsSni = false };
        using var handler = new ReverseProxyHttpClientHandler(config, resolver.Object, HttpNoProxy.Instance);
        using var invoker = new HttpMessageInvoker(handler);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://loopback.test:{port}/ping");
        using var rsp = await invoker.SendAsync(req, CancellationToken.None);
        var body = await rsp.Content.ReadAsStringAsync();

        await serverTask;
        Assert.Multiple(() =>
        {
            Assert.That(rsp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Is.EqualTo("ok"));
        });
    }

    [Test]
    public void DnsQueryUdpResponseRejectsTruncatedOrCyclicPackets()
    {
        Assert.Throws<FormatException>(() => _ = new NetworkTestService.DnsQueryUdpResponse(new byte[4]));

        // Header with QDCOUNT=1 and a self-referential compression pointer at offset 12 (0xC0 0x0C)
        var cyclic = new byte[]
        {
            0x12, 0x34, 0x81, 0x80,
            0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
            0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01,
            0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04,
            127, 0, 0, 1,
        };
        Assert.Throws<FormatException>(() => _ = new NetworkTestService.DnsQueryUdpResponse(cyclic));
    }
}
