// ReSharper disable once CheckNamespace
namespace BD.WTTS.UI.ViewModels;

public partial class MessageBoxWindowViewModel : DialogWindowViewModel
{
    [Reactive]
    public partial object? Content { get; set; }

    [Reactive]
    public partial bool IsCancelcBtn { get; set; }

    [Reactive]
    public partial bool IsShowRememberChoose { get; set; }

    [Reactive]
    public partial bool RememberChoose { get; set; }

    /// <summary>
    /// 消息框图标
    /// </summary>
    [Reactive]
    public partial MessageBox.Image Icon { get; set; }

    /// <summary>
    /// 是否显示错误图标
    /// </summary>
    [Reactive]
    public partial bool IsErrorIcon { get; set; }

    /// <summary>
    /// 是否显示警告图标
    /// </summary>
    [Reactive]
    public partial bool IsWarningIcon { get; set; }

    /// <summary>
    /// 设置图标并同步对应的可见性属性，供视图直接绑定
    /// </summary>
    /// <param name="icon">消息框图标</param>
    /// <remarks>
    /// 只渲染警告与错误外观；Hand / Stop 与 Error 同值，Exclamation 与 Warning 同值，
    /// 其余图标（Information / Question / 非标准图标）不渲染图标。
    /// </remarks>
    public void SetIcon(MessageBox.Image icon)
    {
        Icon = icon;
        IsErrorIcon = icon is MessageBox.Image.Error;
        IsWarningIcon = icon is MessageBox.Image.Warning;
    }
}
