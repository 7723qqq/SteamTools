using AppResources = BD.WTTS.Client.Resources.Strings;
using SJsonSerializer = System.Text.Json.JsonSerializer;

using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.Serialization;
using BD.WTTS.UI.Views.Pages;
using WinAuth;
using AngleSharp.Text;
using Avalonia.Controls;
using SteamKit2.Authentication;
using BD.WTTS.UI.Views.Controls;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class AuthenticatorHomePageViewModel
{
    const int MAX_SYNC_VALUE = 100;

    string? _currentAnswer;

    string? _currentPassword;

    readonly System.Threading.SemaphoreSlim reorderLock = new(1, 1);
    AccountPlatformAuthenticator[]? loadedSources;

    //DateTime _initializeTime;
    readonly Dictionary<string, string[]> dictPinYinArray = new();

    Func<AuthenticatorItemModel, bool> PredicateName(string? serachText)
    {
        return s =>
        {
            if (s == null)
                return false;
            if (string.IsNullOrEmpty(serachText))
                return true;
            if (s.AuthName.Contains(serachText, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            var pinyinArray = Pinyin.GetPinyin(s.AuthName, dictPinYinArray);
            if (Pinyin.SearchCompare(serachText, s.AuthName, pinyinArray))
            {
                return true;
            }

            return false;
        };
    }

    public AuthenticatorHomePageViewModel()
    {
        AuthSource = new(t => t.AuthData.Id);

        //this.WhenAnyValue(v => v.Auths)
        //    .Subscribe(items => items?
        //        .ToObservableChangeSet()
        //        .AutoRefresh(x => x.IsSelected)
        //        .WhenPropertyChanged(x => x.IsSelected, false)
        //        .Subscribe(s =>
        //        {
        //            if (s.Value)
        //                SelectedAuth = s.Sender;
        //            else
        //                SelectedAuth = null;
        //        }));

        var textFilter = this.ObserveValue(nameof(SearchText), static x => x.SearchText).Select(PredicateName);

        AuthSource
            .Connect()
            .DisposeMany()
            .Filter(textFilter)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SortAndBind(out _Auths, SortExpressionComparer<AuthenticatorItemModel>.Ascending(x => x.AuthData.Index).ThenBy(x => x.AuthName).ThenBy(x => x.AuthData.Id))
            .Subscribe(_ => this.RaisePropertyChanged(nameof(NoResultText)))
            .AddTo(this);

        // 搜索词变化会重新过滤，但过滤结果可能与之前相同，此时管道不一定产生变化，空态文案仍要刷新
        this.ObserveValue(nameof(SearchText), static x => x.SearchText)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(NoResultText)))
            .AddTo(this);
    }

    /// <summary>
    /// 搜索无结果时的空态文案。
    /// </summary>
    /// <remarks>
    /// 文案来自资源 <c>Strings.LocalAuth_NoSearchResult</c>（zh / en / zh-Hant 三份 resx 都有条目），
    /// 不再硬编码中文。
    /// </remarks>
    internal static string NoSearchResultText => Strings.LocalAuth_NoSearchResult;

    /// <summary>
    /// 空态文案。
    /// </summary>
    /// <remarks>
    /// <see cref="Auths"/> 是搜索过滤后的集合，原先无论保险库为空还是搜索无匹配都显示「没有令牌」。
    /// 只有在 <see cref="Auths"/> 为空时才会被读取，所以只需按有没有搜索词区分。
    /// </remarks>
    public string NoResultText => string.IsNullOrEmpty(SearchText) ? Strings.LocalAuth_NoAuthTip : NoSearchResultText;

    /// <summary>
    /// Every stored token, including the ones the search filter currently hides.
    /// </summary>
    /// <remarks>
    /// <see cref="Auths"/> only contains the rows matching <see cref="SearchText"/>. Cloud synchronization
    /// must never work from it: a hidden local row would look absent, so its cloud copy would be inserted
    /// again as a duplicate and the hidden tokens would never be uploaded.
    /// </remarks>
    internal AuthenticatorItemModel[] AllAuthenticators => AuthSource.Items.ToArray();

    static bool SourcesEqual(AccountPlatformAuthenticator[] left, AccountPlatformAuthenticator[] right)
    {
        if (left.Length != right.Length) return false;
        var byId = left.ToDictionary(x => x.Id);
        return right.All(x => byId.TryGetValue(x.Id, out var old) &&
            old.Index == x.Index && old.IsNotLocal == x.IsNotLocal &&
            old.IsNeedSecondaryPassword == x.IsNeedSecondaryPassword && old.Created == x.Created &&
            old.LastUpdate == x.LastUpdate && old.ServerId == x.ServerId &&
            ((old.Name == null && x.Name == null) || (old.Name != null && x.Name != null && old.Name.SequenceEqual(x.Name))) &&
            ((old.Value == null && x.Value == null) || (old.Value != null && x.Value != null && old.Value.SequenceEqual(x.Value))));
    }

    void UpdateTrayMenu()
    {
        var trayMenus = AuthSource.Items.Select(item =>
        {
            var id = item.AuthData.Id;
            return new TrayMenuItem
            {
                Name = item.AuthName,
                Command = ReactiveCommand.Create(async () =>
                {
                    if (!IsVerificationPass)
                    {
                        INotificationService.Instance.Notify(VaultLockedMessage, NotificationType.Message);
                        return;
                    }
                    var current = AuthSource.Lookup(id);
                    if (!current.HasValue) return;
                    await current.Value.CopyCode();
                    INotificationService.Instance.Notify(Strings.LocalAuth_CopyAuthTip + current.Value.AuthName, NotificationType.Message);
                })
            };
        }).ToList();
        IApplication.Instance.UpdateMenuItems(Plugin.Instance.UniqueEnglishName, new TrayMenuItem
        {
            Name = Plugin.Instance.Name,
            Items = trayMenus,
        });
    }

    public async Task EncryptHelp()
    {
        var messageViewmodel = new MessageBoxWindowViewModel
        {
            Content = $"""
                {Strings.Auth_VaultPasswordGuidance}

                {Strings.Auth_VaultLocalRecoveryTip}

                {Strings.Auth_VaultHelloHelp}
            """
        };
        await IWindowManager.Instance.ShowTaskDialogAsync(messageViewmodel, AppResources.Title_AuthEncryption);
    }

    public async Task ReLockAuthenticator()
    {
        if (!HasPasswordEncrypt && !WindowsHelloEnabled)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Warning_NotAuthProvided);
            return;
        }

        await reorderLock.WaitAsync();
        try
        {
            if (!Disposed) ClearVaultSession();
        }
        finally { reorderLock.Release(); }
    }

    public async Task SyncAuthenticators()
    {
        await reorderLock.WaitAsync();
        try
        {
            if (Disposed) return;
            if (!IsVerificationPass) return;
            var response = await IMicroServiceClient.Instance.AuthenticatorClient.GetAuthenticators();
            if (response.Code != ApiRspCode.OK)
            {
                switch (response.Code)
                {
                    case ApiRspCode.Unauthorized:
                        Toast.Show(ToastIcon.Error, AppResources.Error_PleaseLoginWattToolKit);
                        break;
                }

                return;
            }

            #region 安全问题

            if (string.IsNullOrEmpty(_currentAnswer))
            {
                var answer = await AuthenticatorHelper.VerifyIndependentPassword();
                if (!string.IsNullOrEmpty(answer)) _currentAnswer = answer;
                else return;
            }

            #endregion

            response.Content.ThrowIsNull();
            var cloudAuths = response.Content.Select(AuthenticatorHelper.ConvertToAuthenticatorDto).ToList();
            // Snapshot every stored token; the search filter must not decide what gets synchronized.
            var localAuths = AllAuthenticators;

            if (cloudAuths.Count >= localAuths.Length)
            {
                int changes = 0;
                int additions = 0;
                var authsToSave = new List<IAuthenticatorDTO>();
                foreach (var cloudAuth in cloudAuths)
                {
                    var localAuth = localAuths.FirstOrDefault(i => i.AuthData.ServerId == cloudAuth.ServerId)?.AuthData;
                    if (localAuth != null)
                    {
                        bool isChanged = false;
                        if (localAuth.Name != cloudAuth.Name)
                        {
                            localAuth.Name = cloudAuth.Name;
                            isChanged = true;
                        }

                        if (localAuth.Index != cloudAuth.Index)
                        {
                            localAuth.Index = cloudAuth.Index;
                            isChanged = true;
                        }

                        if (isChanged)
                        {
                            localAuth.LastUpdate = DateTimeOffset.Now;
                            authsToSave.Add(localAuth);
                            changes++;
                        }

                        continue;
                    }

                    additions++;
                    authsToSave.Add(cloudAuth);
                }

                if (authsToSave.Count > 0)
                {
                    await AuthenticatorHelper.SaveImportedAuthenticatorsAsync(authsToSave, HasLocalPcEncrypt, _currentPassword,
                        sessionVerifiedWithHello);
                }

                string changeMessage = AppResources.Auth_Sync_UpdateTips.Format(additions, changes);
                if (changes == 0 && additions == 0)
                {
                    changeMessage = AppResources.Auth_Sync_LatestData;
                }
                Toast.Show(ToastIcon.Success, AppResources.Success_CloudSynchronizationSuccessful.Format(changeMessage));
                Initialize();
                return;
            }

            var pushItems = (
                from item in localAuths
                let cloudAuth = cloudAuths.FirstOrDefault(i => i.ServerId == item.AuthData.ServerId)
                where cloudAuth == null
                select new UserAuthenticatorPushItem()
                {
                    Id = item.AuthData.ServerId,
                    TokenType = item.AuthData.Platform == AuthenticatorPlatform.HOTP
                        ? UserAuthenticatorTokenType.HOTP
                        : UserAuthenticatorTokenType.TOTP,
                    Name = item.AuthData.Name,
                    Order = item.AuthData.Index,
                    Token = AuthenticatorPayloadSerializer.WriteCloudToken(item.AuthData.ToExport()),
                }).ToArray();

            if ((cloudAuths.Count + pushItems.Length) > MAX_SYNC_VALUE)
            {
                Toast.Show(ToastIcon.Error, AppResources.Error_CloudAuthMaximumQuantity___.Format(MAX_SYNC_VALUE, cloudAuths.Count, pushItems.Length));
                return;
            }

            var syncResponse = await IMicroServiceClient.Instance.AuthenticatorClient.SyncAuthenticatorsToCloud(new()
            {
                Difference = pushItems,
                Answer = _currentAnswer,
            });

            if (!syncResponse.IsSuccess)
            {
                Toast.Show(ToastIcon.Error, AppResources.Error_FailedToSynchronizeAuth);
                return;
            }
            syncResponse.Content.ThrowIsNull();
            if (!syncResponse.Content.Result)
            {
                Toast.Show(ToastIcon.Error, syncResponse.Content.Message);
                return;
            }
            response = await IMicroServiceClient.Instance.AuthenticatorClient.GetAuthenticators();
            if (response.Content?.Length != localAuths.Length)
            {
                Toast.Show(ToastIcon.Error, AppResources.Error_DataNotUnified);
                return;
            }
            var syncedAuthsToSave = new List<IAuthenticatorDTO>(response.Content.Length);
            foreach (var item in response.Content)
            {
                var localAuth = localAuths.FirstOrDefault(i => i.AuthData.Index == item.Order)?.AuthData;
                localAuth.ThrowIsNull(AppResources.Error_localAuthNotEmpty);
                localAuth.ServerId ??= item.Id;
                localAuth.LastUpdate = DateTimeOffset.Now;
                syncedAuthsToSave.Add(localAuth);
            }
            if (syncedAuthsToSave.Count > 0)
            {
                await AuthenticatorHelper.SaveImportedAuthenticatorsAsync(syncedAuthsToSave, HasLocalPcEncrypt, _currentPassword,
                    sessionVerifiedWithHello);
            }

            Initialize();
            Toast.Show(ToastIcon.Success, AppResources.Success_AuthUpload__.Format(syncResponse.Content?.Message, pushItems.Length));
        }
        finally { reorderLock.Release(); }
    }

    public async Task ResetIndependentPassword()
    {
        var passwordQuestionResponse =
            await IMicroServiceClient.Instance.AuthenticatorClient.GetIndependentPasswordQuestion();
        if (!passwordQuestionResponse.IsSuccess || passwordQuestionResponse.Content == null)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Auth_Sync_NoHasPassword);
            return;
        }
        _currentAnswer = await AuthenticatorHelper.VerifyIndependentPassword();
        if (string.IsNullOrEmpty(_currentAnswer)) return;
        var textViewModel = new TextBoxWindowViewModel();
        if (!await IWindowManager.Instance.ShowTaskDialogAsync(textViewModel, AppResources.Title_SetSecurityIssues,
                subHeader: AppResources.SubHeader_SyncReSetAuth, isCancelButton: true)) return;
        var question = textViewModel.Value;
        textViewModel = new TextBoxWindowViewModel();
        if (!await IWindowManager.Instance.ShowTaskDialogAsync(textViewModel, AppResources.Title_SetSecurityIssues, subHeader: AppResources.SubHeader_PleaseEnterTheAnswerAgain,
                isCancelButton: true)) return;
        var answer = textViewModel.Value;
        if (string.IsNullOrEmpty(question) || string.IsNullOrEmpty(answer)) return;
        var resetPassword = await IMicroServiceClient.Instance.AuthenticatorClient.ResetIndependentPassword(new()
        {
            Answer = _currentAnswer,
            NewPwdQuestion = question,
            NewAnswer = answer,
        });
        if (!resetPassword.IsSuccess)
        {
            Toast.Show(ToastIcon.Error, AppResources.Error_SetSecurityIssuesFailed);
            return;
        }
        _currentAnswer = answer;
    }

    /// <summary>
    /// 云端副本删除失败时实际会发生的事：只删除本地令牌，云端副本仍然保留。
    /// </summary>
    /// <remarks>
    /// 云同步入口在 <c>AuthenticatorHomePage.axaml</c> 里整段被注释掉，用户没有删除云端副本的入口，
    /// 所以这段说明必须同时出现在确认框与失败提示里。文案来自资源
    /// <c>Strings.LocalAuth_CloudCopyRemains</c>，它是一句自带句末标点的分句（英文以小写开头，
    /// 因为它总是接在前缀或分隔符之后），前面由 <c>Strings.LocalAuth_IfCloudDeleteFails</c>
    /// （自带连接标点）或语言中立的 <c>": "</c> 接上，不再拼接硬编码的中文标点。
    /// </remarks>
    internal static string LocalOnlyDeleteTip => Strings.LocalAuth_CloudCopyRemains;

    /// <summary>
    /// 删除令牌的确认文案。
    /// </summary>
    internal static string GetDeleteConfirmContent() =>
        $"{Strings.LocalAuth_DeleteAuthTip2}{Environment.NewLine}{Environment.NewLine}{Strings.LocalAuth_IfCloudDeleteFails}{LocalOnlyDeleteTip}";

    /// <summary>
    /// 云端副本删除失败时的提示。
    /// </summary>
    internal static string GetCloudDeleteFailedMessage() =>
        $"{Strings.Error_DelCloudData}: {LocalOnlyDeleteTip}";

    /// <summary>
    /// 本地删除完成后是否提示「本地令牌数据删除成功」。
    /// </summary>
    /// <remarks>
    /// 云端副本没删掉时不能再提示本地删除成功，否则用户会以为令牌已经彻底销毁。
    /// </remarks>
    internal static bool ShouldShowLocalDeleteSuccess(bool hasCloudCopy, bool cloudCopyDeleted) =>
        !hasCloudCopy || cloudCopyDeleted;

    public async Task DeleteAuthAsync(object sender)
    {
        if (sender is not AuthenticatorItemModel authenticatorItemModel) return;
        var messageViewmodel =
            new MessageBoxWindowViewModel { Content = GetDeleteConfirmContent() };
        if (await IWindowManager.Instance.ShowTaskDialogAsync(messageViewmodel, AppResources.Title_DeleteAuth, isDialog: false,
                isCancelButton: true))
        {
            await reorderLock.WaitAsync();
            try
            {
                if (Disposed) return;
                var hasCloudCopy = authenticatorItemModel.AuthData.ServerId != null;
                var cloudCopyDeleted = false;
                if (hasCloudCopy)
                {
                    if (string.IsNullOrEmpty(_currentAnswer))
                    {
                        _currentAnswer = await AuthenticatorHelper.VerifyIndependentPassword();
                        if (string.IsNullOrEmpty(_currentAnswer)) return;
                    }
                    try
                    {
                        var response = await IMicroServiceClient.Instance.AuthenticatorClient.SyncAuthenticatorsToCloud(new()
                        {
                            Difference = new[]
                            {
                                new UserAuthenticatorPushItem()
                                {
                                    Id = authenticatorItemModel.AuthData.ServerId, IsDeleted = true,
                                },
                            },
                            Answer = _currentAnswer,
                        });
                        // 响应内容为空同样按失败处理，不能解引用
                        cloudCopyDeleted = response.IsSuccess && response.Content?.Result == true;
                    }
                    catch (Exception ex)
                    {
                        // 云端请求失败不能中断本地删除，也不能让异常从绑定到命令的方法里逃逸
                        Log.Error(nameof(AuthenticatorHomePageViewModel), ex, "Could not delete the cloud copy of the token.");
                    }

                    if (cloudCopyDeleted)
                        Toast.Show(ToastIcon.Success, AppResources.Success_DelCloudData);
                }

                await AuthenticatorHelper.DeleteAuth(authenticatorItemModel.AuthData);
                AuthSource.Remove(authenticatorItemModel);
                UpdateTrayMenu();
                if (ShouldShowLocalDeleteSuccess(hasCloudCopy, cloudCopyDeleted))
                    Toast.Show(ToastIcon.Success, AppResources.Success_LocalAuthDelSuccessful);
                else
                    Toast.Show(ToastIcon.Warning, GetCloudDeleteFailedMessage());
            }
            finally { reorderLock.Release(); }
        }
    }

    public async Task OpenExportWindow()
    {
        if (!IsVerificationPass || AuthSource.Count == 0)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Warning_RefuseOperate);
            return;
        }

        await IWindowManager.Instance.ShowTaskDialogAsync(new AuthenticatorExportViewModel(), AppResources.ExportAuth,
            pageContent: new AuthenticatorExportPage(), isOkButton: false);
    }

    public async Task ShowAddWindow()
    {
        if (!IsVerificationPass || IsLoading) return;
        using (var model = new AuthenticatorImportPageViewModel())
        {
            await IWindowManager.Instance.ShowTaskDialogAsync(model, AppResources.LocalAuth_AddAuth,
                pageContent: new AuthenticatorImportPage { DataContext = model }, isOkButton: false, disableScroll: true, wide: true);
        }

        Initialize();
    }

    public async Task ShowRecoverWindow()
    {
        if (string.IsNullOrEmpty(_currentAnswer))
            _currentAnswer = await AuthenticatorHelper.VerifyIndependentPassword();
        if (string.IsNullOrEmpty(_currentAnswer)) return;
        using var model = new AuthenticatorRecoverPageViewModel(_currentAnswer);
        await IWindowManager.Instance.ShowTaskDialogAsync(model, AppResources.Auth_Sync_Recover,
            pageContent: new AuthenticatorRecoverPage(), isOkButton: false);
    }

    public async Task ShowAuthenticatorManagement(object sender)
    {
        if (sender is not AuthenticatorItemModel item) return;
        using var viewModel = new AuthenticatorManagementPageViewModel(item, DefaultExport, ExportAuthWithSdaFile);
        await IWindowManager.Instance.ShowTaskDialogAsync(viewModel, Strings.ViewDetailedData,
            pageContent: new AuthenticatorManagementPage(), isOkButton: false);
    }

    public async Task ExportAuthWithSdaFile(object sender)
    {
        if (sender is not AuthenticatorItemModel authenticatorItemModel) return;

        if (authenticatorItemModel.AuthData.Value is not SteamAuthenticator steamAuthenticator)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Auth_OnlyMafileFormat);
            return;
        }

        // 缺少 SDA 数据或密钥时导不出 maFile，原先静默返回
        if (string.IsNullOrEmpty(steamAuthenticator.SteamData) || steamAuthenticator.SecretKey == null)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Auth_OnlyMafileFormat);
            return;
        }

        // maFile 不加密且包含共享密钥与身份密钥，导出前必须由用户确认
        if (!await IWindowManager.Instance.ShowTaskDialogAsync(
                new MessageBoxWindowViewModel { Content = Strings.Auth_VaultUnprotectedExport },
                AppResources.ExportAuth, isCancelButton: true))
            return;

        try
        {
            var steamdata = SJsonSerializer.Deserialize(steamAuthenticator.SteamData,
                ImportFileModelJsonContext.Default.SdaFileModel);

            steamdata.ThrowIsNull();
            var sdafilemodel = new SdaFileModel
            {
                DeviceId = steamAuthenticator.DeviceId ?? string.Empty,
                FullyEnrolled = steamdata.FullyEnrolled,
                Session = steamdata.Session,
                SerialNumber = steamAuthenticator.Serial ?? string.Empty,
                RevocationCode = steamdata.RevocationCode,
                Uri = steamdata.Uri,
                ServerTime = steamdata.ServerTime,
                AccountName = steamdata.AccountName,
                TokenGid = steamdata.TokenGid,
                IdentitySecret = steamdata.IdentitySecret,
                Secret1 = steamdata.Secret1,
                Status = steamdata.Status,
                SharedSecret = Convert.ToBase64String(steamAuthenticator.SecretKey),
            };

            var jsonString = SJsonSerializer.Serialize(sdafilemodel, ImportFileModelJsonContext.Default.SdaFileModel);

            //...导出至文件目录

            if (!CommonEssentials.IsSupportedSaveFileDialog)
                return;

            AvaloniaFilePickerFileTypeFilter fileTypes = new AvaloniaFilePickerFileTypeFilter.Item[] {
                new("maFile Files") {
                    Patterns = new[] { $"*{FileEx.maFile}", },
                    //MimeTypes
                    //AppleUniformTypeIdentifiers = 
                },
            };
            var exportFile = await FilePicker2.SaveAsync(new PickOptions
            {
                FileTypes = fileTypes,
                InitialFileName = $"{steamAuthenticator.AccountName}{FileEx.maFile}",
                PickerTitle = "Watt Toolkit",
            });
            if (exportFile == null) return;

            // 写入失败时流必须释放，否则文件会一直被占用
            using (var filestream = exportFile.OpenWrite())
            {
                if (filestream.CanSeek && filestream.Position != 0) filestream.Position = 0;

                var data = Encoding.UTF8.GetBytes(jsonString);

                await filestream.WriteAsync(data);

                await filestream.FlushAsync();
            }

            Toast.Show(ToastIcon.Success, Strings.ExportedToPath_.Format(exportFile.ToString()));
        }
        catch (Exception ex)
        {
            // 导出失败不能让异常从绑定到命令的方法里逃逸；日志只记异常，不记令牌内容
            Log.Error(nameof(AuthenticatorHomePageViewModel), ex, "Could not export the token as a maFile.");
            Toast.Show(ToastIcon.Error, Strings.L10nGames_ExportFailed);
        }
    }

    public Task AuthenticatorIndexMoveUp(object sender) => MoveRelative(sender, -1);

    public Task AuthenticatorIndexMoveDown(object sender) => MoveRelative(sender, 1);

    public Task AuthenticatorIndexSticky(object sender) => sender is AuthenticatorItemModel item && Auths.Count > 0
        ? ReorderAuthenticator(item, Auths[0], false) : Task.CompletedTask;

    Task MoveRelative(object sender, int direction)
    {
        if (sender is not AuthenticatorItemModel item) return Task.CompletedTask;
        var targetIndex = Auths.IndexOf(item) + direction;
        return targetIndex >= 0 && targetIndex < Auths.Count
            ? ReorderAuthenticator(item, Auths[targetIndex], direction > 0) : Task.CompletedTask;
    }
    public async Task ReorderAuthenticator(AuthenticatorItemModel item, AuthenticatorItemModel target, bool after)
    {
        if (IsLoading || !IsVerificationPass || Disposed || ReferenceEquals(item, target) || !await reorderLock.WaitAsync(0)) return;
        try
        {
            var ordered = AuthSource.Items.OrderBy(x => x.AuthData.Index).ThenBy(x => x.AuthName)
                .ThenBy(x => x.AuthData.Id).ToList();
            var sourceIndex = ordered.IndexOf(item);
            if (sourceIndex < 0 || !ordered.Contains(target)) return;
            ordered.RemoveAt(sourceIndex);
            var targetIndex = ordered.IndexOf(target) + (after ? 1 : 0);
            if (targetIndex == sourceIndex) return;
            ordered.Insert(targetIndex, item);
            if (ordered.Any(x => x.AuthData.ServerId != null) && string.IsNullOrEmpty(_currentAnswer))
            {
                _currentAnswer = await AuthenticatorHelper.VerifyIndependentPassword();
                if (string.IsNullOrEmpty(_currentAnswer)) return;
            }
            if (Disposed || AuthSource.Count != ordered.Count || ordered.Any(x =>
                {
                    var cached = AuthSource.Lookup(x.AuthData.Id);
                    return !cached.HasValue || !ReferenceEquals(cached.Value, x);
                })) return;
            await AuthenticatorHelper.SaveOrderAsync(ordered.Select(x => x.AuthData).ToArray(), _currentAnswer);
            if (Disposed) return;
            AuthSource.Edit(updater =>
            {
                for (var i = 0; i < ordered.Count; i++)
                    ordered[i].AuthData.Index = i + 1;
                updater.Refresh(ordered);
            });
        }
        catch (Exception ex)
        {
            Toast.Show(ToastIcon.Error, $"{AppResources.Auth_Sync_MoveError}: {ex.Message}");
        }
        finally
        {
            reorderLock.Release();
        }
    }


    public async Task DefaultExport(object sender)
    {
        if (sender is not AuthenticatorItemModel authenticatorItemModel) return;
        var exportFile = await AuthenticatorHelper.ExportAsync($"{authenticatorItemModel.AuthName}{FileEx.MPO}", false,
            new[] { authenticatorItemModel.AuthData });
        if (exportFile == null) return;
        Toast.Show(ToastIcon.Success, Strings.ExportedToPath_.Format(exportFile.ToString()));
    }

    public async Task UnbindingSteamAuthAsync(object sender)
    {
        if (sender is not AuthenticatorItemModel authenticatorItemModel) return;

        if (authenticatorItemModel.AuthData.Platform != AuthenticatorPlatform.Steam)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Warning_OnlySupportSteamAuth);
            return;
        }

        if (await IWindowManager.Instance.ShowTaskDialogAsync(
                new MessageBoxWindowViewModel() { Content = AppResources.ModelContent_ConfirmUnbinding, Title = AppResources.LocalAuth_RemoveAuth },
                isDialog: false, isCancelButton: true))
        {
            if (authenticatorItemModel.AuthData.Value is SteamAuthenticator steamAuthenticator)
            {
                string? password;
                var textViewmodel = new TextBoxWindowViewModel()
                {
                    InputType = TextBoxWindowViewModel.TextBoxInputType.Password,
                };
                if (await IWindowManager.Instance.ShowTaskDialogAsync(textViewmodel, AppResources.Title_PleaseEnterLoginPassword,
                        isDialog: false, isCancelButton: true))
                {
                    password = textViewmodel.Value;
                }
                else return;

                if (string.IsNullOrEmpty(password)) return;

                var steamAccountService = Ioc.Get<ISteamAccountService>();
                SteamLoginState loginState = new() { Username = steamAuthenticator.AccountName, Password = password, };
                await steamAccountService.DoLoginV2Async(loginState);
                if (!loginState.Success)
                {
                    loginState.TwofactorCode = steamAuthenticator.CurrentCode;
                    await steamAccountService.DoLoginV2Async(loginState);
                }

                if (string.IsNullOrEmpty(loginState.AccessToken))
                {
                    Toast.Show(ToastIcon.Warning, AppResources.Warning_UnbindFailed);
                    return;
                }

                if (await steamAuthenticator.RemoveAuthenticatorAsync(loginState.AccessToken))
                {
                    Toast.Show(ToastIcon.Success, AppResources.Success_AuthUnbindSuccessful);
                    return;
                }

                Toast.Show(ToastIcon.Error, AppResources.Error_AuthUnbindFailed);
            }
        }
    }

    public override void Activation()
    {
        base.Activation();
        _ = LoadVaultAsync(checkCache: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !Disposed)
        {
            ClearVaultSession();
            AuthSource.Dispose();
        }
        base.Dispose(disposing);
    }
}