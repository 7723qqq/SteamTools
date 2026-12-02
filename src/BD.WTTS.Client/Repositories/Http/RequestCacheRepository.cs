using Fusillade;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Repositories;

internal sealed class RequestCacheRepository : CacheRepository<RequestCache, string>, IRequestCacheRepository
{
    const string CacheDirName = "Http";

    async Task IRequestCache.SaveAsync(
        HttpRequestMessage request,
        HttpResponseMessage response,
        string key,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
            return; // 仅缓存成功的状态码

        if (request.Headers.TryGetValues(ApiConstants.Headers.Request.SecurityKey, out var _) ||
            request.Headers.TryGetValues(ApiConstants.Headers.Request.SecurityKeyHex, out var _))
        {
            // 加密的数据不进行缓存
            return;
        }

        var rspContent = response.Content;
        if (rspContent == null)
            return;

        var bytes = await rspContent.ReadAsByteArrayAsync(cancellationToken);
        if (!bytes.Any_Nullable())
            return;

        var requestUriString = IRequestCacheRepository.GetOriginalRequestUri(request);
        var fileTypeResult = FileFormat.AnalyzeFileType(bytes);
        var hashKey = Hashs.String.SHA384(bytes, false);
        var fileEx = fileTypeResult.FileEx;
        var fileName = hashKey + fileEx;
        var subDirName = fileTypeResult.ImageFormat.HasValue ? "Images" : "Binaries";
        var hash_0 = hashKey[..2];
        var hash_1 = hashKey[2..4]; // 通过两级目录来避免文件夹内文件过多造成的性能下降
        var relativePath = Path.Combine(CacheDirName, subDirName, hash_0, hash_1, fileName);
        var baseDirPath = Path.Combine(IOPath.CacheDirectory, CacheDirName, subDirName, hash_0, hash_1);
        IOPath.DirCreateByNotExists(baseDirPath);
        var filePath = Path.Combine(baseDirPath, fileName);
        var isWriteFile = true;
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Exists)
            {
                if (isWriteFile = fileInfo.Length != bytes.Length)
                {
                    fileInfo.Delete();
                }
            }
        }
        catch
        {
            // 探测已有缓存文件（被占用、无权限等）失败时保持 isWriteFile 原值，
            // 继续尝试写入，写入失败会走下面的 catch
        }
        if (isWriteFile)
        {
            try
            {
                await File.WriteAllBytesAsync(filePath, bytes, cancellationToken); // 写入文件
            }
            catch
            {
                return;
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        IOPath.FileIfExistsItDelete(filePath);
                    }
                    catch
                    {
                        // 取消后清理半成品文件失败（被占用、无权限等）不影响本次结果，忽略即可
                    }
                }
            }
        }

        if (cancellationToken.IsCancellationRequested)
            return;

        key = UniqueKeyForRequest(requestUriString, request);

        var entity = new RequestCache
        {
            Id = key,
            HttpMethod = request.Method.Method,
            RequestUri = requestUriString,
            RelativePath = relativePath,
        };
        await InsertOrUpdateAsync(entity, cancellationToken);
    }

    public async Task UpdateUsageTimeByIdAsync(string id, CancellationToken cancellationToken)
    {
        var dbConnection = await GetDbConnection().ConfigureAwait(false);
        await AttemptAndRetry(async t =>
        {
            t.ThrowIfCancellationRequested();
            const string sql = $"{SQLStrings.Update}[{RequestCache.TableName}] " +
               $"set [{RequestCache.ColumnName_UsageTime}] = ? " +
               $"where [{RequestCache.ColumnName_Id}] = ?";
            var r = await dbConnection.ExecuteAsync(sql, DateTimeOffset.UtcNow.Ticks, id);
            return r;
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    async Task<byte[]?> IRequestCache.FetchAsync(
        HttpRequestMessage request,
        string key,
        CancellationToken cancellationToken)
    {
        var requestUriString = IRequestCacheRepository.GetOriginalRequestUri(request);
        key = UniqueKeyForRequest(requestUriString, request);

        var entity = await FirstOrDefaultAsync(x => x.Id == key &&
            x.HttpMethod == request.Method.Method &&
            x.RequestUri == requestUriString,
            cancellationToken);

        if (!cancellationToken.IsCancellationRequested && entity != null)
        {
            Task2.InBackground(async () =>
            {
                try
                {
                    await UpdateUsageTimeByIdAsync(entity.Id, cancellationToken);
                }
                catch
                {
                    // 更新使用时间只是缓存淘汰依据，失败不影响本次命中返回，忽略即可
                }
            });
            try
            {
                var filePath = Path.Combine(IOPath.CacheDirectory, entity.RelativePath);
                if (File.Exists(filePath))
                {
                    var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken);
                    return bytes;
                }
            }
            catch
            {
                goto reZero;
            }
        }

    // 未命中必须返回 null：Fusillade 的 OfflineHttpMessageHandler 把非 null 一律当成命中，
    // 返回空数组会变成 200 OK + 空 body，而不是 503 ServiceUnavailable
    reZero: return null;
    }

    public async Task<int> DeleteAllAsync()
    {
        var dbConnection = await GetDbConnection().ConfigureAwait(false);
        var r = await dbConnection.DeleteAllAsync<RequestCache>();
        return r;
    }

    public async Task<int> DeleteAllAsync(DateTimeOffset dateTimeOffset)
    {
        var dbConnection = await GetDbConnection().ConfigureAwait(false);
        const string sql = $"{SQLStrings.DeleteFrom}[{RequestCache.TableName}] " +
               $"where [{RequestCache.ColumnName_UsageTime}] < ?";
        var r = await dbConnection.ExecuteAsync(sql, dateTimeOffset.UtcTicks);
        return r;
    }

    static string UniqueKeyForRequest(string originalRequestUri, HttpRequestMessage request)
    {
        // https://github.com/reactiveui/Fusillade/blob/2.4.67/src/Fusillade/RateLimitedHttpMessageHandler.cs#L54-L89
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA384);
        AppendUtf8(hasher, originalRequestUri);
        hasher.AppendData("\r\n"u8);
        AppendUtf8(hasher, request.Method.Method);
        hasher.AppendData("\r\n"u8);
        AppendHeaderValues(hasher, request.Headers.Accept);
        hasher.AppendData("\r\n"u8);
        hasher.AppendData("gzip|deflate|br"u8);
        hasher.AppendData("\r\n"u8);
        var referrer = request.Headers.Referrer;
        if (referrer == default)
            hasher.AppendData("http://example"u8);
        else
            AppendUtf8(hasher, referrer.ToString());
        hasher.AppendData("\r\n"u8);
        AppendHeaderValues(hasher, request.Headers.UserAgent);
        hasher.AppendData("\r\n"u8);
        if (request.Headers.Authorization != null)
        {
            var parameter = request.Headers.Authorization.Parameter;
            if (!string.IsNullOrEmpty(parameter))
                AppendUtf8(hasher, parameter);
            AppendUtf8(hasher, request.Headers.Authorization.Scheme);
            hasher.AppendData("\r\n"u8);
        }

        Span<byte> hash = stackalloc byte[Hashs.String.Lengths.SHA384];
        hasher.GetHashAndReset(hash);
        return Convert.ToHexStringLower(hash);

        static void AppendHeaderValues(IncrementalHash hasher, IEnumerable<object> items)
        {
            foreach (var item in items)
            {
                var str = item.ToString();
                if (!string.IsNullOrEmpty(str))
                    AppendUtf8(hasher, str);
                hasher.AppendData("|"u8);
            }
        }

        static void AppendUtf8(IncrementalHash hasher, string value)
        {
            var maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
            if (maxBytes <= 256)
            {
                Span<byte> buf = stackalloc byte[maxBytes];
                var written = Encoding.UTF8.GetBytes(value, buf);
                hasher.AppendData(buf[..written]);
            }
            else
            {
                var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(maxBytes);
                try
                {
                    var written = Encoding.UTF8.GetBytes(value, rented);
                    hasher.AppendData(rented, 0, written);
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }
    }
}
