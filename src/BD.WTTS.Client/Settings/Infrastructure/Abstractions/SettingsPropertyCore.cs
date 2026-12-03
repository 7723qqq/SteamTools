// ReSharper disable once CheckNamespace
namespace BD.WTTS.Settings.Abstractions;

/// <summary>
/// 引用类型与值类型设置属性的共享实现
/// </summary>
/// <remarks>
/// <para>
/// 本目录是 <c>ref/Common</c> 中 <c>BD.Common.Settings.V4</c> 的分叉，改动需同步上游，
/// 差异清单见同目录 <c>README.md</c>。
/// </para>
/// <para>
/// 构造、<see cref="IOptionsMonitor{TOptions}.OnChange"/> 订阅、<c>SetValue</c>、<c>Save</c>、
/// <see cref="RaiseValueChanged"/>、<see cref="Reset"/>、<see cref="ToString"/> 与 <c>Dispose</c>
/// 在引用类型分支（<see cref="SettingsProperty{TValue, TSettings}"/>）与值类型分支
/// （<see cref="SettingsStructPropertyBase{TValue, TSettings}"/>）里逐行相同，只有两处语义不同：
/// 写入设置模型的值（<see cref="GetSetterValue"/> + <see cref="SetModelValue"/>）与读取实际值
/// （<see cref="GetActualValue"/>）。这两处保留为虚方法，其余收敛到这里。
/// </para>
/// </remarks>
public abstract class SettingsPropertyCore<TValue, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] TSettings>
    : SettingsPropertyBase<TValue>, IDisposable, INotifyPropertyChanged
    where TSettings : new()
{
    readonly Action<TSettings, TValue?> setter;
    readonly Func<TSettings, TValue?> getter;
    readonly IOptionsMonitor<TSettings> monitor;
    IDisposable? disposable;
    bool disposedValue;

    protected sealed override TValue? ModelValue => getter(monitor.CurrentValue);

    protected SettingsPropertyCore(TValue? @default, bool autoSave, string? propertyName)
    {
        var settingsType = typeof(TSettings);
        PropertyName = propertyName.ThrowIsNull();
        AutoSave = autoSave;
        Default = @default;
        (getter, setter) = SettingsPropertyAccessors<TSettings, TValue?>.Get(PropertyName);
        monitor = Ioc.Get<IOptionsMonitor<TSettings>>();
        value = getter(monitor.CurrentValue);
        SetProperties(settingsType, propertyName);
        disposable = monitor.OnChange(OnChange);
    }

    public override string PropertyName { get; }

    public override TValue? Default { get; set; }

    /// <summary>
    /// 实际值
    /// </summary>
    protected override TValue? ActualValue
    {
        get => GetActualValue();
        set
        {
            SetValue(value);
        }
    }

    /// <summary>
    /// 读取实际值，默认返回当前值
    /// </summary>
    protected virtual TValue? GetActualValue() => value;

    /// <summary>
    /// 将值写入设置模型类属性，默认原样赋值
    /// </summary>
    protected virtual void SetModelValue(TValue? value) => setter(monitor.CurrentValue, value);

    /// <summary>
    /// 写入设置模型类属性之前对值做的映射，默认原样返回
    /// </summary>
    protected virtual TValue? GetSetterValue(TValue? value) => value;

    void OnChange(TSettings settings)
    {
        if (!CanOnChange(settings, PropertyName))
            return;

        SetValue(getter(settings), false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void SetValue(TValue? value, bool save = true)
    {
        lock (GetSynchronizationRoot<TSettings>())
        {
            if (Equals(value, this.value))
                return; // 值相同无变化

            var oldValue = this.value;
            this.value = value;
            SetModelValue(GetSetterValue(value)); // 赋值模型类属性
            OnValueChanged(oldValue, value);
            if (save && AutoSave)
                Save();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Save() => ISettings.TrySave(typeof(TSettings), monitor, true);

    public override void RaiseValueChanged(bool notSave = false)
    {
        lock (GetSynchronizationRoot<TSettings>())
        {
            SetModelValue(GetSetterValue(value)); // 赋值模型类属性
            OnValueChanged(value, value);
            if (!notSave && AutoSave)
                Save();
        }
    }

    public override void Reset(bool save = true)
    {
        lock (GetSynchronizationRoot<TSettings>())
        {
            var oldValue = value;
            SetModelValue(value = Default); // 赋值模型类属性
            OnValueChanged(oldValue, value);
            if (save && AutoSave)
                Save();
        }
    }

    public override string ToString() => value?.ToString() ?? string.Empty;

    protected virtual void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                // 释放托管状态(托管对象)
                disposable?.Dispose();
            }

            // 释放未托管的资源(未托管的对象)并重写终结器
            // 将大型字段设置为 null
            disposable = null;
            disposedValue = true;
        }
    }

    public void Dispose()
    {
        // 不要更改此代码。请将清理代码放入“Dispose(bool disposing)”方法中
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
