using Logger = NLog.Logger;
#if ANDROID || __ANDROID__
using JavaObject = Java.Lang.Object;
using JavaThread = Java.Lang.Thread;
using JavaThrowable = Java.Lang.Throwable;
#endif
#if !ANDROID && !IOS
using Avalonia.Threading;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

partial class Startup // 全局异常处理
{
    /// <summary>
    /// 全局异常处理
    /// </summary>
    public static class GlobalExceptionHandler
    {
        const string TAG = nameof(GlobalExceptionHandler);

        static int index_exceptions;
        static readonly int[] exceptions = new int[3];
        static readonly object lock_global_ex_log = new();
        static readonly Lazy<Logger> _logger = new(LogManager.GetCurrentClassLogger);

        static Logger Logger => _logger.Value;

#if ANDROID || __ANDROID__
        sealed class UncaughtExceptionHandler : JavaObject, JavaThread.IUncaughtExceptionHandler
        {
            readonly Action<JavaThread, JavaThrowable> action;
            readonly JavaThread.IUncaughtExceptionHandler? @interface;

            public UncaughtExceptionHandler(Action<JavaThread, JavaThrowable> action, JavaThread.IUncaughtExceptionHandler? @interface = null)
            {
                this.action = action;
                this.@interface = @interface;
            }

            public void UncaughtException(JavaThread t, JavaThrowable e)
            {
                @interface?.UncaughtException(t, e);
                action(t, e);
            }
        }
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Init()
        {
#if __ANDROID__
            JavaThread.DefaultUncaughtExceptionHandler = new UncaughtExceptionHandler((_, ex) =>
            {
                Handler(ex, nameof(Java));
            }, JavaThread.DefaultUncaughtExceptionHandler);
#endif
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    Handler(ex, nameof(AppDomain), e.IsTerminating);
                }
            };

            // ReactiveUI 28 已经移除 RxApp.DefaultExceptionHandler：RxState.DefaultExceptionHandler 是只读的，
            // 只能通过 ReactiveUIBuilder.WithExceptionHandler 在进程内第一次 BuildApp() 时发布
            // （见 Program.cs 的 UseReactiveUI），所以旧代码里的赋值写法既不存在也编译不过。
            //
            // 未订阅 ThrownExceptions 的命令 / 可观察管道出错时，ReactiveCommand 会把异常交给
            // RxState.DefaultExceptionHandler，默认处理器在 RxSchedulers.MainThreadScheduler 上重新抛出
            // UnhandledErrorException。该调度器在 Avalonia 上是 AvaloniaScheduler，它用 Dispatcher.Post 投递，
            // 异常先经过 Dispatcher.TryCatchWhen：没有任何订阅者时会被重新抛出，从调度器回调逃逸后落到上面的
            // AppDomain.UnhandledException（IsTerminating = true）并终止进程。
            //
            // 这里只把「ReactiveUI 自己包装出来的这一类异常」降级为记录日志后继续运行，
            // 其余未处理异常仍然照旧逃逸并终止进程，不改变本该终止的严重错误语义。
#if !ANDROID && !IOS
            // Dispatcher.UIThread 首次访问时会为当前线程创建调度器并登记为 UI 线程调度器，
            // Avalonia 的 InitializeUIThreadDispatcher 之后只会在同一个线程上替换实现；
            // Init() 由 Program.Main 同步调用（此之前没有任何 await），因此这里只会发生在主线程上。
            if (!Thread.CurrentThread.IsThreadPoolThread)
            {
                Dispatcher.UIThread.UnhandledException += (_, e) =>
                {
                    if (e.Exception is not UnhandledErrorException)
                        return;
                    Handler(e.Exception, nameof(RxState));
                    e.Handled = true;
                };
            }
#endif

            // 未被观察的任务异常（例如被丢弃的 Task）此前完全没有记录。
            // 只记录日志，不调用 SetObserved，不改变「不会终止进程」的现有语义。
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                if (e.Exception is Exception ex)
                {
                    Handler(ex, nameof(TaskScheduler));
                }
            };
        }

        public static void Handler(Exception ex, string name, bool? isTerminating = null)
        {
            var hashCode = ex.GetHashCode();
            if (exceptions.Contains(hashCode))
                return;

            lock (lock_global_ex_log)
            {
                if (index_exceptions >= exceptions.Length)
                    index_exceptions = 0;
                exceptions[index_exceptions++] = hashCode;
            }

            // NLog: catch any exception and log it.
            var message = "Stopped program because of exception, name: {1}, isTerminating: {0}";
            var args = new object?[] { isTerminating, name, };
#if DEBUG
            Console.WriteLine(string.Format(message, args));
#endif
            Logger.Error(ex, message, args);

#if WINDOWS || LINUX || APP_REVERSE_PROXY
            try
            {
                VisualStudioAppCenterSDK.UtilsImpl.Instance.InvokeUnhandledExceptionOccurred?.Invoke(null, ex);
            }
            catch
            {

            }
#endif

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)

            Startup? s;
            try
            {
                s = Instance;
            }
            catch
            {
                s = null;
            }

            if (s != null)
            {
                if (s.TryGetPlugins(out var plugins))
                {
                    foreach (var plugin in plugins)
                    {
                        try
                        {
                            plugin.OnUnhandledException(ex, name, isTerminating);
                        }
                        catch (Exception ex_plugin)
                        {
#if DEBUG
                            Console.WriteLine("(App)Close exception when OnUnhandledException");
                            Console.WriteLine(ex_plugin);
#endif
                            Logger.Error(ex_plugin,
                                "(App)Close exception when OnUnhandledException");
                        }
                    }
                }
            }
#endif

#if WINDOWS
            if (isTerminating == true)
            {
                var mbText =
$"""
{string.Format(message, args)}
{ex}
""";
                ShowApplicationCrash(mbText);
            }
#endif
        }

#if WINDOWS
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static WPFMessageBoxResult? ShowApplicationCrash(string content)
        {
            const string mbTitle = $"Application Crash - {AssemblyInfo.Trademark}";
            try
            {
                return WPFMessageBox.Show(content, mbTitle,
                    WPFMessageBoxButton.OK,
                    WPFMessageBoxImage.Error);
            }
            catch
            {
                return null;
            }
        }
#endif
    }
}