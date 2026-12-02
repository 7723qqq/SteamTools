using BD.Avalonia8.Image2;
using BD.WTTS.Helpers;
using BD.WTTS.Serialization;
using BD.WTTS.UI.Views.Pages;
using System.Threading;

namespace BD.WTTS.Models;

public partial class AuthenticatorItemModel : ReactiveObject, IDisposable
{
    public IAuthenticatorDTO AuthData { get; set; }

    Timer? _progressTimer;
    string? hotpCode;
    readonly IDisposable selectionSubscription;
    readonly WinAuth.SteamAuthenticator? liveSteamAuthenticator;
    readonly ushort liveAuthenticatorId;
    bool isVisible;
    bool disposed;

    public void SetIsVisible(bool visible)
    {
        isVisible = visible;
        if (visible && IsSelected && !disposed)
            EnableShowCode();
        else
            DisableShowCode();
    }

    public void Tapped()
    {
        IsSelected = !IsSelected;
    }

    public async Task CopyCode()
    {
        // 复用显示会话内已算出的验证码：HOTP 每读一次 CurrentCode 都会推进计数器，
        // 复制时再读一次既会把计数器多推一次，剪贴板里也不是用户看到的那个验证码。
        var code = ReadDisplayCode();
        if (code != null)
        {
            await Clipboard2.SetTextAsync(code);
            Toast.Show(ToastIcon.Success, Strings.LocalAuth_CopyAuthTip + AuthName);
        }
    }

    /// <summary>
    /// 读取用于显示与复制的验证码。
    /// </summary>
    /// <remarks>
    /// HOTP 的 <c>CurrentCode</c> 每次读取都会推进计数器，而界面每秒刷新一次；不缓存的话仅仅把卡片
    /// 显示出来就会把计数器推离服务端，所以一次显示会话内只计算一次。
    /// </remarks>
    internal string? ReadDisplayCode()
    {
        var value = AuthData.Value;
        if (value == null) return null;
        return value is WinAuth.HOTPAuthenticator ? hotpCode ??= value.CurrentCode : value.CurrentCode;
    }

    public AuthenticatorItemModel(IAuthenticatorDTO authenticatorDto)
    {
        AuthData = authenticatorDto;
        AuthName = AuthData.Name;
        if (authenticatorDto.Value is WinAuth.SteamAuthenticator authenticator)
        {
            liveSteamAuthenticator = authenticator;
            liveAuthenticatorId = authenticatorDto.Id;
            AuthenticatorSavedSteamAccounts.TrackLiveAuthenticator(liveAuthenticatorId, authenticator);
        }

        selectionSubscription = this.ObserveValue(nameof(IsSelected), static x => x.IsSelected)
            .Subscribe(x =>
        {
            if (x && isVisible && !disposed)
            {
                EnableShowCode();
            }
            else
            {
                DisableShowCode();
            }
        });
    }

    void ShowCode(object? sender)
    {
        try
        {
            var period = AuthData.Value.Period;
            var remaining = period - (int)((AuthData.Value.ServerTime % (period * 1000L)) / 1000L);
            var code = ReadDisplayCode();
            MainThread2.BeginInvokeOnMainThread(() =>
            {
                if (!disposed && isVisible && IsSelected)
                {
                    Value = remaining;
                    Code = code;
                }
            });
        }
        catch (Exception ex)
        {
            MainThread2.BeginInvokeOnMainThread(DisableShowCode);
            Toast.Show(ToastIcon.Error, Strings.Error_AuthSynchronizationFailed_.Format(ex.Message));
            Log.Error(nameof(AuthenticatorItemModel), ex, nameof(ShowCode));
        }
    }

    void EnableShowCode()
    {
        if (AuthData.Value == null || disposed || !isVisible) return;
        IsShowCode = true;
        hotpCode = null;

        _progressTimer ??= new Timer(ShowCode, AuthData.Id, 0, 1000);
    }

    void DisableShowCode()
    {
        _progressTimer?.Dispose();
        _progressTimer = null;
        hotpCode = null;
        Code = DefaultCode;
        IsShowCode = false;
    }

    public async void EditAuthNameAsync()
    {
        string? newName = null;

        var textViewmodel = new TextBoxWindowViewModel
        {
            InputType = TextBoxWindowViewModel.TextBoxInputType.TextBox,
            Value = AuthName
        };
        if (await IWindowManager.Instance.ShowTaskDialogAsync(textViewmodel, Strings.Title_PleaseEnterNewAuthName, isDialog: false,
                isCancelButton: true))
        {
            newName = textViewmodel.Value;
        }

        if (string.IsNullOrEmpty(newName)) return;

        //if (AuthData.ServerId != null)
        //{
        //    if (string.IsNullOrEmpty(_currentAnswer))
        //    {
        //        _currentAnswer = await AuthenticatorService.VerifyIndependentPassword();
        //        if (string.IsNullOrEmpty(_currentAnswer)) return;
        //    }

        //    var response = await IMicroServiceClient.Instance.AuthenticatorClient.SyncAuthenticatorsToCloud(new()
        //    {
        //        Difference = new[]
        //        {
        //            new UserAuthenticatorPushItem()
        //            {
        //                Id = AuthData.ServerId,
        //                Name = newName,
        //                Order = SelectedAuth.AuthData.Index,
        //            },
        //        },
        //        Answer = _currentAnswer,
        //    });
        //    response.Content.ThrowIsNull();
        //    if (response.IsSuccess && response.Content.Result)
        //        Toast.Show(ToastIcon.Success, Strings.Success_UpdateCloudData);
        //    else
        //        Toast.Show(ToastIcon.Warning, Strings.Error_UpdateCloudData);
        //}

        try
        {
            if (disposed || !await AuthenticatorHelper.SaveEditAuthNameAsync(AuthData, newName)) return;
            AuthName = newName;
            Toast.Show(ToastIcon.Success, Strings.Success_LocalAuthUpdateSuccessful);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(AuthenticatorItemModel), ex, "Could not save token name.");
            Toast.Show(ToastIcon.Error, Strings.Auth_VaultChangeFailed);
        }
    }

    public async void ShowSteamTradeWindow()
    {
        if (AuthData.Platform != AuthenticatorPlatform.Steam)
        {
            return;
        }
        var authData = AuthData;

        using var viewModel = new SteamTradePageViewModel(ref authData);
        await IWindowManager.Instance.ShowTaskDialogAsync(viewModel,
            Strings.ConfirmTransaction, pageContent: new SteamTradePage(), isOkButton: false, disableScroll: true, wide: true);
        AuthData = authData;
    }

    public async Task ShowSteamQrLoginWindow()
    {
        if (disposed || !IsSteamAuthenticator)
            return;
        if (AuthData.Value is not WinAuth.SteamAuthenticator authenticator || !SteamQrLoginSession.CanUse(authenticator))
        {
            using var notice = new MessageBoxWindowViewModel { Content = SteamQrLoginSession.LoginRequiredMessage };
            await IWindowManager.Instance.ShowTaskDialogAsync(notice, Strings.L10nAuthIdle_Text072);
            return;
        }

        using var viewModel = new SteamQrLoginPageViewModel(this);
        await IWindowManager.Instance.ShowTaskDialogAsync(viewModel, Strings.L10nAuthIdle_Text072,
            pageContent: new SteamQrLoginPage(), isOkButton: false);
    }

    public async Task ShowDetailData()
    {
        if (AuthData.Platform == AuthenticatorPlatform.Steam)
            await IWindowManager.Instance.ShowTaskDialogAsync(new SteamDetailPageViewModel(AuthData),
                Strings.LocalAuth_ShowAuthInfo,
                pageContent: new SteamDetailPage(), isOkButton: false);
        else
        {
            var temp = AuthData.Value?.SecretKey
                .ThrowIsNull().ToHexString();
            await IWindowManager.Instance.ShowTaskDialogAsync(
                new TextBoxWindowViewModel()
                {
                    InputType = TextBoxWindowViewModel.TextBoxInputType.ReadOnlyText,
                    Value = temp,
                }, Strings.ModelContent_SecretKey_.Format(AuthName), isOkButton: true);
        }
    }

    public async void ShowQrCode()
    {
        try
        {
            var dto = AuthData.ToExport();
            var bytes = AuthenticatorPayloadSerializer.WriteQrExport(dto);

            var bytes_compress_br = bytes.CompressByteArrayByBrotli();

            var (result, stream, e) = QRCodeHelper.Create(bytes_compress_br);

            switch (result)
            {
                case QRCodeHelper.QRCodeCreateResult.Success:
                    using (stream)
                    {
                        await IWindowManager.Instance.ShowTaskDialogAsync(new MessageBoxWindowViewModel()
                        {
                            Content = new Image2 { Source = stream!, Width = 400 }
                        }, Strings.DisplayQRCode, isOkButton: false);
                    }
                    break;
                case QRCodeHelper.QRCodeCreateResult.DataTooLong:
                    stream?.Dispose();
                    Toast.Show(ToastIcon.Error, Strings.AuthLocal_ExportToQRCodeTooLongErrorTip);
                    break;
                case QRCodeHelper.QRCodeCreateResult.Exception:
                    stream?.Dispose();
                    Toast.Show(ToastIcon.Error, e!.Message);
                    Log.Error(nameof(AuthenticatorHomePageViewModel), e, nameof(ShowQrCode));
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(nameof(AuthenticatorItemModel), ex, nameof(ShowQrCode));
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (liveSteamAuthenticator != null)
            AuthenticatorSavedSteamAccounts.UntrackLiveAuthenticator(liveAuthenticatorId, liveSteamAuthenticator);
        selectionSubscription.Dispose();
        DisableShowCode();
    }
}