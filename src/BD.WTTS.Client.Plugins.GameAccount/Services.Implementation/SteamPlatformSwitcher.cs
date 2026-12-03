using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using BD.WTTS.UI.Views.Pages;

namespace BD.WTTS.Services.Implementation;

public sealed class SteamPlatformSwitcher : IPlatformSwitcher
{
    readonly ISteamService steamService;
    readonly ConditionalWeakTable<SteamUser, SteamAccount> trayAccounts = new();
    int switching;

    public SteamPlatformSwitcher(ISteamService steamService)
    {
        this.steamService = steamService;
    }

    internal void RegisterTrayAccounts(PlatformAccount platform)
    {
        var steam = SteamConnectService.Current;
        var accounts = Observable.Create<TrayAccountsSnapshot>(observer =>
        {
            TrayAccountsSnapshot? previous = null;
            int queued = 0, disposed = 0;

            void QueueSnapshot()
            {
                if (Interlocked.Exchange(ref queued, 1) != 0)
                    return;

                // Batch cache clears/reloads and related property notifications on the UI thread.
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref queued, 0);
                    if (Volatile.Read(ref disposed) != 0)
                        return;
                    var status = platform.IsLoading ? TrayAccountsStatus.Loading :
                        platform.UsersLoadException != null ? TrayAccountsStatus.Failed :
                        platform.HasLoadedUsers ? TrayAccountsStatus.Loaded : TrayAccountsStatus.Loading;
                    var currentId = GetConfirmedAccountId(steam);
                    TrayAccountItem[] rows = status == TrayAccountsStatus.Loaded
                        ? steam.SteamUsers.Items
                            .OrderByDescending(user => user.SteamId64 == currentId)
                            .ThenByDescending(user => user.MostRecent)
                            .ThenByDescending(user => user.LastLoginTime)
                            .ThenBy(user => user.SteamId64)
                            .Select(user => CreateTrayRow(user, currentId, platform.SwapToAccountCommand))
                            .ToArray()
                        : [];
                    var snapshot = new TrayAccountsSnapshot(status, rows);

                    if (previous is not { } last || last.Status != status || !last.Rows.SequenceEqual(rows))
                    {
                        previous = snapshot;
                        observer.OnNext(snapshot);
                    }
                });
            }

            var cacheSubscription = steam.SteamUsers.Connect()
                .AutoRefreshOnObservable(user => ObserveProperties(user).Where(change => change.PropertyName is
                    null or "" or nameof(SteamUser.Remark) or nameof(SteamUser.MostRecent) or
                    nameof(SteamUser.AvatarMedium) or nameof(SteamUser.AvatarIcon) or nameof(SteamUser.AvatarFull)))
                .Subscribe(_ => QueueSnapshot());
            var connectionSubscription = ObserveProperties(steam)
                .Where(change => change.PropertyName is nameof(SteamConnectService.CurrentSteamUser) or
                    nameof(SteamConnectService.IsConnectToSteam))
                .Subscribe(_ => QueueSnapshot());
            var loadSubscription = ObserveProperties(platform)
                .Where(static change => change.PropertyName == nameof(PlatformAccount.IsLoading))
                .Subscribe(_ => QueueSnapshot());
            QueueSnapshot();
            if (!platform.IsLoading && !platform.HasLoadedUsers && platform.UsersLoadException == null)
                platform.LoadUsers();

            return Disposable.Create(() =>
            {
                Volatile.Write(ref disposed, 1);
                cacheSubscription.Dispose();
                connectionSubscription.Dispose();
                loadSubscription.Dispose();
            });
        });

        IApplication.Instance.UpdateMenuItems(Plugin.Instance.UniqueEnglishName, new TrayMenuItem
        {
            Name = Strings.UserFastChange,
            NameResourceKey = nameof(Strings.UserFastChange),
            Command = ReactiveCommand.Create(() =>
            {
                IApplication.Instance.RestoreMainWindow();
                INavigationService.Instance.Navigate(typeof(GameAccountPage));
            }),
            Accounts = accounts,
            RefreshAccountsCommand = ReactiveCommand.Create(platform.LoadUsers),
        });
    }

    static IObservable<PropertyChangedEventArgs> ObserveProperties(INotifyPropertyChanged source) =>
        Observable.Create<PropertyChangedEventArgs>(observer =>
        {
            PropertyChangedEventHandler handler = (_, args) => observer.OnNext(args);
            source.PropertyChanged += handler;
            return Disposable.Create(() => source.PropertyChanged -= handler);
        });

    static long? GetConfirmedAccountId(SteamConnectService steam) =>
        steam.IsConnectToSteam ? steam.CurrentSteamUser?.SteamId64 : null;

    TrayAccountItem CreateTrayRow(SteamUser user, long? currentId, ICommand command)
    {
        var nickname = DisplayText(user.SteamNickName, user.AccountName) ?? DisplayText(user.PersonaName, user.AccountName);
        var remark = DisplayText(user.Remark, user.AccountName);
        var avatar = StaticAvatarUrl(user.AvatarMedium) ?? StaticAvatarUrl(user.AvatarIcon) ?? StaticAvatarUrl(user.AvatarFull);
        return new TrayAccountItem(remark ?? nickname ?? $"{Strings.SteamAccount} ({user.SteamId64})",
            remark is not null && !string.Equals(remark, nickname, StringComparison.Ordinal) ? nickname : null,
            avatar, user.SteamId64 == currentId, user.MostRecent, command,
            trayAccounts.GetValue(user, static value => new SteamAccount(value)));
    }

    static string? DisplayText(string? text, string? login) =>
        string.IsNullOrWhiteSpace(text) || string.Equals(text.Trim(), login?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null : text.Trim();

    static string? StaticAvatarUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
            ? uri.AbsoluteUri : null;

    public async ValueTask<bool> SwapToAccount(IAccount? account, PlatformAccount platform)
    {
        // 已有切换在进行时不能静默返回，否则用户点了「切换账号」却什么提示都没有
        if (Interlocked.CompareExchange(ref switching, 1, 0) != 0)
        {
            Toast.Show(ToastIcon.Warning, Strings.GameList_LoaingTips);
            return false;
        }

        try
        {
            return await SwapToAccountCore(account, platform);
        }
        finally
        {
            Volatile.Write(ref switching, 0);
        }
    }

    async ValueTask<bool> SwapToAccountCore(IAccount? account, PlatformAccount platform)
    {
        var steam = SteamConnectService.Current;
        var path = platform.ExePath;
        var target = account as SteamAccount;
        var fromTray = target is not null && trayAccounts.TryGetValue(target.SteamUser, out var rowAccount)
            && ReferenceEquals(target, rowAccount);

        bool CanSwitchTrayAccount()
        {
            if (target is null || target.SteamUser.SteamId64 == GetConfirmedAccountId(steam)
                || string.IsNullOrWhiteSpace(target.AccountName))
                return false;

            var cached = steam.SteamUsers.Lookup(target.SteamUser.SteamId64);
            return cached.HasValue && ReferenceEquals(cached.Value, target.SteamUser);
        }

        if (fromTray)
        {
            // 托盘行来自缓存的账号列表，切换前必须确认它仍然有效；原先静默返回 false，用户点了托盘账号却毫无反馈
            if (target!.SteamUser.SteamId64 == GetConfirmedAccountId(steam))
            {
                Toast.Show(ToastIcon.Info, Strings.Info_AlreadyTheCurrentAccount);
                return false;
            }

            if (!CanSwitchTrayAccount())
            {
                Toast.Show(ToastIcon.Error, Strings.Error_SteamGetUserInfo);
                return false;
            }
        }

        // 结束 Steam 进程失败时不能继续：运行中的 Steam 退出时会把旧的登录状态写回 loginusers.vdf，
        // 继续写 vdf / 启动 Steam 并返回 true 会让界面弹「已经切换到账号 X」而实际没切过去。
        // KillPlatformProcess 只在真正结束失败（Kill/WaitForExit 抛异常、IPC 失败）时返回 false，
        // Steam 本来没在运行时返回 true；与 Basic 侧既有的 if (!killResult) return false; 对齐。
        if (!await KillPlatformProcess(platform))
        {
            Toast.Show(ToastIcon.Error, Strings.Error_EndProcessFailed_.Format(platform.FullName));
            return false;
        }

        if (!string.Equals(path, platform.ExePath, StringComparison.Ordinal))
        {
            // 结束进程期间 Steam 路径被改动，继续切换会写到错误的 Steam 目录
            Toast.Show(ToastIcon.Error, Strings.Error_PathFailedUnableSwitchAccount_.Format(platform.FullName));
            return false;
        }

        if (fromTray && !CanSwitchTrayAccount())
        {
            Toast.Show(ToastIcon.Error, Strings.Error_SteamGetUserInfo);
            return false;
        }

        var users = fromTray
            ? steam.SteamUsers.Items.ToArray()
            : platform.Accounts?.Cast<SteamAccount>().Select(s => s.SteamUser).ToArray();
        if (users.Any_Nullable())
        {
            if (account is SteamAccount steamAccount && !string.IsNullOrEmpty(steamAccount?.AccountName))
            {
                await steamService.SetSteamCurrentUserAsync(steamAccount.AccountName);
                foreach (var user in users)
                {
                    if (user.AccountName == steamAccount.AccountName)
                    {
                        user.AutoLogin = true;
                        user.MostRecent = true;
                        user.WantsOfflineMode = steamAccount.WantsOfflineMode;
                        user.SkipOfflineModeWarning = steamAccount.SkipOfflineModeWarning;

                        if (steamAccount.PersonaState != PersonaState.Default)
                            ISteamService.Instance.SetPersonaState(steamAccount.SteamUser.SteamId32.ToString(),
                                steamAccount.PersonaState);
                    }
                    else
                    {
                        user.MostRecent = false;
                        user.AutoLogin = false;
                    }

                    var optional = SteamConnectService.Current.SteamUsers.Lookup(user.SteamId64);
                    if (optional.HasValue)
                    {
                        optional.Value.MostRecent = user.MostRecent;
                        optional.Value.AutoLogin = user.AutoLogin;
                    }
                }
            }
            else
            {
                await ClearCurrentLoginUser(platform);
                foreach (var user in users)
                {
                    user.MostRecent = false;
                    user.AutoLogin = false;
                }
            }

            steamService.UpdateLocalUserData(users);
        }
        else
        {
            // 没有可写的用户列表时不能启动 Steam 并报告切换成功，否则界面提示成功而 Steam 仍以原账号启动
            Toast.Show(ToastIcon.Error, Strings.Error_SteamGetUserInfo);
            return false;
        }

        RunPlatformProcess(platform, false);
        return true;
    }

    public async ValueTask<bool> ClearCurrentLoginUser(PlatformAccount platform)
    {
        await steamService.SetSteamCurrentUserAsync(string.Empty);
        return true;
    }

    public async ValueTask<bool> KillPlatformProcess(PlatformAccount platform)
    {
        var r = await steamService.TryKillSteamProcess();
        return r;
    }

    public bool RunPlatformProcess(PlatformAccount platform, bool isAdmin)
    {
        steamService.StartSteamWithParameter();
        return true;
    }

    public async ValueTask NewUserLogin(PlatformAccount platform)
    {
        // 与 SwapToAccount 共用并发保护，被占用时同样要给出提示
        if (Interlocked.CompareExchange(ref switching, 1, 0) != 0)
        {
            Toast.Show(ToastIcon.Warning, Strings.GameList_LoaingTips);
            return;
        }

        try
        {
            await ClearCurrentLoginUser(platform);
            await SwapToAccountCore(null, platform);
        }
        finally
        {
            Volatile.Write(ref switching, 0);
        }
    }

    public ValueTask<bool> CurrnetUserAdd(string name, PlatformAccount platform) => ValueTask.FromResult(false);

    public string GetCurrentAccountId(PlatformAccount platform) =>
        steamService.GetRememberUserList()?.FirstOrDefault(static user => user.MostRecent)?.SteamId64.ToString() ?? string.Empty;

    public Task<IEnumerable<IAccount>?> GetUsers(PlatformAccount platform, Action? refreshUsers = null)
    {
        SteamConnectService.Current.RefreshSteamUsers(requireReadSuccess: true);
        Task2.InBackground(async () =>
        {
            // Task2.InBackground 是 async void，读取用户信息失败时异常会直接终止进程
            try
            {
                await SteamConnectService.Current.RefreshSteamUsersInfo();
                refreshUsers?.Invoke();
            }
            catch (Exception ex)
            {
                ex.LogAndShowT(nameof(SteamPlatformSwitcher));
            }
        });

        var users = SteamConnectService.Current.SteamUsers.Items;
        return Task.FromResult<IEnumerable<IAccount>?>(users.Select(static user => new SteamAccount(user)));
    }

    public bool SetPlatformPath(PlatformAccount platform)
    {
        return false;
    }

    /// <summary>
    /// 删除账号的确认判定。
    /// </summary>
    /// <remarks>
    /// 删除账号不可逆，只有用户在唯一的一次确认里点了「确定」才允许执行：
    /// 「取消」不删除任何东西，确认期间 Steam 路径被改动也不删除，两种情况都不会弹删除成功提示。
    /// </remarks>
    internal static bool ShouldDeleteAccount(MessageBox.Result confirmResult, string? pathBeforeConfirm, string? pathAfterConfirm) =>
        confirmResult == MessageBox.Result.OK &&
        string.Equals(pathBeforeConfirm, pathAfterConfirm, StringComparison.Ordinal);

    public async Task<bool> DeleteAccountInfo(IAccount account, PlatformAccount platform)
    {
        if (account is not SteamAccount steamAccount)
            return false;

        var path = platform.ExePath;
        // 与 Basic 平台一致只确认一次：原先的第二个确认框（是否同时删除本地 Steam 缓存数据）点「取消」
        // 仍然会删除账号，这里把「是否同时删除缓存数据」降级为同一个对话框里的复选框（默认不勾选，
        // 与原先第二个确认框默认取消一致），取消仍然等于什么都不删除。
        // 复选框文案仍然复用现有资源 Strings.UserChange_DeleteUserDataTip，M40 的行为一字不变；
        // 该文案点名了会被删除的内容（游戏配置文件与创意工坊文件），但没有明说删除不可恢复，
        // FIX43 补一条正式资源串，以独立警告行接进同一个对话框（放在确认正文之前，复选框 Content 不变）。
        var deleteUserData = new CheckBox
        {
            Content = Strings.UserChange_DeleteUserDataTip,
            IsChecked = false,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var content = new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = Strings.UserChange_DeleteUserDataIrreversible,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8),
                },
                new TextBlock
                {
                    Text = Strings.UserChange_DeleteUserTip,
                    TextWrapping = TextWrapping.Wrap,
                },
                deleteUserData,
            },
        };
        var confirmed = await IWindowManager.Instance.ShowTaskDialogAsync(
            new MessageBoxWindowViewModel(),
            AssemblyInfo.Trademark,
            pageContent: content,
            isDialog: false,
            isCancelButton: true);

        // 勾选状态在确认判定之前读出，但只有确认通过才会被使用
        var isDeleteUserData = deleteUserData.IsChecked == true;
        var result = confirmed ? MessageBox.Result.OK : MessageBox.Result.Cancel;
        if (!ShouldDeleteAccount(result, path, platform.ExePath))
            return false;

        // 默认只移除 loginusers.vdf 里的账号记录；勾选时连同 userdata/<id32>（游戏配置与创意工坊文件）一起删除
        steamService.DeleteLocalUserData(steamAccount.SteamUser, isDeleteUserData);

        platform.Accounts?.Remove(account);
        var id = steamAccount.SteamUser.SteamId64;
        if (steamService.GetRememberUserList()?.Any(user => user.SteamId64 == id) != true
            && string.Equals(path, platform.ExePath, StringComparison.Ordinal))
            SteamConnectService.Current.SteamUsers.RemoveKey(id);
        return true;
    }
}