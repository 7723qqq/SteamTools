using Avalonia.Controls.Notifications;
using BD.WTTS.UI.Views.Controls;
using AvaloniaNotification = Avalonia.Controls.Notifications.Notification;
using AvaNotificationType = Avalonia.Controls.Notifications.NotificationType;

namespace BD.WTTS.Services.Implementation;

[TemplatePart("PART_Items", typeof(Panel))]
[PseudoClasses(":topleft", ":topright", ":bottomleft", ":bottomright")]
sealed class AvaloniaToastServiceImpl : IToastService
{
    public static AvaloniaToastServiceImpl Instance { get; } = (AvaloniaToastServiceImpl)Ioc.Get<IToastService>();

    const string TAG = "AvaloniaToastService";

    /// <summary>
    /// 宿主窗口就绪前排队等待显示的提示上限，超出时丢弃最早的并记录日志
    /// </summary>
    const int maxPendingCount = 20;

    /// <summary>
    /// 宿主窗口就绪前排队等待显示的提示，避免启动阶段的提示被静默丢弃
    /// </summary>
    readonly List<PendingToast> pendingToasts = new();

    public SnackbarManager? NotificationManager { get; private set; }
    TopLevel? notificationHost;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static AvaNotificationType GetNotificationType(ToastIcon icon) => icon switch
    {
        ToastIcon.Info => AvaNotificationType.Information,
        ToastIcon.Success => AvaNotificationType.Success,
        ToastIcon.Warning => AvaNotificationType.Warning,
        ToastIcon.Error => AvaNotificationType.Error,
        _ => AvaNotificationType.Information,
    };

    public void SetSnackbarManager(TopLevel host)
    {
        if (ReferenceEquals(notificationHost, host))
        {
            EnsureInstalled();
            FlushPendingToasts();
            return;
        }

        NotificationManager?.Uninstall();
        notificationHost = host;
        NotificationManager = new SnackbarManager(host)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 5,
        };
        FlushPendingToasts();
    }

    /// <summary>
    /// 显示Toast
    /// </summary>
    /// <param name="icon"></param>
    /// <param name="text"></param>
    /// <param name="duration">毫秒时长，<see langword="null"/> 表示沿用默认时长</param>
    public void Show(ToastIcon icon, string text, int? duration = null)
    {
        // 显示层消毒，完整详情仍写入日志
        var sanitized = DisplayLayerHelper.SanitizeText(text);
        if (!string.Equals(sanitized, text, StringComparison.Ordinal))
        {
            Log.Warn(TAG, "Toast 文本已消毒，完整内容: {0}", text);
        }

        if (sanitized.Length == 0)
        {
            // 只有原始文本本身为空才会走到这里，消毒不会让非空文本变成空
            Log.Warn(TAG, "Toast 文本为空，没有可展示内容");
            return;
        }

        if (NotificationManager == null)
        {
            var host = AvaloniaWindowManagerImpl.GetWindowTopLevel();
            if (host != null)
                SetSnackbarManager(host);
        }

        var notificationType = GetNotificationType(icon);

        if (NotificationManager == null)
        {
            // 启动阶段宿主窗口尚未就绪，排队等待而不是静默丢弃
            EnqueuePendingToast(notificationType, sanitized, duration);
            return;
        }

        EnsureInstalled();
        FlushPendingToasts();
        NotificationManager.Show(sanitized, notificationType: notificationType, expiration: DisplayLayerHelper.ToExpiration(duration));
    }

    /// <inheritdoc cref="Show(ToastIcon, string, int?)"/>
    public void Show(ToastIcon icon, string text, ToastLength duration)
    {
        Show(icon, text, (int)duration);
    }

    /// <summary>
    /// 宿主尚未挂到视觉树时安装会失败，通知会一直排队，这里在显示前重试一次安装
    /// </summary>
    void EnsureInstalled()
    {
        if (NotificationManager is { IsInstalled: false } manager && notificationHost != null)
            manager.Install(notificationHost);
    }

    void EnqueuePendingToast(AvaNotificationType notificationType, string text, int? duration)
    {
        if (pendingToasts.Count >= maxPendingCount)
        {
            pendingToasts.RemoveAt(0);
            Log.Warn(TAG, "排队等待显示的提示已达上限 {0}，丢弃最早的一条", maxPendingCount);
        }

        pendingToasts.Add(new PendingToast(notificationType, text, duration));
        Log.Warn(TAG, "宿主窗口尚未就绪，提示已排队等待显示: {0}", text);
    }

    void FlushPendingToasts()
    {
        if (NotificationManager == null || pendingToasts.Count == 0)
            return;

        var pending = pendingToasts.ToArray();
        pendingToasts.Clear();

        foreach (var toast in pending)
        {
            NotificationManager.Show(toast.Text, notificationType: toast.NotificationType, expiration: DisplayLayerHelper.ToExpiration(toast.Duration));
        }
    }

    sealed record PendingToast(AvaNotificationType NotificationType, string Text, int? Duration);
}
