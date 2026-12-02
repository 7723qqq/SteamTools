// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

internal sealed class ViewModelManager : ReactiveObject, IViewModelManager
{
    bool disposedValue;
    ConcurrentDictionary<Type, byte[]> viewModelDataCaches = new();
    ConcurrentDictionary<Type, ViewModelBase> viewModelCaches = new();

    /// <summary>
    /// 获取为当前主窗口提供的数据
    /// </summary>
    public WindowViewModel? MainWindow { get; private set; }

    public void InitViewModels(IEnumerable<TabItemViewModel> tabItems, ImmutableArray<TabItemViewModel> footerTabItems)
    {
        MainWindow = new MainWindowViewModel(tabItems, footerTabItems);
    }

    public T Get<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>() where T : ViewModelBase
    {
        var vmType = typeof(T);
        return (T)viewModelCaches.GetOrAdd(vmType, _ =>
        {
            T vmValue2;
            if (viewModelDataCaches.TryRemove(vmType, out var value))
            {
                var viewModel = Serializable.DMP2<T>(value);
                vmValue2 = viewModel.ThrowIsNull();
            }
            else
            {
                vmValue2 = Activator.CreateInstance<T>();
            }
            return vmValue2;
        });
    }

    public ViewModelBase Get([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type vmType)
    {
        if (viewModelCaches.TryGetValue(vmType, out var cached))
            return cached;

        ViewModelBase created;
        if (viewModelDataCaches.TryRemove(vmType, out var value))
        {
            var viewModel = (ViewModelBase?)Serializable.DMP2(vmType, value);
            created = viewModel.ThrowIsNull();
        }
        else
        {
            created = (ViewModelBase)Activator.CreateInstance(vmType)!;
        }

        if (viewModelCaches.TryAdd(vmType, created))
            return created;

        created.Dispose();
        return viewModelCaches[vmType];
    }

    public void Dispose(ViewModelBase viewModel)
    {
        var vmType = viewModel.GetType();
        var value = Serializable.SMP2(vmType, viewModel);
        viewModelDataCaches[vmType] = value;
        viewModelCaches.TryRemove(vmType, out var _);
        viewModel.Dispose();
    }

    void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                // 释放托管状态(托管对象)
                viewModelDataCaches.Clear();
                viewModelCaches.Clear();
            }

            // 释放未托管的资源(未托管的对象)并重写终结器
            // 将大型字段设置为 null
            viewModelDataCaches = null!;
            viewModelCaches = null!;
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