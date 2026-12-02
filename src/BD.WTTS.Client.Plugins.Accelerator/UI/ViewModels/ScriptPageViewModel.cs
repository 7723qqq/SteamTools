using BD.WTTS.Client.Resources;
using BD.WTTS.UI.Views.Pages;
using System.Reactive;

namespace BD.WTTS.UI.ViewModels;

public partial class ScriptPageViewModel : TabItemViewModel
{
    DateTime _initializeTime;

    public ReactiveCommand<Unit, Unit>? EnableScriptAutoUpdateCommand { get; }

    public ScriptPageViewModel()
    {
        //AllEnableScriptCommand = ReactiveCommand.Create(AllEnableScript);
        AddNewScriptCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            AvaloniaFilePickerFileTypeFilter fileTypes = new AvaloniaFilePickerFileTypeFilter.Item[] {
                new("JavaScript Files") {
                    Patterns = new[] { "*.js", },
                    MimeTypes = new[] { MediaTypeNames.JS, },
                    //AppleUniformTypeIdentifiers = 
                },
                new("Text Files") {
                    Patterns = new[] { "*.txt", },
                    MimeTypes = new[] { MediaTypeNames.TXT, },
                    //AppleUniformTypeIdentifiers = 
                },
            };
            await FilePicker2.PickAsync(ProxyService.Current.AddNewScriptAsync, fileTypes);
        });

        //var scriptFilter = this.WhenAnyValue(x => x.SearchText).Select(ScriptFilter);

        EditScriptItemCommand = ReactiveCommand.Create<ScriptDTO>(EditScriptItem);

        RefreshScriptItemCommand = ReactiveCommand.Create<ScriptDTO>(RefreshScriptItem);

        ScriptStoreCommand = ReactiveCommand.Create(OpenScriptStoreWindow);

        DeleteScriptItemCommand = ReactiveCommand.Create<ScriptDTO>(DeleteScriptItemButton);

        DownloadScriptItemCommand = ReactiveCommand.Create<ScriptDTO>(DownloadScriptItem);

        RefreshALLScriptCommand = ReactiveCommand.Create(async () =>
        {
            if (_initializeTime > DateTime.Now.AddSeconds(-2))
            {
                Toast.Show(ToastIcon.Warning, Strings.Warning_DoNotOperateFrequently);
                return;
            }

            _initializeTime = DateTime.Now;

            await ProxyService.Current.RefreshScript();
            Toast.Show(ToastIcon.Success, Strings.RefreshOK);
        });

        ProxyService.Current.ProxyScripts
            .Connect()
            //.Filter(scriptFilter)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Sort(SortExpressionComparer<ScriptDTO>.Ascending(x => x.Order).ThenBy(x => x.Name))
            .Bind(out _ProxyScripts)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(IsProxyScriptsEmpty)))
            .AddTo(this);
    }

    public async void OpenScriptStoreWindow()
    {
        try
        {
            if (UserService.Current.IsAuthenticated == false)
            {
                Toast.Show(ToastIcon.Error, Strings.L10nAccel_146);
                UserService.Current.ShowWindow();
                return;
            }
            using var model = new ScriptStorePageViewModel();
            await IWindowManager.Instance.ShowTaskDialogAsync(model,
                           Strings.ScriptStore,
                           pageContent: new ScriptStorePage(),
                           isOkButton: false);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    public void DownloadScriptItem(ScriptDTO model)
    {
        ProxyService.Current.DownloadScript(model);
    }

    public void DeleteScriptItemButton(ScriptDTO script) => DeleteScriptItemAsync(script);

    public void DeleteNoFileScriptItemButton(ScriptDTO script) => DeleteNoFileScriptItemAsync(script);

    async Task DeleteScriptItemAsync(ScriptDTO script)
    {
        try
        {
            if (await MessageBox.ShowAsync(Strings.Script_DeleteItem, button: MessageBox.Button.OKCancel) != MessageBox.Result.OK)
                return;

            var item = await Ioc.Get<IScriptManager>().DeleteScriptAsync(script);
            if (item.IsSuccess)
            {
                if (ProxyService.Current.ProxyScripts != null)
                {
                    ProxyService.Current.ProxyScripts.Remove(script);
                }
            }
            Toast.Show(item.IsSuccess ? ToastIcon.Success : ToastIcon.Error, item.Message);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    async Task DeleteNoFileScriptItemAsync(ScriptDTO script)
    {
        try
        {
            if (await MessageBox.ShowAsync(Strings.Script_NoFileDeleteItem, button: MessageBox.Button.OKCancel) != MessageBox.Result.OK)
                return;

            var item = await IScriptManager.Instance.DeleteScriptAsync(script);
            if (item.IsSuccess)
            {
                if (ProxyService.Current.ProxyScripts != null)
                {
                    ProxyService.Current.ProxyScripts.Remove(script);
                }
            }
            Toast.Show(item.IsSuccess ? ToastIcon.Success : ToastIcon.Error, item.Message);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    public void EditScriptItem(ScriptDTO script)
    {
        var url = Path.Combine(Plugin.Instance.AppDataDirectory, script.FilePath);
        var fileInfo = new FileInfo(url);
        if (!fileInfo.Exists)
        {
            DeleteNoFileScriptItemButton(script);
            return;
        }

        IPlatformService.Instance.OpenFileByTextReader(url);
        EditScriptItemAsync(script, url);
    }

    async Task EditScriptItemAsync(ScriptDTO script, string url)
    {
        try
        {
            if (await MessageBox.ShowAsync(Strings.Script_EditTxt, button: MessageBox.Button.OKCancel) != MessageBox.Result.OK)
                return;

            var rsp = await Ioc.Get<IScriptManager>().AddScriptAsync(url, script, isCompile: script.IsCompile, order: script.Order, ignoreCache: true);
            if (rsp.IsSuccess && rsp.Content != null && ProxyService.Current.ProxyScripts.Items.Any())
            {
                ProxyService.Current.ProxyScripts.Replace(script, rsp.Content);
                Toast.Show(ToastIcon.Success, Strings.Success_.Format(Strings.Script_Edit));
            }
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    public async void RefreshScriptItem(ScriptDTO script)
    {
        try
        {
            if (script?.FilePath != null)
            {
                var item = await IScriptManager.Instance.AddScriptAsync(Path.Combine(Plugin.Instance.AppDataDirectory, script.FilePath), script, order: script.Order, isCompile: script.IsCompile, ignoreCache: true);
                if (item.IsSuccess)
                {
                    if (item.Content != null)
                    {
                        ProxyService.Current.ProxyScripts.Replace(script, item.Content);
                        Toast.Show(ToastIcon.Success, Strings.RefreshOK);
                    }
                    else
                    {
                        script.Disable = true;
                        Toast.Show(ToastIcon.Error, item.Message);
                    }
                }
                else
                {
                    DeleteNoFileScriptItemButton(script);
                }
            }
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }
}
