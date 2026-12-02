using BD.WTTS;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 账号名会被用作登录缓存目录名，并在删除账号时被递归删除，
/// 这里锁定"账号名只能是单个安全目录名"的判定，防止路径穿越回归。
/// </summary>
public sealed class GM12AccountNameHelperTest
{
    [TestCase("account")]
    [TestCase("my account")]
    [TestCase("账号")]
    [TestCase("user.name")]
    [TestCase("a-b_c")]
    [TestCase("...leading")]
    public void SafeAccountNamesAreAccepted(string name)
        => Assert.That(AccountNameHelper.IsSafeAccountName(name), Is.True, name);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase(".")]
    [TestCase("..")]
    [TestCase("../evil")]
    [TestCase("..\\evil")]
    [TestCase("a/b")]
    [TestCase("a\\b")]
    [TestCase("C:\\Windows")]
    [TestCase("C:evil")]
    [TestCase("\\\\server\\share")]
    [TestCase("ids.json")]
    [TestCase("IDS.JSON")]
    [TestCase("name.")]
    [TestCase("name ")]
    public void UnsafeAccountNamesAreRejected(string? name)
        => Assert.That(AccountNameHelper.IsSafeAccountName(name), Is.False, name ?? "<null>");

    [Test]
    public void WindowsIllegalFileNameCharactersAreRejected()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("仅 Windows 的非法文件名字符集包含这些字符");

        foreach (var name in new[] { "bad*name", "bad?name", "bad\"name", "bad<name", "bad>name", "bad|name" })
            Assert.That(AccountNameHelper.IsSafeAccountName(name), Is.False, name);
    }

    [Test]
    public void CachePathStaysUnderTheCacheRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "gm12-login-cache");

        Assert.Multiple(() =>
        {
            Assert.That(AccountNameHelper.TryGetAccountCachePath(root, "account", out var path), Is.True);
            Assert.That(Path.GetFullPath(path), Is.EqualTo(Path.GetFullPath(Path.Combine(root, "account"))));
        });

        // 这些名字在修复前会被 Path.Combine 直接拼到缓存根目录之外，删除账号时会递归删除用户目录
        foreach (var name in new[] { "..\\..\\Windows", "..", "C:\\Windows", "/etc", "a\\b" })
        {
            Assert.That(AccountNameHelper.TryGetAccountCachePath(root, name, out var escaped), Is.False, name);
            Assert.That(escaped, Is.Empty, name);
        }

        Assert.Multiple(() =>
        {
            Assert.That(AccountNameHelper.TryGetAccountCachePath(root, null, out _), Is.False);
            Assert.That(AccountNameHelper.TryGetAccountCachePath(root, " ", out _), Is.False);
            Assert.That(AccountNameHelper.TryGetAccountCachePath(null, "account", out _), Is.False);
            Assert.That(AccountNameHelper.TryGetAccountCachePath(string.Empty, "account", out _), Is.False);
        });
    }
}
