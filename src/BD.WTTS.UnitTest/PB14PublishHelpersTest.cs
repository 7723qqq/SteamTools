using BD.WTTS.Client.Tools.Publish.Helpers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace BD.WTTS.UnitTest;

/// <summary>
/// 发布工具辅助类的回归测试
/// </summary>
public sealed class PB14PublishHelpersTest
{
    static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pb14-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// 同一个流连续计算两个哈希值时，第二个哈希值不能是空数据的哈希值
    /// </summary>
    [Test]
    public void ComputeFileHashesHashesTheWholeFileForBothAlgorithms()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = Encoding.UTF8.GetBytes("Watt Toolkit publish archive payload");
            var filePath = Path.Combine(directory, "package.7z");
            File.WriteAllBytes(filePath, bytes);

            var (sha256, sha384) = PublishFileHashHelper.ComputeFileHashes(filePath);

            Assert.Multiple(() =>
            {
                Assert.That(sha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(bytes))).IgnoreCase);
                Assert.That(sha384, Is.EqualTo(Convert.ToHexString(SHA384.HashData(bytes))).IgnoreCase);
                // 修复前 SHA256 是在流读到结尾之后计算的，得到的是空数据的哈希值
                Assert.That(sha256, Is.Not.EqualTo(Convert.ToHexString(SHA256.HashData([]))).IgnoreCase);
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public void ComputeFileHashesHandlesEmptyFile()
    {
        var directory = CreateTempDirectory();
        try
        {
            var filePath = Path.Combine(directory, "empty.bin");
            File.WriteAllBytes(filePath, []);

            var (sha256, sha384) = PublishFileHashHelper.ComputeFileHashes(filePath);

            Assert.Multiple(() =>
            {
                Assert.That(sha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData([]))).IgnoreCase);
                Assert.That(sha384, Is.EqualTo(Convert.ToHexString(SHA384.HashData([]))).IgnoreCase);
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// 状态键必须与 build/publish-native.ps1 的 Get-PackageStatePath 一致：
    /// 只有 Windows 才大写化包路径
    /// </summary>
    [Test]
    public void NativePackageStateKeyUppercasesOnlyForWindows()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "wtts", "Publish", "native", "linux-x64"));
        var canonical = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        Assert.Multiple(() =>
        {
            Assert.That(NativePackageStateKey.Compute(directory, "linux-x64"),
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))));
            Assert.That(NativePackageStateKey.Compute(directory, "win-x64"),
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToUpperInvariant())))));
        });
    }

    /// <summary>
    /// Windows 上只有大小写不同的两个包目录是同一个目录，Linux 与 macOS 上是两个目录
    /// </summary>
    [Test]
    public void NativePackageStateKeyDistinguishesCaseOnlyOnNonWindows()
    {
        const string lower = "/srv/watt/publish/native/linux-x64";
        const string upper = "/SRV/WATT/PUBLISH/NATIVE/LINUX-X64";

        Assert.Multiple(() =>
        {
            Assert.That(NativePackageStateKey.Compute(lower, "linux-x64"),
                Is.Not.EqualTo(NativePackageStateKey.Compute(upper, "linux-x64")));
            Assert.That(NativePackageStateKey.Compute(lower, "win-x64"),
                Is.EqualTo(NativePackageStateKey.Compute(upper, "win-x64")));
        });
    }

    /// <summary>
    /// 取最新时间戳时必须先比较日期再比较时间
    /// </summary>
    [Test]
    public void GetLatestTimestampComparesDateBeforeTime()
    {
        string[] directoryNames =
        [
            "[Release] Steam++_v2.9.0_win_x64_231203_2359590000000",
            "[Release] Steam++_v2.9.0_win_x64_231204_0000010000000",
        ];

        Assert.That(PublishTimestampResolver.GetLatest(directoryNames), Is.EqualTo("231204_0000010000000"));
    }

    /// <summary>
    /// 时间戳必须原样返回，日期或时间以 0 开头时不能被解析后的数值替换
    /// </summary>
    [Test]
    public void GetLatestTimestampKeepsLeadingZeros()
    {
        string[] directoryNames =
        [
            "[Release] Steam++_v2.9.0_win_x64_031203_0000010000000",
        ];

        Assert.That(PublishTimestampResolver.GetLatest(directoryNames), Is.EqualTo("031203_0000010000000"));
    }

    [Test]
    public void GetLatestTimestampIgnoresNamesWithoutATimestamp()
    {
        string[] directoryNames =
        [
            "FrameworkDependent",
            "[Release] Steam++_v2.9.0_win_x64",
            "[Release] Steam++_v2.9.0_win_x64_231203_1234567890123",
            "[Release] Steam++_v2.9.0_win_x64_notadate_notatime",
        ];

        Assert.Multiple(() =>
        {
            Assert.That(PublishTimestampResolver.GetLatest(directoryNames), Is.EqualTo("231203_1234567890123"));
            Assert.That(PublishTimestampResolver.GetLatest(["FrameworkDependent"]), Is.Null);
            Assert.That(PublishTimestampResolver.GetLatest([]), Is.Null);
        });
    }

    static ProcessStartInfo CreateExitProcess(int exitCode)
    {
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh")
        {
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        psi.ArgumentList.Add($"exit {exitCode}");
        return psi;
    }

    [Test]
    public void StartAndWaitForExitThrowsOnNonZeroExitCode()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => ProcessHelper.StartAndWaitForExit(CreateExitProcess(0)), Throws.Nothing);
            Assert.That(() => ProcessHelper.StartAndWaitForExit(CreateExitProcess(3)), Throws.TypeOf<AggregateException>());
            Assert.That(() => ProcessHelper.StartAndWaitForExit(CreateExitProcess(3), ignoreExitCode: true), Throws.Nothing);
        });
    }

    /// <summary>
    /// 发布包文件名只能由发布目录名生成，父目录里的 '-' 不能被替换成 '_'，
    /// 否则输出路径会指向一个不存在的目录
    /// </summary>
    [Test]
    public void PackPathIsBuiltFromTheLeafDirectoryName()
    {
        var publishRoot = Path.Combine(Path.GetTempPath(), "SteamTools-develop", "src", "BD.WTTS.Client.Avalonia.App", "bin", "Release", "Publish");
        var scdDirectory = Path.Combine(publishRoot, "win-x64");
        var fdeDirectory = Path.Combine(publishRoot, "FrameworkDependent", "win-x64");
        var trademark = AssemblyInfo.Trademark.Replace(" ", "_");

        var scd = PublishPackagePath.GetPackPath(scdDirectory, DeploymentMode.SCD, ".7z");
        var fde = PublishPackagePath.GetPackPath(fdeDirectory, DeploymentMode.FDE, ".7z");

        Assert.Multiple(() =>
        {
            Assert.That(scd, Is.EqualTo(Path.Combine(scdDirectory, "..", $"{trademark}_with_runtime_v{AssemblyInfo.Version}_win_x64.7z")));
            Assert.That(fde, Is.EqualTo(Path.Combine(fdeDirectory, "..", "..", $"{trademark}_v{AssemblyInfo.Version}_win_x64.7z")));
            Assert.That(scd, Does.Not.Contain("SteamTools_develop"));
            Assert.That(fde, Does.Not.Contain("SteamTools_develop"));
        });
    }

    /// <summary>
    /// macOS 的目录名在文件名里写成 macos_*
    /// </summary>
    [Test]
    public void PackFileNameRewritesTheMacOsRid()
    {
        var trademark = AssemblyInfo.Trademark.Replace(" ", "_");

        Assert.That(PublishPackagePath.GetFileName(Path.Combine("publish", "osx-arm64"), DeploymentMode.SCD, ".dmg"),
            Is.EqualTo($"{trademark}_with_runtime_v{AssemblyInfo.Version}_macos_arm64.dmg"));
    }
}
