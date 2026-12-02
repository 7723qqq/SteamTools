// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.HttpServer/RequestLoggingMilldeware.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 请求日志中间件
/// </summary>
sealed class RequestLoggingMiddleware
{
    readonly ILogger<RequestLoggingMiddleware> logger;

    public RequestLoggingMiddleware(ILogger<RequestLoggingMiddleware> logger)
    {
        this.logger = logger;
    }

    /// <summary>
    /// 处理请求
    /// </summary>
    /// <param name="context"></param>
    /// <param name="next"></param>
    /// <returns></returns>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var feature = new RequestLoggingFeature();
        context.Features.Set<IRequestLoggingFeature>(feature);
        var started = Stopwatch.GetTimestamp();

        await next(context);

        if (feature.Enable == false)
        {
            return;
        }

        var exception = context.GetForwarderErrorFeature()?.Exception;
        if (exception == null)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                var request = context.Request;
                var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                logger.LogInformation("{Method} {Scheme}://{Host}{Path} responded {StatusCode} in {ElapsedMs} ms",
                    request.Method, request.Scheme, request.Host, request.Path, context.Response.StatusCode, elapsedMs);
            }
        }
        else if (IsError(exception))
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                var request = context.Request;
                var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                logger.LogError(exception, "{Method} {Scheme}://{Host}{Path} responded {StatusCode} in {ElapsedMs} ms",
                    request.Method, request.Scheme, request.Host, request.Path, context.Response.StatusCode, elapsedMs);
            }
        }
        else if (logger.IsEnabled(LogLevel.Warning))
        {
            var request = context.Request;
            var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            logger.LogWarning("{Method} {Scheme}://{Host}{Path} responded {StatusCode} in {ElapsedMs} ms{NewLine}{ExceptionMessage}",
                request.Method, request.Scheme, request.Host, request.Path, context.Response.StatusCode, elapsedMs, Environment.NewLine, GetMessage(exception));
        }
    }

    /// <summary>
    /// 是否为错误
    /// </summary>
    /// <param name="exception"></param>
    /// <returns></returns>
    static bool IsError(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return false;
        }

        if (HasInnerException<ConnectionAbortedException>(exception))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 是否有内部异常异常
    /// </summary>
    /// <typeparam name="TInnerException"></typeparam>
    /// <param name="exception"></param>
    /// <returns></returns>
    static bool HasInnerException<TInnerException>(Exception exception)
        where TInnerException : Exception
    {
        var inner = exception.InnerException;
        while (inner != null)
        {
            if (inner is TInnerException)
            {
                return true;
            }
            inner = inner.InnerException;
        }
        return false;
    }

    /// <summary>
    /// 获取异常信息
    /// </summary>
    /// <param name="exception"></param>
    /// <returns></returns>
    static string GetMessage(Exception exception)
    {
        var ex = exception;
        var builder = new StringBuilder();

        while (ex != null)
        {
            var type = ex.GetType();
            builder.Append(type.Namespace).Append('.').Append(type.Name).Append(": ").AppendLine(ex.Message);
            ex = ex.InnerException;
        }
        return builder.ToString();
    }

    sealed class RequestLoggingFeature : IRequestLoggingFeature
    {
        public bool Enable { get; set; } = true;
    }
}