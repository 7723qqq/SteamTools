// 本文件属于 ref/Common 中 BD.Common.Settings.V4 的分叉，改动需同步上游，差异清单见同目录 README.md。
// ReSharper disable once CheckNamespace
namespace BD.WTTS.Settings.Abstractions;

/// <summary>
/// 值类型的设置属性基类
/// </summary>
/// <remarks>
/// 构造、订阅变更、写入与释放全部由 <see cref="SettingsPropertyCore{TValue, TSettings}"/> 提供。
/// 值类型分支不覆写任何虚方法：值类型没有 <see langword="null"/>，既不需要
/// 「值等于默认值时向模型写 null」，也不需要字符串空白规范化，写入模型的值始终是当前值本身。
/// </remarks>
public class SettingsStructPropertyBase<TValue, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TSettings> : SettingsPropertyCore<TValue, TSettings>
    where TValue : struct
    where TSettings : new()
{
    public SettingsStructPropertyBase(TValue @default = default, bool autoSave = true, [CallerMemberName] string? propertyName = null)
        : base(@default, autoSave, propertyName)
    {
    }
}
