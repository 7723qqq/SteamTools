using System.Net;
using System.Text;
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

/// <summary>
/// QUAL31：<c>NetworkTestService.cs</c> 拆分超长方法的行为与顺序基线
/// </summary>
/// <remarks>
/// <para>
/// DNS 报文构造与解析是纯逻辑，可以直接驱动，因此这里用行为断言把拆分前后的语义钉死：
/// A / AAAA / CNAME / 不支持的记录类型、压缩指针、越界与截断报文。
/// </para>
/// <para>
/// 顺序与语句块守卫覆盖 <c>TestDNSAsync</c>、<c>ParseRecords</c>、<c>ParseName</c>、
/// <c>CreateDnsQuery</c> 与 <c>TestDownloadSpeedCoreAsync</c> 里被搬走的语句。
/// </para>
/// </remarks>
[TestFixture]
public sealed class QUAL31NetworkTestServiceSplitTest
{
    static readonly string[] Source =
    [
        "src", "BD.WTTS.Client.Plugins.Accelerator", "Services.Implementation", "NetworkTestService.cs",
    ];

    #region 行为基线：DNS 报文构造

    [Test]
    public void CreateDnsQueryWritesHeaderQuestionAndType()
    {
        var query = NetworkTestService.DnsQueryUdpRequest.CreateDnsQuery(
            "example.test", NetworkTestService.DnsQueryAnswerRecord.DnsRecordType.A);

        Assert.Multiple(() =>
        {
            Assert.That(query, Has.Length.EqualTo(12 + "example.test".Length + 2 + 4));
            // 标志位：RD
            Assert.That(query[2], Is.EqualTo(0x01));
            // QDCOUNT = 1
            Assert.That(query[4], Is.Zero);
            Assert.That(query[5], Is.EqualTo(0x01));
            // 问题部分：长度前缀 + 标签
            Assert.That(query[12], Is.EqualTo(7));
            Assert.That(Encoding.ASCII.GetString(query, 13, 7), Is.EqualTo("example"));
            Assert.That(query[20], Is.EqualTo(4));
            Assert.That(Encoding.ASCII.GetString(query, 21, 4), Is.EqualTo("test"));
            // 0 表示域名结束，随后是查询类型与查询类
            Assert.That(query[25], Is.Zero);
            Assert.That(query[26], Is.Zero);
            Assert.That(query[27], Is.EqualTo((byte)NetworkTestService.DnsQueryAnswerRecord.DnsRecordType.A));
            Assert.That(query[28], Is.Zero);
            Assert.That(query[29], Is.EqualTo(0x01));
        });

        var parsed = new NetworkTestService.DnsQueryUdpRequest(query);
        Assert.Multiple(() =>
        {
            Assert.That(parsed.QueryId, Is.EqualTo((ushort)((query[0] << 8) | query[1])));
            Assert.That(parsed.QuestionCount, Is.EqualTo(1));
            Assert.That(parsed.Length, Is.EqualTo(query.Length));
        });
    }

    [Test]
    public void CreateDnsQueryRejectsPacketsShorterThanTheHeader()
        => Assert.Throws<FormatException>(() => new NetworkTestService.DnsQueryUdpRequest(new byte[11]));

    #endregion 行为基线：DNS 报文构造

    #region 行为基线：DNS 应答解析

    [Test]
    public void ParsesARecordBehindACompressionPointer()
    {
        var response = BuildResponse(answerCount: 1, record: Record(1, 4, [203, 0, 113, 17]));

        var parsed = new NetworkTestService.DnsQueryUdpResponse(response);

        Assert.Multiple(() =>
        {
            Assert.That(parsed.AnswerCount, Is.EqualTo(1));
            Assert.That(parsed.Answers, Has.Count.EqualTo(1));
            Assert.That(parsed.GetAddresses().ToArray(), Is.EqualTo(new[] { IPAddress.Parse("203.0.113.17") }));
            Assert.That(parsed.Answers[0].Name, Is.EqualTo("example.test"));
        });
    }

    [Test]
    public void ParsesAaaaRecord()
    {
        var address = IPAddress.Parse("2001:db8::1");
        var response = BuildResponse(answerCount: 1, record: Record(28, 16, address.GetAddressBytes()));

        var parsed = new NetworkTestService.DnsQueryUdpResponse(response);

        Assert.Multiple(() =>
        {
            Assert.That(parsed.Answers, Has.Count.EqualTo(1));
            Assert.That(parsed.Answers[0], Is.TypeOf<NetworkTestService.DnsQueryAnswerRecord.AAAA>());
            Assert.That(parsed.GetAddresses().ToArray(), Is.EqualTo(new[] { address }));
        });
    }

    [Test]
    public void ParsesCNameRecord()
    {
        var cname = new byte[] { 3, (byte)'w', (byte)'w', (byte)'w', 0 };
        var response = BuildResponse(answerCount: 1, record: Record(5, cname.Length, cname));

        var parsed = new NetworkTestService.DnsQueryUdpResponse(response);

        Assert.Multiple(() =>
        {
            Assert.That(parsed.Answers, Has.Count.EqualTo(1));
            Assert.That(parsed.Answers[0], Is.TypeOf<NetworkTestService.DnsQueryAnswerRecord.CName>());
            Assert.That(((NetworkTestService.DnsQueryAnswerRecord.CName)parsed.Answers[0]).Data, Is.EqualTo("www"));
            // CNAME 不参与地址解析
            Assert.That(parsed.GetAddresses(), Is.Empty);
        });
    }

    [Test]
    public void SkipsUnsupportedRecordTypesWithoutBreakingTheNextRecord()
    {
        var mx = Record(15, 4, [1, 2, 3, 4]);
        var a = Record(1, 4, [198, 51, 100, 9]);
        var response = BuildResponse(answerCount: 2, record: [.. mx, .. a]);

        var parsed = new NetworkTestService.DnsQueryUdpResponse(response);

        Assert.Multiple(() =>
        {
            Assert.That(parsed.Answers, Has.Count.EqualTo(1));
            Assert.That(parsed.GetAddresses().ToArray(), Is.EqualTo(new[] { IPAddress.Parse("198.51.100.9") }));
        });
    }

    [Test]
    public void TruncatedAnswerHeaderThrows()
    {
        var response = BuildResponse(answerCount: 1, record: [0xc0, 0x0c, 0, 1]);

        Assert.Throws<FormatException>(() => new NetworkTestService.DnsQueryUdpResponse(response));
    }

    [Test]
    public void TruncatedAnswerPayloadThrows()
    {
        var response = BuildResponse(answerCount: 1, record: Record(1, 8, [203, 0, 113, 17]));

        Assert.Throws<FormatException>(() => new NetworkTestService.DnsQueryUdpResponse(response));
    }

    [Test]
    public void OutOfBoundsCompressionPointerThrows()
    {
        var response = BuildResponse(answerCount: 0, record: []);
        // 追加一条指向报文之外的指针记录
        var withPointer = new byte[response.Length + 12];
        response.CopyTo(withPointer, 0);
        withPointer[7] = 1;
        new byte[] { 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4 }.CopyTo(withPointer, response.Length);
        // 把指针改成越界目标
        withPointer[response.Length + 1] = 0xFF;

        Assert.Throws<FormatException>(() => new NetworkTestService.DnsQueryUdpResponse(withPointer));
    }

    [Test]
    public void TruncatedQuestionSectionThrows()
    {
        var query = NetworkTestService.DnsQueryUdpRequest.CreateDnsQuery("example.test");
        // 去掉问题部分的类型与类字段
        var response = new byte[query.Length - 2];
        Array.Copy(query, response, response.Length);
        response[5] = 1;

        Assert.Throws<FormatException>(() => new NetworkTestService.DnsQueryUdpResponse(response));
    }

    static byte[] BuildResponse(int answerCount, byte[] record)
    {
        var query = NetworkTestService.DnsQueryUdpRequest.CreateDnsQuery("example.test");
        var response = new byte[query.Length + record.Length];
        query.CopyTo(response, 0);
        response[2] = 0x81;
        response[3] = 0x80;
        response[6] = 0;
        response[7] = (byte)answerCount;
        record.CopyTo(response, query.Length);
        return response;
    }

    /// <summary>
    /// 构造一条回答记录：名字用 <c>0xc00c</c> 压缩指针指向问题部分
    /// </summary>
    static byte[] Record(int type, int dataLength, byte[] data)
    {
        var record = new byte[12 + data.Length];
        record[0] = 0xc0;
        record[1] = 0x0c;
        record[2] = (byte)(type >> 8);
        record[3] = (byte)type;
        record[4] = 0;
        record[5] = 1;
        record[6] = 0;
        record[7] = 0;
        record[8] = 0;
        record[9] = 60;
        record[10] = (byte)(dataLength >> 8);
        record[11] = (byte)dataLength;
        data.CopyTo(record, 12);
        return record;
    }

    #endregion 行为基线：DNS 应答解析

    #region 顺序与语句块守卫

    /// <summary>
    /// <c>TestDNSAsync</c>：安全 DNS 回退 → 超时 → 计时 → 查询的顺序不变
    /// </summary>
    [Test]
    public void TestDnsKeepsItsOrder()
    {
        var body = QUAL31Source.GetBody(QUAL31Source.Code(Source),
            "public async Task<(long DelayMs, IPAddress[] Address)> TestDNSAsync(");

        QUAL31Source.AssertInOrder(body, "TestDNSAsync",
            ["ProxySettings.ProxyModeValue", "TestDnsWithSafeServersAsync"],
            ["CancellationTokenSource.CreateLinkedTokenSource"],
            ["Stopwatch.StartNew()"],
            ["Dns.GetHostAddressesAsync", "QueryDnsAsync"]);
    }

    /// <summary>
    /// Hosts / DNSIntercept 模式下改用安全 DNS 服务器的分支逐字保留
    /// </summary>
    [Test]
    public void SafeDnsServerFallbackIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "安全 DNS 回退",
            "foreach (var safeServer in IDnsAnalysisService.DNS_Dnspods)",
            "{",
            "    try",
            "    {",
            "        var result = await TestDNSAsync(testDomain, safeServer.ToString(), dnsServerPort, dnsRecordType, cancellationToken);",
            "        if (result.Address.Length > 0)",
            "            return result;",
            "    }",
            "    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }",
            "    catch (Exception) { }",
            "}",
            "return (0, Array.Empty<IPAddress>());");
    }

    /// <summary>
    /// UDP 查询分支逐字保留（<c>UdpClient</c> 的释放时机与 <c>watch.Stop()</c> 的位置不能动）
    /// </summary>
    [Test]
    public void UdpDnsQueryBlockIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "UDP DNS 查询",
            "var server = IPAddress.Parse(dnsServerIp);",
            "using UdpClient udpClient = new UdpClient(server.AddressFamily);",
            "udpClient.Connect(new IPEndPoint(server, dnsServerPort));",
            "var query = new DnsQueryUdpRequest(testDomain, dnsRecordType);",
            "await udpClient.SendAsync(query, timeout.Token);",
            "var receivedData = await udpClient.ReceiveAsync(timeout.Token);",
            "watch.Stop();",
            "var dnsQueryResponse = new DnsQueryUdpResponse(receivedData.Buffer);",
            "ValidateDnsResponse(dnsQueryResponse, query.QueryId);",
            "return (watch.ElapsedMilliseconds, dnsQueryResponse.GetAddresses().ToArray());");
    }

    /// <summary>
    /// 系统默认 DNS 分支逐字保留
    /// </summary>
    [Test]
    public void SystemDefaultDnsBranchIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "系统默认 DNS",
            "if (string.Equals(dnsServerIp, \"System Default\", StringComparison.OrdinalIgnoreCase))",
            "{",
            "    var addresses = await Dns.GetHostAddressesAsync(testDomain, timeout.Token).WaitAsync(timeout.Token);",
            "    return (watch.ElapsedMilliseconds, addresses);",
            "}");
    }

    /// <summary>
    /// 回答记录头解析逐字保留（长度越界与载荷越界两道校验）
    /// </summary>
    [Test]
    public void AnswerRecordHeaderParsingIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "回答记录头解析",
            "position = ParseName(response, position, out var parsedName);",
            "if (position + 10 > response.Length)",
            "    throw new FormatException(\"DNS answer record header exceeds packet length.\");",
            "int @type = (response[position++] << 8) | response[position++];",
            "int @class = (response[position++] << 8) | response[position++];",
            "long ttl = ((uint)response[position++] << 24) | ((uint)response[position++] << 16) | ((uint)response[position++] << 8) | response[position++];",
            "int dataLength = (response[position++] << 8) | response[position++];",
            "if (dataLength < 0 || position + dataLength > response.Length)",
            "    throw new FormatException(\"DNS answer record payload exceeds packet length.\");");
    }

    /// <summary>
    /// 回答记录四个分支的关键语句与日志文案不得丢失
    /// </summary>
    [Test]
    public void AnswerRecordBranchesKeepTheirStatements()
    {
        var statements = QUAL31Source.Statements(Source);

        Assert.Multiple(() =>
        {
            Assert.That(statements, Does.Contain("if (@type == (int)DnsQueryAnswerRecord.DnsRecordType.A && dataLength == 4)"));
            Assert.That(statements, Does.Contain("else if (@type == (int)DnsQueryAnswerRecord.DnsRecordType.AAAA && dataLength == 16)"));
            Assert.That(statements, Does.Contain("else if (type == (int)DnsQueryAnswerRecord.DnsRecordType.CNAME)"));
            Assert.That(statements, Does.Contain("new IPAddress(response.AsSpan(position, 4))"));
            Assert.That(statements, Does.Contain("new IPAddress(response.AsSpan(position, 16))"));
            Assert.That(statements, Does.Contain("ParseName(response, position, out var parsedCName);"));
            Assert.That(statements, Does.Contain("if (string.IsNullOrEmpty(parsedCName))"));
            Assert.That(statements, Does.Contain("$\"解析 DNS CName字段异常 name :{parsedName}, data length :{dataLength}\""));
            Assert.That(statements, Does.Contain("$\"未支持的 DNS响应记录 type :{@type} ,class :{@class} name :{parsedName}, data length :{dataLength}\""));
        });
    }

    /// <summary>
    /// 域名标签解析（<c>ParseName</c> 的非指针分支）逐字保留
    /// </summary>
    [Test]
    public void DnsLabelParsingIsPreservedVerbatim()
    {
        var statements = QUAL31Source.Statements(Source);
        // 拆分后这段语句搬进了 AppendLabel；拆分前它就在 ParseName 里，因此锚点按形态二选一
        var anchor = statements.Contains("private static int AppendLabel(", StringComparison.Ordinal)
            ? "private static int AppendLabel(byte[] response, int position, int labelLen, StringBuilder nameBuilder)"
            : null;

        QUAL31Source.AssertBlockAfter(statements, "DNS 标签解析", anchor,
            "position++;",
            "if (position + labelLen > response.Length)",
            "    throw new FormatException(\"DNS label exceeds packet length.\");",
            "nameBuilder.Append(Encoding.ASCII.GetString(response, position, labelLen));",
            "position += labelLen;",
            "if (position < response.Length && response[position] != 0)",
            "{",
            "    nameBuilder.Append('.');",
            "}");
    }

    /// <summary>
    /// 压缩指针解析与步数上限不得丢失
    /// </summary>
    [Test]
    public void DnsCompressionPointerParsingKeepsItsGuards()
    {
        var statements = QUAL31Source.Statements(Source);

        Assert.Multiple(() =>
        {
            Assert.That(statements, Does.Contain("if (++steps > response.Length)"));
            Assert.That(statements, Does.Contain("throw new FormatException(\"Invalid DNS name compression.\");"));
            Assert.That(statements, Does.Contain("if (labelLen >= 192)"));
            Assert.That(statements, Does.Contain("int pointer = ((labelLen & 0x3F) << 8) | response[position + 1];"));
            Assert.That(statements, Does.Contain("throw new FormatException(\"Out-of-bounds DNS compression pointer.\");"));
            Assert.That(statements, Does.Contain("throw new FormatException(\"Truncated DNS compression pointer.\");"));
            Assert.That(statements, Does.Contain("throw new FormatException(\"DNS name exceeds packet length.\");"));
        });
    }

    /// <summary>
    /// 查询报文头与问题体的构造逐字保留
    /// </summary>
    [Test]
    public void DnsQueryBuildingIsPreservedVerbatim()
    {
        var statements = QUAL31Source.Statements(Source);

        QUAL31Source.AssertBlock(statements, "查询报文头",
            "query[0] = (byte)(queryId >> 8);",
            "query[1] = (byte)(queryId & 0xFF);",
            "query[2] = 0x01;",
            "query[5] = 0x01;");

        QUAL31Source.AssertBlock(statements, "查询问题体",
            "string[] domainParts = domainName.Split('.');",
            "int currentPosition = 12;",
            "foreach (var domainPart in domainParts)",
            "{",
            "    query[currentPosition++] = (byte)domainPart.Length;",
            "    var fillBytes = Encoding.ASCII.GetBytes(domainPart);",
            "    fillBytes.CopyTo(query, currentPosition);",
            "    currentPosition += fillBytes.Length;",
            "}",
            "query[currentPosition++] = 0x00;",
            "query[currentPosition++] = 0x00;",
            "query[currentPosition++] = (byte)type;",
            "query[currentPosition++] = 0x00;",
            "query[currentPosition++] = 0x01;");
    }

    /// <summary>
    /// 下载测速的整包读取与缓冲归还逐字保留
    /// </summary>
    [Test]
    public void DownloadSpeedDrainLoopIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "下载测速读取",
            "long totalBytes = 0;",
            "using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);",
            "var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);",
            "try",
            "{",
            "    int bytesRead;",
            "    while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken)) > 0)",
            "    {",
            "        totalBytes += bytesRead;",
            "    }",
            "}",
            "finally",
            "{",
            "    System.Buffers.ArrayPool<byte>.Shared.Return(buffer);",
            "}");
    }

    /// <summary>
    /// 速率换算不得被改动
    /// </summary>
    [Test]
    public void RateCalculationIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "速率换算",
            "if (seconds == 0)",
            "    throw new ArgumentException(\"时间不能小于0\", nameof(seconds));",
            "long bits = byteArrayLength * 8;",
            "double megabits = bits / 1_000_000.0;",
            "return megabits / seconds;");
    }

    /// <summary>
    /// DoH 校验（必须 HTTPS、3 秒超时、响应校验）逐字保留
    /// </summary>
    [Test]
    public void DnsOverHttpsValidationIsPreservedVerbatim()
    {
        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "DoH 校验",
            "if (!Uri.TryCreate(dohServer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)",
            "    throw new ArgumentException(\"DoH server must be an HTTPS URI.\", nameof(dohServer));",
            "using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);",
            "timeout.CancelAfter(TimeSpan.FromSeconds(3));",
            "using var request = new HttpRequestMessage(HttpMethod.Post, uri);",
            "request.Headers.TryAddWithoutValidation(\"Accept\", \"application/dns-message\");",
            "var query = new DnsQueryUdpRequest(testDomain, dnsRecordType);",
            "request.Content = new ByteArrayContent(query);",
            "request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(\"application/dns-message\");");

        QUAL31Source.AssertBlock(QUAL31Source.Statements(Source), "DNS 响应校验",
            "if (response.QueryId != queryId || (response.Flags & 0x8000) == 0 || (response.Flags & 0x000f) != 0)",
            "    throw new IOException(\"DNS response does not match the query or indicates an error.\");");
    }

    /// <summary>
    /// byte 数组形式的地址解析逐字保留（长度既不是 4 也不是 16 时返回 null）
    /// </summary>
    [Test]
    public void AddressArrayReadingIsPreservedVerbatim()
    {
        var statements = QUAL31Source.Statements(Source);
        var anchor = statements.Contains("static IPAddress? ReadAddressFromArray(", StringComparison.Ordinal)
            ? "static IPAddress? ReadAddressFromArray(ref Utf8JsonReader reader)"
            : null;

        QUAL31Source.AssertBlockAfter(statements, "byte 数组地址解析", anchor,
            "List<byte> bytes = new List<byte>();",
            "while (reader.Read())",
            "{",
            "    if (reader.TokenType == JsonTokenType.EndArray)",
            "        break;",
            "    if (reader.TokenType == JsonTokenType.Number)",
            "    {",
            "        bytes.Add((byte)reader.GetInt32());",
            "    }",
            "    else if (reader.TokenType == JsonTokenType.String)",
            "    {",
            "        if (byte.TryParse(reader.GetString(), out byte byteValue))",
            "        {",
            "            bytes.Add(byteValue);",
            "        }",
            "    }",
            "}");

        Assert.That(statements, Does.Contain("bytes.Count == 4 || bytes.Count == 16 ? new IPAddress(bytes.ToArray()) : default"),
            "数组长度校验被改动");
    }

    #endregion 顺序与语句块守卫
}
