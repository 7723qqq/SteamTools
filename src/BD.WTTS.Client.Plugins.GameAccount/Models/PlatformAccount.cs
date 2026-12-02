using Avalonia.Platform;
using BD.WTTS.Properties;
using FluentAvalonia.Interop;
using SkiaSharp;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.Models;

public sealed partial class PlatformAccount
{
    readonly IPlatformSwitcher platformSwitcher;

    public PlatformAccount(ThirdpartyPlatform platform)
    {
        Accounts = new ObservableCollection<IAccount>();
        var platformSwitchers = Ioc.Get<IEnumerable<IPlatformSwitcher>>();

        FullName = platform.ToString();
        Platform = platform;
        platformSwitcher = Platform switch
        {
            ThirdpartyPlatform.Steam => platformSwitchers.OfType<SteamPlatformSwitcher>().First(),
            _ => platformSwitchers.OfType<BasicPlatformSwitcher>().First(),
        };

        var swapCommand = ReactiveCommand.CreateFromTask<IAccount>(async acc =>
        {
            if (await platformSwitcher.SwapToAccount(acc, this))
                Toast.Show(ToastIcon.Success, AppResources.Success_SwitchAccount__.Format(FullName, acc.DisplayName));
        });
        swapCommand.ThrownExceptions.Subscribe(ex => ex.LogAndShowT(nameof(PlatformAccount)));
        SwapToAccountCommand = swapCommand;

        OpenUrlToBrowserCommand = ReactiveCommand.Create<IAccount>(acc =>
        {
            //Browser2.Open(acc);
        });

        var deleteCommand = ReactiveCommand.Create<IAccount>(async acc =>
        {
            if (await platformSwitcher.DeleteAccountInfo(acc, this))
                Toast.Show(ToastIcon.Success, Strings.Success_DeletePlatformAccount__.Format(FullName, acc.DisplayName));
        });
        deleteCommand.ThrownExceptions.Subscribe(ex => ex.LogAndShowT(nameof(PlatformAccount)));
        DeleteAccountCommand = deleteCommand;

        var setAvatarCommand = ReactiveCommand.Create<IAccount>(async acc =>
        {
            await FilePicker2.PickAsync((path) =>
            {
                // 账号名不安全或缓存目录尚未创建时不能写入，否则会把头像写到缓存目录之外或直接抛异常
                if (string.IsNullOrEmpty(path) ||
                    !AccountNameHelper.TryGetAccountCachePath(PlatformLoginCache, acc.AccountName, out var cachePath))
                    return;

                Directory.CreateDirectory(cachePath);
                var imagePath = Path.Combine(cachePath, "avatar.png");
                File.Copy(path, imagePath, true);
                acc.ImagePath = "";
                acc.ImagePath = imagePath;
            }, IFilePickerFileType.Images());
        });
        setAvatarCommand.ThrownExceptions.Subscribe(ex => ex.LogAndShowT(nameof(PlatformAccount)));
        SetAccountAvatarCommand = setAvatarCommand;

        var editRemarkCommand = ReactiveCommand.Create<IAccount>(async acc =>
        {
            var text = await TextBoxWindowViewModel.ShowDialogAsync(new()
            {
                Value = acc.AliasName,
                Title = AppResources.UserChange_EditRemark,
            });
            //可将名字设置为空字符串重置
            if (text == null)
                return;
            acc.AliasName = text;
            platformSwitcher.ChangeUserRemark(acc);
        });
        editRemarkCommand.ThrownExceptions.Subscribe(ex => ex.LogAndShowT(nameof(PlatformAccount)));
        EditRemarkCommand = editRemarkCommand;

        CopyCommand = ReactiveCommand.Create<string>(async text => await Clipboard2.SetTextAsync(text));

        OpenLinkCommand = ReactiveCommand.Create<string>(async url => await Browser2.OpenAsync(url));

        if (!Directory.Exists(PlatformLoginCache))
            Directory.CreateDirectory(PlatformLoginCache);

        CreateShortcutCommand = ReactiveCommand.Create<IAccount>(acc => CreateShortcut(acc));

        if (platformSwitcher is SteamPlatformSwitcher steamSwitcher)
            steamSwitcher.RegisterTrayAccounts(this);
    }

    int loadingUsers;

    public void LoadUsers()
    {
        if (Interlocked.Exchange(ref loadingUsers, 1) != 0)
            return;

        Task2.InBackground(async () =>
        {
            await MainThread2.InvokeOnMainThreadAsync(() =>
            {
                HasLoadedUsers = false;
                UsersLoadException = null;
                IsLoading = true;
            });
            var loadedSteamPath = IsSteamPlatform ? ExePath : null;
            try
            {
                var users = await platformSwitcher.GetUsers(this, () =>
                {
                    MainThread2.BeginInvokeOnMainThread(() =>
                    {
                        if (Accounts.Any_Nullable())
                            foreach (var user in Accounts)
                            {
                                if (user is SteamAccount su)
                                {
                                    su.RaisePropertyChanged(nameof(su.ImagePath));
                                    su.RaisePropertyChanged(nameof(su.AvatarFramePath));
                                }
                            }
                    });
                });

                if (!IsSteamPlatform || string.Equals(loadedSteamPath, ExePath, StringComparison.Ordinal))
                {
                    var ordered = users.Any_Nullable()
                        ? new ObservableCollection<IAccount>(users.OrderByDescending(x => x.LastLoginTime))
                        : new ObservableCollection<IAccount>();
                    await MainThread2.InvokeOnMainThreadAsync(() =>
                    {
                        Accounts = ordered;
                        HasLoadedUsers = true;
                    });
                }
            }
            catch (Exception ex)
            {
                await MainThread2.InvokeOnMainThreadAsync(() => UsersLoadException = ex);
                ex.LogAndShowT(nameof(PlatformAccount));
            }
            finally
            {
                await MainThread2.InvokeOnMainThreadAsync(() => IsLoading = false);
                Volatile.Write(ref loadingUsers, 0);
                if (IsSteamPlatform && !string.Equals(loadedSteamPath, ExePath, StringComparison.Ordinal))
                    LoadUsers();
            }
        });
    }

    public async ValueTask<bool> CurrnetUserAdd(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            await platformSwitcher.NewUserLogin(this);
            return true;
        }
        return await platformSwitcher.CurrnetUserAdd(name, this);
    }

    public async void CreateShortcut(IAccount acc)
    {
#if WINDOWS
    try
    {
        var gear = new[] { 512, 256, 128, 96, 64, 48, 32, 24, 16 };
        using var avatarImgBitmap = await Decode(acc.AvatarMedium);
        var iconSize = GetImgResolutionPower(Math.Min(avatarImgBitmap.Width, avatarImgBitmap.Height), gear);
        using var loginOverlayBitmap = SKBitmap.Decode(IApplication.Login_512);
        using var fBitmap = DrawIcon(avatarImgBitmap, loginOverlayBitmap, iconSize.Max());
        SKBitmap[]? extraBitmaps = iconSize.Where(x => x != iconSize.Max())
            .Select(x => fBitmap.Resize(new SKSizeI { Height = x, Width = x }, SKSamplingOptions.Default))
            .ToArray();
        SKBitmap[] bitmaps = new[] { fBitmap }.Concat(extraBitmaps).ToArray();
        try
        {
            var safeAccName = IOPath.CleanPathIlegalCharacter(acc.AccountName ?? acc.AccountId) ?? "default";
            var localCachePath = Path.Combine(PlatformLoginCache, safeAccName, "Icon");
            IOPath.DirTryDelete(localCachePath);
            Directory.CreateDirectory(localCachePath);

            var savePath = Path.Combine(localCachePath, $"{Guid.NewGuid()}.ico");
            using (var fs = new FileStream(savePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                IcoEncoder.Encode(fs, bitmaps);
                fs.Flush();
            }
            var safeShortcutName = IOPath.CleanPathIlegalCharacter(acc.DisplayName ?? acc.AccountName ?? acc.AccountId ?? "Account");
            var deskTopPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                $"{safeShortcutName}.lnk");

            var processPath = Environment.ProcessPath;
            processPath.ThrowIsNull();
            if (!DesktopBridge.IsRunningAsUwp)
            {
                platformSwitcher.CreateSystemProtocol(processPath);
            }
            var args = $"-clt steam -account {acc.AccountName}";
            await platformSwitcher.CreateLoginShortcut(
                deskTopPath,
                $"{Constants.CUSTOM_URL_SCHEME}args/{HttpUtility.UrlEncode(args)}",
                null,
                null,
                null,
                savePath,
                null);
            Toast.Show(ToastIcon.Success, Strings.CreateShortcutInfo);
        }
        finally
        {
            foreach (var b in extraBitmaps)
                b.Dispose();
        }
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(PlatformAccount));
        }
#endif
    }

    async Task<SKBitmap> Decode(string? avatarImgPath)
    {
        SKBitmap? bitmap = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(avatarImgPath))
            {
                if (avatarImgPath.StartsWith("https"))
                {
                    using var client = new HttpClient();
                    using var rspimg = await client.GetStreamAsync(avatarImgPath);
                    bitmap = SKBitmap.Decode(rspimg);
                }
                else
                {
                    bitmap = SKBitmap.Decode(avatarImgPath);
                }
            }
        }
        catch (Exception)
        {
        }

        if (bitmap != null && Math.Min(bitmap.Width, bitmap.Height) >= 16)
            return bitmap;

        bitmap?.Dispose();
        using var stream = AssetLoader.Open(new Uri("avares://BD.WTTS.Client.Avalonia/UI/Assets/avatar.jpg"));
        return SKBitmap.Decode(stream) ?? throw new InvalidOperationException("Failed to decode the default avatar.");
    }

    SKBitmap DrawIcon(SKBitmap originalBitmap, SKBitmap loginIcon, int iconSize)
    {
        using var resizedLoginIcon = loginIcon.Resize(new SKSizeI(iconSize / 3, iconSize / 3), SKSamplingOptions.Default);
        SKBitmap avatarImgBitmap = new(iconSize, iconSize);

        using SKCanvas canvas = new(avatarImgBitmap);
        using SKPaint paint = new();
        using var resizedOriginal = originalBitmap.Resize(new SKSizeI(iconSize, iconSize), SKSamplingOptions.Default);
        using var originalImage = SKImage.FromBitmap(resizedOriginal);
        canvas.DrawImage(originalImage, new SKRect(0, 0, iconSize, iconSize), SKSamplingOptions.Default, paint);

        using var loginImage = SKImage.FromBitmap(resizedLoginIcon);
        canvas.DrawImage(loginImage, new SKRect(0, 0, resizedLoginIcon.Width, resizedLoginIcon.Height), SKSamplingOptions.Default);
        return avatarImgBitmap;
    }

    IEnumerable<int> GetImgResolutionPower(int size, int[] rp)
    {
        foreach (var item in rp)
        {
            if (item <= size) yield return item;
        }
    }
}
