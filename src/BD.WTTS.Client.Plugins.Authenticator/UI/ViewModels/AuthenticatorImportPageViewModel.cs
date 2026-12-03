using Avalonia.Controls;
using BD.WTTS.Helpers;
using BD.WTTS.UI.Views.Pages;
using WinAuth;
using static SteamKit2.DepotManifest;
using SJsonSerializer = System.Text.Json.JsonSerializer;

namespace BD.WTTS.UI.ViewModels;

public record AuthenticatorImportMethod(string Name, string Description, ICommand Command);

public partial class AuthenticatorImportPageViewModel : ViewModelBase
{
    public static string Name => Strings.AuthImport;

    public IReadOnlyCollection<AuthenticatorImportMethod> AuthenticatorImportMethods { get; }

    public ICommand BackCommand { get; }

    [Reactive]
    public partial Control? ImportContent { get; private set; }

    [Reactive]
    public partial string? ImportTitle { get; private set; }

    public bool IsSelecting => ImportContent is null;

    public AuthenticatorImportPageViewModel()
    {
        var backCommand = ReactiveCommand.Create(CloseImportPage);
        CompositeDisposable.Add(backCommand);
        BackCommand = backCommand;

        AuthenticatorImportMethods = new List<AuthenticatorImportMethod>
        {
            PageMethod(Strings.LocalAuth_Import.Format(Strings.LocalAuth_JoinSteamAuthenticator), Strings.LocalAuth_JoinSteamAuthenticatorDesc,
                static () => new JoinSteamAuthenticatorPage()),
            PageMethod(Strings.Auth_SteamLoginImport, Strings.Steam_UserLoginTip, static () => new SteamLoginImportPage()),
            PageMethod(Strings.LocalAuth_Import.Format(Strings.SteamGuard), Strings.LocalAuth_SteamGuardImport,
                static () => new SteamGuardImportPage()),
            new AuthenticatorImportMethod(Strings.LocalAuth_Import.Format(Strings.Mafile), Strings.LocalAuth_SDAImport,
                                            Command: CreateImportCommand(async () =>
                                            {
                                                if (await AuthenticatorHelper.VerifyMaxValue())
                                                    await ImportFromSdaFile();
                                            })),
            new AuthenticatorImportMethod(Strings.LocalAuth_Import.Format(Strings.WattToolKitV2), Strings.LocalAuth_WattToolKitV2Import,
                                            Command: CreateImportCommand(async () =>
                                            {
                                                if (await AuthenticatorHelper.VerifyMaxValue())
                                                {
                                                    var r = await AuthenticatorHelper.GetCurrentPassword();
                                                    if (!r.authorized) return;
                                                    await ImportFromWattToolKitV2(r.password, r.hasLocalPcEncrypt, r.verifiedWithHello);
                                                }
                                            })),
            new AuthenticatorImportMethod(Strings.LocalAuth_Import.Format(Strings.WattToolKitV1), Strings.LocalAuth_WattToolKitV1Import,
                                            Command: CreateImportCommand(async () =>
                                            {
                                                if (await AuthenticatorHelper.VerifyMaxValue())
                                                {
                                                    var r = await AuthenticatorHelper.GetCurrentPassword();
                                                    if (!r.authorized) return;
                                                    await ImportFromWattToolKitV1(r.password, r.hasLocalPcEncrypt, r.verifiedWithHello);
                                                }
                                            })),
            new AuthenticatorImportMethod(Strings.LocalAuth_Import.Format(Strings.WinAuth), Strings.LocalAuth_WinAuthImport,
                                            Command: CreateImportCommand(async () =>
                                            {
                                                if (await AuthenticatorHelper.VerifyMaxValue())
                                                {
                                                    var r = await AuthenticatorHelper.GetCurrentPassword();
                                                    if (!r.authorized) return;
                                                    await ImportFromWinAuthFile(r.password, r.hasLocalPcEncrypt, r.verifiedWithHello);
                                                }
                                            })),
            PageMethod(Strings.LocalAuth_Import.Format(Strings.Google), Strings.LocalAuth_GoogleImport,
                static () => new AuthenticatorGeneralImportPage(AuthenticatorPlatform.Google)),
            PageMethod(Strings.LocalAuth_Import.Format(Strings.Microsoft), Strings.LocalAuth_MicrosoftImport,
                static () => new AuthenticatorGeneralImportPage(AuthenticatorPlatform.Microsoft)),
            PageMethod(Strings.LocalAuth_Import.Format(Strings.HOTP), Strings.LocalAuth_HOTPImport,
                static () => new AuthenticatorGeneralImportPage(AuthenticatorPlatform.HOTP)),
        };
    }

    AuthenticatorImportMethod PageMethod(string name, string description, Func<Control> createPage)
    {
        var command = ReactiveCommand.Create(() =>
        {
            if (!IsSelecting) return;

            ImportContent = createPage();
            ImportTitle = name;
            this.RaisePropertyChanged(nameof(IsSelecting));
            TracepointHelper.TrackEvent("AuthenticatorImport", new Dictionary<string, string> { ["ImportMethod"] = name });
        });
        CompositeDisposable.Add(command);
        CompositeDisposable.Add(command.ThrownExceptions.Subscribe(static ex => ex.LogAndShowT()));
        return new(name, description, command);
    }

    void CloseImportPage()
    {
        if (ImportContent is not { } page) return;
        ImportContent = null;
        ImportTitle = null;
        this.RaisePropertyChanged(nameof(IsSelecting));
        (page.DataContext as ViewModelBase)?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !Disposed)
            CloseImportPage();
        base.Dispose(disposing);
    }

    ICommand CreateImportCommand(Func<Task> import)
    {
        var command = ReactiveCommand.CreateFromTask(import);
        CompositeDisposable.Add(command);
        CompositeDisposable.Add(command.ThrownExceptions.Subscribe(static ex => ex.LogAndShowT()));
        return command;
    }

    static async Task ImportFromSdaFile()
    {
        try
        {
            var filePaths = await AuthenticatorHelper.MultipleSelectFolderPath(FileEx.maFile);

            if (!filePaths.Any_Nullable())
                return;

            foreach (var file in filePaths)
            {
                if (!File.Exists(file.FullPath)) return;
                var text = await File.ReadAllTextAsync(file.FullPath);

                var sdaFileModel = SJsonSerializer.Deserialize(text, ImportFileModelJsonContext.Default.SdaFileModel);
                sdaFileModel.ThrowIsNull();
                var steamDataModel = new SdaFileConvertToSteamDataModel(sdaFileModel);

                SteamAuthenticator steamAuthenticator = new()
                {
                    DeviceId = sdaFileModel.DeviceId,
                    Serial = sdaFileModel.SerialNumber,
                    SecretKey = Convert.FromBase64String(sdaFileModel.SharedSecret),
                    SteamData = SJsonSerializer.Serialize(steamDataModel, ImportFileModelJsonContext.Default.SdaFileConvertToSteamDataModel),
                };

                var authDto =
                    new AuthenticatorDTO()
                    {
                        Name = $"(Steam){steamAuthenticator.AccountName}",
                        Value = steamAuthenticator,
                        Created = DateTimeOffset.Now,
                    };

                if (await AuthenticatorHelper.SaveAuthenticator(authDto))
                {
                    Toast.Show(ToastIcon.Success, Strings.ModelContent_ImportSuccessful_.Format(authDto.Name));
                }
            }
        }
        catch (Exception e)
        {
            e.LogAndShowT();
        }
    }

    static async Task ImportFromWattToolKitV2(string? password, bool isLocalProtect, bool verifiedWithHello)
    {
        var filePath = await AuthenticatorHelper.SelectFolderPath(FileEx.MPO);

        if (string.IsNullOrEmpty(filePath)) return;

        var metadata = await IOPath.TryReadAllBytesAsync(filePath);
        if (!metadata.success || metadata.byteArray == null) return;
        string? exportPassword = null;
        while (true)
        {
            var result = await AuthenticatorHelper.ImportAsync(exportPassword, metadata.byteArray);
            if (result.resultCode == IAccountPlatformAuthenticatorRepository.ImportResultCode.SecondaryPasswordFail)
            {
                if (exportPassword != null)
                    Toast.Show(ToastIcon.Warning, Strings.Auth_VaultPasswordFailed);
                exportPassword = await AuthenticatorHelper.RequestPasswordAsync(Strings.ModelContent_ExportPassword);
                if (string.IsNullOrWhiteSpace(exportPassword)) return;
                continue;
            }

            if (result.resultCode != IAccountPlatformAuthenticatorRepository.ImportResultCode.Success)
            {
                Toast.Show(ToastIcon.Error, AuthenticatorHelper.ReadErrorText(result.resultCode));
                return;
            }

            try
            {
                await AuthenticatorHelper.SaveImportedAuthenticatorsAsync(result.result, isLocalProtect, password, verifiedWithHello);
                Toast.Show(ToastIcon.Success, Strings.LocalAuth_AddAuthSuccess);
            }
            catch (AuthenticatorReadException ex)
            {
                Toast.Show(ToastIcon.Warning, AuthenticatorHelper.ReadErrorText(ex.ResultCode));
            }
            catch (Exception ex)
            {
                Log.Error(nameof(AuthenticatorImportPageViewModel), ex, "Could not import the token backup.");
                Toast.Show(ToastIcon.Error, Strings.Auth_VaultChangeFailed);
            }
            return;
        }
    }

    static async Task ImportFromWattToolKitV1(string? password, bool isLocalProtect, bool verifiedWithHello)
    {
        var filePath = await AuthenticatorHelper.SelectFolderPath(FileEx.DAT);

        if (string.IsNullOrEmpty(filePath)) return;

        if (!IOPath.TryReadAllText(filePath, out var content, out var _)) return;

        string authString;
        try
        {
            authString = content.DecompressString();
        }
        catch
        {
            return;
        }

        if (string.IsNullOrEmpty(authString)) return;

        await ReadWattToolKitV1XmlAsync(authString, authDto =>
            AuthenticatorHelper.SaveAuthenticator(authDto, password, isLocalProtect, verifiedWithHello));
    }

    /// <summary>
    /// 导入旧版备份中的每一个令牌
    /// </summary>
    /// <param name="xml">备份文件解压后的 XML 内容</param>
    /// <param name="save">保存单个令牌，返回 false 时中止导入</param>
    /// <returns>已导入的令牌数量</returns>
    internal static async Task<int> ReadWattToolKitV1XmlAsync(string xml, Func<AuthenticatorDTO, Task<bool>> save)
    {
        using var reader = XmlReader.Create(new StringReader(xml));
        var imported = 0;
        // ReadXml 把读取器停在它消费的元素之后的那个节点上，所以必须先判断当前节点再前进；
        // 直接用 Read() 循环会跳过紧邻的下一个兄弟令牌，而未知元素又会让读取器停在原地死循环。
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Name != "WinAuthAuthenticator")
            {
                if (!reader.Read()) break;
                continue;
            }

            // AuthenticatorDTO 默认带一个基类 Value，只有 ReadXml 认识的 type 才会被替换成具体令牌类型。
            var authDto = new AuthenticatorDTO { Value = null! };
            AuthenticatorHelper.ReadXml(authDto, reader, null);
            if (authDto.Value == null)
            {
                // 未知的 type 特性会在消费元素之前被拒绝，必须手动跳过，否则会一直停在同一个元素上。
                reader.Skip();
                continue;
            }

            if (!await save(authDto)) break;
            imported++;
        }
        return imported;
    }

    static async Task ImportFromWinAuthFile(string? password, bool isLocalProtect, bool verifiedWithHello)
    {
        var filePath = await AuthenticatorHelper.SelectFolderPath(FileEx.TXT);

        if (string.IsNullOrEmpty(filePath)) return;

        var urls = ReadUrlsByFilePath(filePath);

        var result = await ImportWinAuthLinesAsync(urls, async authenticatorDto =>
        {
            // sync
            Toast.Show(ToastIcon.Info, Strings.LocalAuth_AddAuthSyncTip, ToastLength.Short);
            authenticatorDto.Value.Sync();
            return await AuthenticatorHelper.SaveAuthenticator(authenticatorDto, password, isLocalProtect, verifiedWithHello);
        });

        if (result.FailedLines.Count == 0)
        {
            Toast.Show(ToastIcon.Success, Strings.LocalAuth_AddAuthSuccess);
        }
        else
        {
            // 行号是文件中的真实行号，数字本身与语言无关，由资源串提供「第 N 行」文案
            Toast.Show(ToastIcon.Error, Strings.LocalAuth_ImportFailedLines.Format(string.Join(", ", result.FailedLines)));
        }
    }

    /// <summary>
    /// 读取 WinAuth 导出文件中的所有行
    /// </summary>
    /// <remarks>
    /// 整份读入后再逐行产出，与原先先读进 <see cref="StringBuilder"/> 再用 <see cref="StringReader"/> 拆行的行为一致；
    /// 原实现里的 <c>retry</c> 循环恒为单次，抽取时已去掉。
    /// </remarks>
    static IEnumerable<string> ReadUrlsByFilePath(string filePath)
    {
        // read a plain text file
        var text = File.ReadAllText(filePath);

        using var sr = new StringReader(text);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            yield return line;
        }
    }

    /// <summary>
    /// WinAuth 导入结果
    /// </summary>
    /// <param name="Imported">已成功导入的令牌数量</param>
    /// <param name="FailedLines">导入失败的行号（文件中的真实行号）</param>
    internal readonly record struct WinAuthImportResult(int Imported, IReadOnlyList<int> FailedLines);

    /// <summary>
    /// 逐行导入 WinAuth 导出的 otpauth 链接
    /// </summary>
    /// <remarks>
    /// 单行失败不能中止整份文件：此前 try 在 foreach 之外，任一行抛异常即停止后续所有行，
    /// 保存失败时更是静默返回，用户既不知道失败在哪一行，也不知道已经导入了多少条。
    /// </remarks>
    /// <param name="lines">文件中的所有行</param>
    /// <param name="save">保存单个令牌，返回 false 时该行记为失败并继续导入其余行</param>
    /// <param name="beforeSave">保存前的处理（同步服务器时钟等），可为空</param>
    internal static async Task<WinAuthImportResult> ImportWinAuthLinesAsync(
        IEnumerable<string> lines,
        Func<AuthenticatorDTO, Task<bool>> save,
        Action<AuthenticatorDTO>? beforeSave = null)
    {
        var imported = 0;
        var failedLines = new List<int>();
        var linenumber = 0;
        foreach (var rawLine in lines)
        {
            linenumber++;

            // ignore blank lines or comments
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            try
            {
                var authenticatorDto = ParseWinAuthUrl(line);
                beforeSave?.Invoke(authenticatorDto);
                if (!await save(authenticatorDto))
                {
                    failedLines.Add(linenumber);
                    continue;
                }
                imported++;
            }
            catch (Exception ex)
            {
                // 记录真实行号后继续导入其余行
                Log.Error(nameof(AuthenticatorImportPageViewModel), ex,
                    "Could not import the authenticator at line {0}.", linenumber);
                failedLines.Add(linenumber);
            }
        }
        return new(imported, failedLines);
    }

    /// <summary>
    /// 解析单行 otpauth 链接
    /// </summary>
    /// <param name="line">已去除首尾空白的单行内容</param>
    /// <exception cref="UriFormatException">内容无法解析为 URI</exception>
    /// <exception cref="ApplicationException">不是受支持的 otpauth 令牌</exception>
    internal static AuthenticatorDTO ParseWinAuthUrl(string line)
    {
        // bug if there is a hash before ?
        line = EscapeHashBeforeQuery(line);

        // parse and validate URI
        var uri = new Uri(line);

        // we only support "otpauth"
        if (uri.Scheme != "otpauth")
        {
            throw new ApplicationException("Import only supports otpauth://");
        }

        // we only support totp (not hotp)
        if (uri.Host != "totp" && uri.Host != "hotp")
        {
            throw new ApplicationException("Import only supports otpauth://totp/ or otpauth://hotp/");
        }

        // get the label and optional issuer
        string issuer;
        string label;
        (issuer, label) = GetLabelAndIssuer(uri);

        // + aren't decoded
        label = label.Replace("+", " ");

        var query = HttpUtility.ParseQueryString(uri.Query);
        var secret = GetRequiredSecret(query);

        string? counter = query["counter"];
        if (uri.Host == "hotp" && string.IsNullOrEmpty(counter))
        {
            throw new ApplicationException("HOTP authenticator should have a counter");
        }

        AuthenticatorDTO authenticatorDto = new();

        AuthenticatorValueDTO auth;
        (auth, issuer) = CreateAuthenticator(uri, issuer, secret, counter, query);

        ApplyQueryOptions(auth, query);

        authenticatorDto.Name = GetAuthenticatorName(issuer, label);
        authenticatorDto.Value = auth;
        return authenticatorDto;
    }

    /// <summary>
    /// 问号之前出现的 # 会截断查询串，先转义成 %23
    /// </summary>
    static string EscapeHashBeforeQuery(string line)
    {
        var hash = line.IndexOf("#", StringComparison.Ordinal);
        var qm = line.IndexOf("?", StringComparison.Ordinal);
        if (hash != -1 && hash < qm)
        {
            return $"{line.Substring(0, hash)}%23{line[(hash + 1)..]}";
        }
        return line;
    }

    /// <summary>
    /// 从 URI 路径取出标签与可选的发行方
    /// </summary>
    static (string issuer, string label) GetLabelAndIssuer(Uri uri)
    {
        string issuer = string.Empty;
        string label = string.IsNullOrEmpty(uri.LocalPath) == false
            ? uri.LocalPath[1..]
            : string.Empty; // skip past initial /
        int p = label.IndexOf(":", StringComparison.Ordinal);
        if (p != -1)
        {
            issuer = label.Substring(0, p);
            label = label[(p + 1)..];
        }
        return (issuer, label);
    }

    /// <summary>
    /// 取出 secret 查询参数，缺失时抛异常
    /// </summary>
    static string GetRequiredSecret(System.Collections.Specialized.NameValueCollection query)
    {
        string? secret = query["secret"];
        if (string.IsNullOrEmpty(secret))
        {
            throw new ApplicationException("Authenticator does not contain secret");
        }
        return secret;
    }

    /// <summary>
    /// 按发行方与 URI 类型创建具体的令牌；发行方为 BattleNet / Steam / Google 时会被清空
    /// </summary>
    static (AuthenticatorValueDTO auth, string issuer) CreateAuthenticator(
        Uri uri,
        string issuer,
        string secret,
        string? counter,
        System.Collections.Specialized.NameValueCollection query)
    {
        AuthenticatorValueDTO auth;
        if (string.Compare(issuer, "BattleNet", StringComparison.OrdinalIgnoreCase) == 0)
        {
            string? serial = query["serial"];
            if (string.IsNullOrEmpty(serial))
            {
                throw new ApplicationException("Battle.net Authenticator does not have a serial");
            }

            serial = serial.ToUpper();
            if (Regex.IsMatch(serial, @"^[A-Z]{2}-?[\d]{4}-?[\d]{4}-?[\d]{4}$") == false)
            {
                throw new ApplicationException("Invalid serial for Battle.net Authenticator");
            }

            auth = new BattleNetAuthenticator();
            //char[] decoded = Base32.getInstance().Decode(secret).Select(c => Convert.ToChar(c)).ToArray(); // this is hex string values
            //string hex = new string(decoded);
            //((BattleNetAuthenticator)auth).SecretKey = Authenticator.StringToByteArray(hex);

            ((BattleNetAuthenticator)auth).SecretKey = Base32.GetInstance().Decode(secret);

            ((BattleNetAuthenticator)auth).Serial = serial;

            issuer = string.Empty;
        }
        else if (string.Compare(issuer, "Steam", StringComparison.OrdinalIgnoreCase) == 0)
        {
            auth = new SteamAuthenticator();
            ((SteamAuthenticator)auth).SecretKey = Base32.GetInstance().Decode(secret);
            ((SteamAuthenticator)auth).Serial = string.Empty;
            ((SteamAuthenticator)auth).DeviceId = query["deviceid"] ?? string.Empty;
            ((SteamAuthenticator)auth).SteamData = query["data"] ?? string.Empty;
            issuer = string.Empty;
        }
        else if (uri.Host == "hotp")
        {
            auth = new HOTPAuthenticator();
            ((HOTPAuthenticator)auth).SecretKey = Base32.GetInstance().Decode(secret);
            ((HOTPAuthenticator)auth).Counter = int.Parse(counter!);

            if (!string.IsNullOrEmpty(issuer))
            {
                auth.Issuer = issuer;
            }
        }
        else // if (string.Compare(issuer, "Google", true) == 0)
        {
            auth = new GoogleAuthenticator();
            ((GoogleAuthenticator)auth).Enroll(secret);

            if (string.Compare(issuer, "Google", StringComparison.OrdinalIgnoreCase) == 0)
            {
                issuer = string.Empty;
            }
            else if (!string.IsNullOrEmpty(issuer))
            {
                auth.Issuer = issuer;
            }
        }
        return (auth, issuer);
    }

    /// <summary>
    /// 应用 period / digits / algorithm 查询参数；无法解析或为 0 时保留令牌自身的默认值
    /// </summary>
    static void ApplyQueryOptions(AuthenticatorValueDTO auth, System.Collections.Specialized.NameValueCollection query)
    {
        int.TryParse(query["period"], out int period);
        if (period != 0)
        {
            auth.Period = period;
        }

        int.TryParse(query["digits"], out int digits);
        if (digits != 0)
        {
            auth.CodeDigits = digits;
        }

        if (Enum.TryParse(query["algorithm"], true, out HMACTypes hmactype))
        {
            auth.HMACType = hmactype;
        }
    }

    /// <summary>
    /// 令牌显示名
    /// </summary>
    static string GetAuthenticatorName(string issuer, string label)
    {
        if (label.Length != 0)
        {
            return issuer.Length != 0 ? issuer + " (" + label + ")" : label;
        }
        else if (issuer.Length != 0)
        {
            return issuer;
        }
        else
        {
            return "Imported";
        }
    }

}