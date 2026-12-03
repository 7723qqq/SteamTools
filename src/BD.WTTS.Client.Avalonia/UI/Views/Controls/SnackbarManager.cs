using Avalonia.Controls.Notifications;
using NotificationType = Avalonia.Controls.Notifications.NotificationType;

namespace BD.WTTS.UI.Views.Controls;

/// <summary>
/// An <see cref="INotificationManager"/> that displays notifications in a <see cref="Window"/>.
/// </summary>
[TemplatePart("PART_Items", typeof(Panel))]
[PseudoClasses(":topleft", ":topright", ":bottomleft", ":bottomright")]
public class SnackbarManager : TemplatedControl, IManagedNotificationManager
{
    const string TAG = nameof(SnackbarManager);

    /// <summary>
    /// 模板应用前排队等待显示的通知上限，超出时丢弃最早的并记录日志
    /// </summary>
    const int maxPendingCount = 20;

    private IList? _items;
    private AdornerLayer? _adornerLayer;

    /// <summary>
    /// 模板尚未应用（<see cref="_items"/> 为空）时排队等待显示的通知，避免静默丢弃
    /// </summary>
    private readonly List<object> pendingContents = new();

    /// <summary>
    /// Defines the <see cref="Position"/> property.
    /// </summary>
    public static readonly StyledProperty<NotificationPosition> PositionProperty =
      AvaloniaProperty.Register<SnackbarManager, NotificationPosition>(nameof(Position), NotificationPosition.BottomRight);

    /// <summary>
    /// Defines which corner of the screen notifications can be displayed in.
    /// </summary>
    /// <seealso cref="NotificationPosition"/>
    public NotificationPosition Position
    {
        get { return GetValue(PositionProperty); }
        set { SetValue(PositionProperty, value); }
    }

    /// <summary>
    /// Defines the <see cref="MaxItems"/> property.
    /// </summary>
    public static readonly StyledProperty<int> MaxItemsProperty =
      AvaloniaProperty.Register<SnackbarManager, int>(nameof(MaxItems), 5);

    /// <summary>
    /// Defines the maximum number of notifications visible at once.
    /// </summary>
    public int MaxItems
    {
        get { return GetValue(MaxItemsProperty); }
        set { SetValue(MaxItemsProperty, value); }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SnackbarManager"/> class.
    /// </summary>
    public SnackbarManager()
    {
        UpdatePseudoClasses(Position);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SnackbarManager"/> class.
    /// </summary>
    /// <param name="host">The window that will host the control.</param>
    public SnackbarManager(TopLevel? host)
    {
        if (host != null)
        {
            Install(host);
        }
        else
        {
            Log.Error("SnackbarManager", "Install Faild, host is null");
        }

        UpdatePseudoClasses(Position);
    }

    static SnackbarManager()
    {
        HorizontalAlignmentProperty.OverrideDefaultValue<SnackbarManager>(HorizontalAlignment.Stretch);
        VerticalAlignmentProperty.OverrideDefaultValue<SnackbarManager>(VerticalAlignment.Stretch);
    }

    /// <inheritdoc/>
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        var itemsControl = e.NameScope.Find<Panel>("PART_Items");
        _items = itemsControl?.Children;
        FlushPendingContents();
    }

    /// <summary>
    /// 显示一条通知
    /// </summary>
    /// <param name="message">消息文本</param>
    /// <param name="title">标题</param>
    /// <param name="notificationType">通知类型</param>
    /// <param name="expiration">
    /// 过期时间，<see langword="null"/> 表示沿用 <see cref="INotification.Expiration"/> 的默认值，
    /// <see cref="TimeSpan.Zero"/> 表示不自动关闭
    /// </param>
    public void Show(string message, string? title = null, NotificationType notificationType = NotificationType.Information, TimeSpan? expiration = null)
    {
        Show(new Avalonia.Controls.Notifications.Notification(title, message, notificationType, expiration));
    }

    public void Show(INotification content)
    {
        Show(content as object);
    }

    /// <inheritdoc/>
    public async void Show(object content)
    {
        var notification = content as INotification;

        if (_items == null)
        {
            // 模板尚未应用，直接加入 _items 会被静默丢弃
            EnqueuePendingContent(content, notification?.Message ?? content?.ToString());
            return;
        }

        var infoBarControl = new Snackbar
        {
            MaxWidth = 500,
            IsOpen = true,
            IsClosable = true,
            Severity = InfoBarSeverity.Informational,
        };

        if (notification != null)
        {
            infoBarControl.Title = notification.Title;
            infoBarControl.Message = notification.Message;
            infoBarControl.Severity = notification.Type switch
            {
                NotificationType.Warning => InfoBarSeverity.Warning,
                NotificationType.Success => InfoBarSeverity.Success,
                NotificationType.Error => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational,
            };

            if (notification.OnClick != null)
            {
                infoBarControl.ActionButton = new Button
                {
                    Content = notification.Title,
                    Command = ReactiveCommand.Create(notification.OnClick),
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
            }
        }
        else
        {
            infoBarControl.Message = content.ToString();
        }

        infoBarControl.Closed += (sender, args) =>
        {
            notification?.OnClose?.Invoke();
            _items?.Remove(sender);
        };

        _items?.Add(infoBarControl);

        if (_items?.OfType<Snackbar>().Count(i => !i.IsClosing) > MaxItems)
        {
            _items.OfType<Snackbar>().First(i => !i.IsClosing).Close();
        }

        if (notification != null && notification.Expiration == TimeSpan.Zero)
        {
            return;
        }

        await Task.Delay(notification?.Expiration ?? TimeSpan.FromSeconds(5));

        infoBarControl.Close();
    }

    /// <summary>
    /// 模板尚未应用时排队等待显示，超出上限时丢弃最早的并记录日志
    /// </summary>
    void EnqueuePendingContent(object content, string? message)
    {
        if (pendingContents.Count >= maxPendingCount)
        {
            pendingContents.RemoveAt(0);
            Log.Warn(TAG, "排队等待显示的通知已达上限 {0}，丢弃最早的一条", maxPendingCount);
        }

        pendingContents.Add(content);
        Log.Warn(TAG, "通知宿主模板尚未应用，通知已排队等待显示: {0}", message);
    }

    /// <summary>
    /// 模板应用后补发排队等待显示的通知
    /// </summary>
    void FlushPendingContents()
    {
        if (_items == null || pendingContents.Count == 0)
            return;

        var pending = pendingContents.ToArray();
        pendingContents.Clear();

        foreach (var content in pending)
        {
            Show(content);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PositionProperty)
        {
            UpdatePseudoClasses(change.GetNewValue<NotificationPosition>());
        }
    }

    /// <summary>
    /// Installs the <see cref="WindowNotificationManager"/> within the <see cref="AdornerLayer"/>
    /// of the host <see cref="Window"/>.
    /// </summary>
    /// <param name="host">The <see cref="Window"/> that will be the host.</param>
    public void Install(TemplatedControl host)
    {
        var adornerLayer = AdornerLayer.GetAdornerLayer(host);

        if (adornerLayer is not null && !adornerLayer.Children.Contains(this))
        {
            _adornerLayer = adornerLayer;
            ZIndex = int.MaxValue;
            adornerLayer.Children.Add(this);
            AdornerLayer.SetAdornedElement(this, adornerLayer);
        }
        else if (adornerLayer is null)
        {
            // 宿主尚未挂到视觉树时拿不到装饰层，通知会排队到模板应用后再显示
            Log.Warn(TAG, "Install failed, adorner layer not found, notifications will be queued");
        }
    }

    /// <summary>
    /// 是否已挂到宿主的装饰层，未安装时通知只会排队等待
    /// </summary>
    internal bool IsInstalled => _adornerLayer != null;

    internal void Uninstall()
    {
        if (_adornerLayer is not { } adornerLayer)
            return;

        AdornerLayer.SetAdornedElement(this, null);
        adornerLayer.Children.Remove(this);
        _adornerLayer = null;
    }

    public void UpdatePseudoClasses(NotificationPosition position)
    {
        PseudoClasses.Set(":topleft", position == NotificationPosition.TopLeft);
        PseudoClasses.Set(":topright", position == NotificationPosition.TopRight);
        PseudoClasses.Set(":bottomleft", position == NotificationPosition.BottomLeft);
        PseudoClasses.Set(":bottomright", position == NotificationPosition.BottomRight);
    }

    /// <inheritdoc/>
    public void Close(INotification notification)
    {
        Dispatcher.UIThread.VerifyAccess();

        //if (_items.Remove(notification, out var notificationCard))
        //{
        //    notificationCard.Close();
        //}
    }

    /// <inheritdoc/>
    public void Close(object content)
    {
        Dispatcher.UIThread.VerifyAccess();

        //if (_items.Remove(content, out var notificationCard))
        //{
        //    notificationCard.Close();
        //}
    }

    /// <inheritdoc/>
    public void CloseAll()
    {
        Dispatcher.UIThread.VerifyAccess();

        //foreach (var kvp in _items)
        //{
        //    kvp.Close();
        //}

        pendingContents.Clear();
        _items?.Clear();
    }
}
