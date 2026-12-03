using BD.WTTS.Client.Resources;
using BD.WTTS.Services;
using BD.WTTS.UI.ViewModels;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BD.WTTS.UnitTest;

/// <summary>
/// FIX43：本地化缺口回归测试
/// </summary>
/// <remarks>
/// <para>
/// 本任务新增 10 个资源键，并把它们接进 5 个调用点：令牌空态与删除确认文案、WinAuth 导入失败行号、
/// 加速启动失败的 ICU / 设置反序列化 / 未处理异常、已登录时服务端令牌获取失败、设置界面「不再提醒」
/// 撤销入口的可见反馈、删除账号对话框里的「不可恢复」警告行。
/// </para>
/// <para>
/// 守卫分三类：资源完整性（三个 resx 与 Designer 必须齐全、英文与繁体必须是真译文而不是占位）、
/// 行为（组合出来的用户可见文案必须逐字等于资源拼接，不含硬编码标点）、源码（不得再出现硬编码中文）。
/// </para>
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class FIX43LocalizationGapsTest
{
    /// <summary>
    /// 本任务新增的资源键
    /// </summary>
    static readonly string[] NewKeys =
    [
        "LocalAuth_NoSearchResult",
        "LocalAuth_CloudCopyRemains",
        "LocalAuth_IfCloudDeleteFails",
        "LocalAuth_ImportFailedLines",
        "CommunityFix_IcuTestFail",
        "CommunityFix_DeserializeSettingsFail",
        "CommunityFix_StartProxyUnhandledException",
        "CommunityFix_ServerProxyTokenFailed",
        "RememberChooseResetSuccess",
        "UserChange_DeleteUserDataIrreversible",
    ];

    const string NeutralResx = "src/BD.WTTS.Client/Resources/Strings.resx";
    const string EnglishResx = "src/BD.WTTS.Client/Resources/Strings.en.resx";
    const string TraditionalResx = "src/BD.WTTS.Client/Resources/Strings.zh-Hant.resx";

    static readonly string[] ResxFiles = [NeutralResx, EnglishResx, TraditionalResx];

    static readonly Dictionary<string, Dictionary<string, string>> ResxValues = LoadResxValues();

    /// <summary>
    /// 汉字与中文标点（全角逗号 / 句号 / 引号等）：字面量里出现它们即视为硬编码中文
    /// </summary>
    static readonly Regex CjkRegex = new("[\u3000-\u303f\u4e00-\u9fff\uff00-\uffef]", RegexOptions.Compiled);

    #region 资源完整性

    [Test]
    public void EveryNewKeyExistsInAllThreeResxFilesWithRealText()
    {
        foreach (var key in NewKeys)
        {
            foreach (var file in ResxFiles)
            {
                var values = ResxValues[file];
                Assert.That(values.ContainsKey(key), Is.True, $"{file} 缺少资源键 {key}。");

                var value = values[key];
                Assert.That(value, Is.Not.Null.And.Not.Empty, $"{file} 的 {key} 不能为空。");
                Assert.That(value.Trim(), Is.Not.Empty, $"{file} 的 {key} 不能只有空白。");
                Assert.That(value, Does.Not.Match("(?i)TODO|TBD|FIXME|placeholder|\\?\\?\\?|^xxx$"),
                    $"{file} 的 {key} 仍是占位文本：{value}");
            }
        }
    }

    [Test]
    public void EnglishAndTraditionalValuesAreRealTranslations()
    {
        var neutral = ResxValues[NeutralResx];
        var english = ResxValues[EnglishResx];
        var traditional = ResxValues[TraditionalResx];

        foreach (var key in NewKeys)
        {
            Assert.That(english[key], Is.Not.EqualTo(neutral[key]),
                $"{key} 的英文文案不能直接照抄中文。");
            Assert.That(english[key], Does.Match("[A-Za-z]"),
                $"{key} 的英文文案必须包含拉丁字母。");
            Assert.That(traditional[key], Is.Not.EqualTo(neutral[key]),
                $"{key} 的繁体文案不能直接照抄简体。");
        }
    }

    [Test]
    public void TheWinAuthLineNumberPlaceholderExistsInEveryLanguage()
    {
        foreach (var file in ResxFiles)
        {
            Assert.That(ResxValues[file]["LocalAuth_ImportFailedLines"], Does.Contain("{0}"),
                $"{file} 的 LocalAuth_ImportFailedLines 必须保留 {{0}} 行号占位符。");
        }
    }

    [Test]
    public void EveryNewKeyHasADesignerMember()
    {
        var designer = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client", "Resources", "Strings.Designer.cs"));

        foreach (var key in NewKeys)
        {
            Assert.That(designer, Does.Contain($"public static string {key} {{"),
                $"Designer 缺少成员 {key}。");
            Assert.That(designer, Does.Contain($"ResourceManager.GetString(\"{key}\", resourceCulture)"),
                $"Designer 成员 {key} 必须按既有格式读取资源。");
        }
    }

    [Test]
    public void NewResourcesAreReadableThroughTheResourceManager()
    {
        foreach (var key in NewKeys)
        {
            var property = typeof(Strings).GetProperty(key, BindingFlags.Public | BindingFlags.Static);
            Assert.That(property, Is.Not.Null, $"Designer 缺少成员 {key}。");

            var value = property!.GetValue(null) as string;
            Assert.That(value, Is.Not.Null.And.Not.Empty,
                $"{key} 在当前区域性下读不到文案（resx 或 Designer 不同步）。");
        }
    }

    /// <summary>
    /// 英文与繁体卫星程序集必须真的带着新增的文案，而不只是 resx 文件里有
    /// </summary>
    [Test]
    public void EnglishAndTraditionalSatellitesReturnTheirOwnText()
    {
        var original = Strings.Culture;
        try
        {
            foreach (var (culture, file) in new[] { ("en", EnglishResx), ("zh-Hant", TraditionalResx) })
            {
                Strings.Culture = new CultureInfo(culture);

                foreach (var key in NewKeys)
                {
                    var property = typeof(Strings).GetProperty(key, BindingFlags.Public | BindingFlags.Static)!;
                    var value = property.GetValue(null) as string;

                    Assert.That(value, Is.EqualTo(ResxValues[file][key]),
                        $"{culture} 区域性下 {key} 必须读到 {file} 里的文案（卫星程序集缺失或未同步）。");
                }
            }
        }
        finally
        {
            Strings.Culture = original;
        }
    }

    #endregion 资源完整性

    #region 行为：组合文案必须逐字来自资源

    [Test]
    public void AuthenticatorEmptyStateAndDeleteTextsAreComposedFromResourcesOnly()
    {
        var newline = Environment.NewLine;

        Assert.Multiple(() =>
        {
            Assert.That(AuthenticatorHomePageViewModel.NoSearchResultText,
                Is.EqualTo(Strings.LocalAuth_NoSearchResult));
            Assert.That(AuthenticatorHomePageViewModel.LocalOnlyDeleteTip,
                Is.EqualTo(Strings.LocalAuth_CloudCopyRemains));

            // 逐字等于资源拼接：任何硬编码的中文标点（前缀的逗号、句末的句号）都会让这里失败
            Assert.That(AuthenticatorHomePageViewModel.GetDeleteConfirmContent(),
                Is.EqualTo($"{Strings.LocalAuth_DeleteAuthTip2}{newline}{newline}{Strings.LocalAuth_IfCloudDeleteFails}{Strings.LocalAuth_CloudCopyRemains}"));
            Assert.That(AuthenticatorHomePageViewModel.GetCloudDeleteFailedMessage(),
                Is.EqualTo($"{Strings.Error_DelCloudData}: {Strings.LocalAuth_CloudCopyRemains}"));
        });
    }

    [Test]
    public void WinAuthImportFailureNamesTheFailedLines()
    {
        var message = Strings.LocalAuth_ImportFailedLines.Format("3, 7");

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain("3, 7"), "失败行号必须出现在提示里。");
            Assert.That(message, Does.Not.Contain("{0}"), "占位符必须被替换。");
            // 不再复用「导入失败、请检查数据正确」这条与行号无关的文案
            Assert.That(message, Is.Not.EqualTo(Strings.L10nAuthIdle_Text080));
        });
    }

    [Test]
    public void UnknownStartProxyFailureCodesStillFallBackToTheGenericMessage()
    {
        // 未来新增的枚举值没有专属资源时，仍然退回通用文案而不是抛异常或暴露枚举名
        var message = ProxyService.GetStartProxyErrorMessage((StartProxyResultCode)250, "443");

        Assert.That(message, Is.EqualTo(Strings.CommunityFix_OnRunCatch));
    }

    #endregion 行为：组合文案必须逐字来自资源

    #region 源码守卫

    [Test]
    public void AuthenticatorViewModelsKeepNoHardcodedChineseUserFacingText()
    {
        foreach (var file in new[]
        {
            FindRepoFile("src", "BD.WTTS.Client.Plugins.Authenticator", "UI", "ViewModels", "AuthenticatorHomePageViewModel.cs"),
            FindRepoFile("src", "BD.WTTS.Client.Plugins.Authenticator", "UI", "ViewModels", "AuthenticatorImportPageViewModel.cs"),
        })
        {
            Assert.That(HasCjkStringLiteral(File.ReadAllText(file)), Is.False,
                $"{Path.GetFileName(file)} 的字符串字面量里不得再出现硬编码中文。");
        }
    }

    [Test]
    public void WinAuthImportFailureUsesTheLineNumberResource()
    {
        var source = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Plugins.Authenticator",
            "UI", "ViewModels", "AuthenticatorImportPageViewModel.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("Strings.LocalAuth_ImportFailedLines"),
                "导入失败提示必须使用带行号占位符的资源串。");
            Assert.That(source, Does.Not.Contain("Strings.L10nAuthIdle_Text080"),
                "不得再复用与行号无关的旧文案。");
        });
    }

    [Test]
    public void ServerSideProxyTokenFailureUsesItsOwnResourceWhenSignedIn()
    {
        var source = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Plugins.Accelerator",
            "Services", "Mvvm", "ProxyService.Operate.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain(": Strings.CommunityFix_ServerProxyTokenFailed;"),
                "已登录分支必须使用专属的令牌获取失败文案。");
            Assert.That(source, Does.Not.Contain(": Strings.CommunityFix_ItemsEmpty;"),
                "已登录分支不得再复用「获取加速信息失败」类文案。");
            Assert.That(source, Does.Contain("StartProxyResultCode.IcuTestFail => Strings.CommunityFix_IcuTestFail"));
            Assert.That(source, Does.Contain("StartProxyResultCode.DeserializeReverseProxySettingsFail => Strings.CommunityFix_DeserializeSettingsFail"));
            Assert.That(source, Does.Contain("StartProxyResultCode.Exception => Strings.CommunityFix_StartProxyUnhandledException"));
        });
    }

    [Test]
    public void TheRememberChooseUndoEntryGivesVisibleFeedback()
    {
        var codeBehind = File.ReadAllText(FindRepoFile("src", "BD.WTTS.Client.Avalonia",
            "UI", "Views", "Pages", "Settings", "Settings_UI.axaml.cs"));

        Assert.Multiple(() =>
        {
            Assert.That(codeBehind, Does.Contain("MessageBox.ClearRememberChoose()"),
                "撤销入口必须仍然清空已记住的「不再提醒」。");
            Assert.That(codeBehind, Does.Contain("Toast.Show(ToastIcon.Success, Strings.RememberChooseResetSuccess);"),
                "点击后必须有可见反馈，且文案来自资源。");
        });
    }

    #endregion 源码守卫

    #region 工具

    static string FindRepoFile(params string[] relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(relativePath));
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"从测试输出目录向上找不到 {Path.Combine(relativePath)}。");
    }

    static Dictionary<string, Dictionary<string, string>> LoadResxValues()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var file in ResxFiles)
        {
            var document = XDocument.Load(FindRepoFile(file.Split('/')));
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var data in document.Root!.Elements("data"))
            {
                var name = data.Attribute("name")?.Value;
                if (name == null) continue;
                values[name] = data.Element("value")?.Value ?? string.Empty;
            }
            result[file] = values;
        }
        return result;
    }

    static bool HasCjkStringLiteral(string source)
    {
        foreach (var literal in ExtractStringLiterals(source))
        {
            if (CjkRegex.IsMatch(literal)) return true;
        }
        return false;
    }

    /// <summary>
    /// 取出源码里的字符串字面量内容（跳过行注释、块注释与字符字面量；处理转义、逐字字符串与原始字符串）
    /// </summary>
    static string[] ExtractStringLiterals(string source)
    {
        var literals = new List<string>();
        var builder = new StringBuilder();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i = Math.Min(source.Length, i + 2);
                continue;
            }

            if (c == '\'')
            {
                i++;
                while (i < source.Length && source[i] != '\'')
                {
                    if (source[i] == '\\') i++;
                    i++;
                }
                i++;
                continue;
            }

            if (c == '@' && i + 1 < source.Length && source[i + 1] == '"')
            {
                i += 2;
                while (i < source.Length)
                {
                    if (source[i] == '"')
                    {
                        if (i + 1 < source.Length && source[i + 1] == '"')
                        {
                            builder.Append('"');
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    builder.Append(source[i++]);
                }
                literals.Add(builder.ToString());
                builder.Clear();
                continue;
            }

            if (c == '"')
            {
                // 原始字符串 """…"""
                if (i + 2 < source.Length && source[i + 1] == '"' && source[i + 2] == '"')
                {
                    i += 3;
                    while (i + 2 < source.Length &&
                        !(source[i] == '"' && source[i + 1] == '"' && source[i + 2] == '"'))
                    {
                        builder.Append(source[i++]);
                    }
                    i = Math.Min(source.Length, i + 3);
                    literals.Add(builder.ToString());
                    builder.Clear();
                    continue;
                }

                i++;
                while (i < source.Length && source[i] != '"')
                {
                    if (source[i] == '\\')
                    {
                        i++;
                        if (i < source.Length) builder.Append(source[i++]);
                        continue;
                    }
                    if (source[i] == '\n') break;
                    builder.Append(source[i++]);
                }
                i++;
                literals.Add(builder.ToString());
                builder.Clear();
                continue;
            }

            i++;
        }
        return literals.ToArray();
    }

    #endregion 工具
}
