// ReSharper disable once CheckNamespace
namespace BD.WTTS;

/// <summary>
/// 新版本破坏性更改迁移
/// </summary>
public static class Migrations
{
    public const string DirName_Scripts = "Scripts";
    public const string DirName_BuildScripts = "BuildScripts";

    static Version? PreviousVersion { get; } = Version.TryParse(VersionTracking2.PreviousVersion, out var value) ? value : null;

    /// <summary>
    /// 开始迁移(在 DI 初始化完毕后调用)
    /// </summary>
    public static void Up()
    {
        // 可以删除 /AppData/application2.dbf 表 0984415E 使此 if 返回 True
        // 目前此数据库中仅有这一张表，所以可以直接删除文件，但之后可能会新增新表
        if (VersionTracking2.IsFirstLaunchForCurrentVersion) // 当前版本号第一次启动
        {
            if (PreviousVersion != null) // 上一次运行的版本小于 2.6.2 时将执行以下迁移
            {
                if (PreviousVersion < new Version(2, 6, 2))
                {
                    try
                    {
                        var cacheScript = Path.Combine(IOPath.CacheDirectory, DirName_Scripts);
                        if (Directory.Exists(cacheScript))
                            Directory.Delete(cacheScript, true);
                    }
                    catch (Exception e)
                    {
                        Log.Error(nameof(Migrations), e, "RemoveJSCache");
                    }
                }

                if (OperatingSystem.IsWindows() &&
                    !DesktopBridge.IsRunningAsUwp &&
                    PreviousVersion < new Version(2, 7, 3)) // 上一次运行的版本小于 2.7.3 时将执行以下迁移
                {
                    try
                    {
                        var binPath = Path.Combine(AppContext.BaseDirectory, "Bin");
                        if (Directory.Exists(binPath))
                            Directory.Delete(binPath, true);
                    }
                    catch (Exception e)
                    {
                        Log.Error(nameof(Migrations), e, "RemovebinPath");
                    }
                }

                // 上一次运行的版本小于 3.0.0 时将执行以下迁移
                var v_3_0_rc1 = new Version(3, 0, 0);
                if (IApplication.IsDesktop() && PreviousVersion < v_3_0_rc1)
                {
                    MoveDirByScripts(IOPath.AppDataDirectory);
                    MoveDirByScripts(IOPath.CacheDirectory, DirName_BuildScripts);
                }

                var v_3_0_rc2 = new Version(3, 0, 207);
                if (IApplication.IsDesktop() && PreviousVersion < v_3_0_rc2)
                {
                    MoveAccelerator();
                }

                //var v_3_0_rc4 = new Version(3, 0, 407);
                //if (IApplication.IsDesktop() && PreviousVersion < v_3_0_rc4)
                //{
                //    ClearScriptFile();
                //}
            }
        }
    }

    static void ClearScriptFile()
    {
        var scriptDirectory = Path.Combine(IOPath.AppDataDirectory, AssemblyInfo.Plugins, AssemblyInfo.Accelerator, DirName_Scripts);
        Directory.Delete(scriptDirectory, true);
        var scriptCacheDirectory = Path.Combine(IOPath.CacheDirectory, AssemblyInfo.Plugins, AssemblyInfo.Accelerator, DirName_BuildScripts);
        Directory.Delete(scriptCacheDirectory, true);
    }

    static void MoveDirByScripts(string rootPath, string? newDirName = null)
    {
        try
        {
            var newPath = Path.Combine(rootPath,
                AssemblyInfo.Plugins,
                AssemblyInfo.Accelerator,
                newDirName ?? DirName_Scripts);
            var dir = new DirectoryInfo(newPath);
            if (!dir.Exists)
            {
                var oldPath = Path.Combine(rootPath, DirName_Scripts);
                if (Directory.Exists(oldPath))
                {
                    //创建至父级目录
                    dir.Parent?.Create();
                    Directory.Move(oldPath, newPath);
                }
            }
        }
        catch (Exception e)
        {
            Log.Error(nameof(Migrations), e,
                "MoveDirByScriptsFail, rootPath: {rootPath}", rootPath);
        }
    }

    static void MoveAccelerator()
    {
        try
        {
            var certFileNames = new[]
            {
                "SteamTools.Certificate.cer",
                "SteamTools.Certificate.pfx",
            };
            var certFiles = certFileNames.Select(x =>
                Path.Combine(IOPath.AppDataDirectory, x)).ToArray();
            var certNewFiles = certFileNames.Select(x =>
                Path.Combine(IOPath.AppDataDirectory, "Plugins", "Accelerator", x)).ToArray();
            MoveCertificateFiles(certFiles, certNewFiles);

            var localAccelerateFilePath = Path.Combine(IOPath.AppDataDirectory, "LOCAL_ACCELERATE.json");

            try
            {
                File.Delete(localAccelerateFilePath);
            }
            catch
            {

            }
        }
        catch (Exception e)
        {
            Log.Error(nameof(Migrations), e, "MoveAcceleratorFail");
        }
    }

    /// <summary>
    /// 迁移证书文件到新位置，仅在对应目标文件已存在时删除源文件，迁移失败不得丢失证书
    /// </summary>
    /// <param name="certFiles">旧位置的证书文件路径</param>
    /// <param name="certNewFiles">新位置的证书文件路径，与 <paramref name="certFiles"/> 一一对应</param>
    internal static void MoveCertificateFiles(string[] certFiles, string[] certNewFiles)
    {
        // 源文件不完整时不迁移也不删除，否则会丢失仅存的证书
        if (!certFiles.All(File.Exists))
            return;

        if (!certNewFiles.All(File.Exists))
        {
            var baseDir = Path.GetDirectoryName(certNewFiles[0]);
            if (baseDir != null)
                IOPath.DirCreateByNotExists(baseDir);
            for (int i = 0; i < certNewFiles.Length; i++)
            {
                try
                {
                    File.Move(certFiles[i], certNewFiles[i]);
                }
                catch (Exception e)
                {
                    // 移动失败必须保留源文件，目标文件缺失时下面的删除会被跳过
                    Log.Error(nameof(Migrations), e,
                        "MoveAcceleratorCertificateFail, file: {file}", certFiles[i]);
                }
            }
        }

        for (int i = 0; i < certFiles.Length; i++)
        {
            // 目标文件不存在说明迁移失败，保留源文件以免证书丢失
            if (!File.Exists(certNewFiles[i]))
                continue;
            try
            {
                File.Delete(certFiles[i]);
            }
            catch (Exception e)
            {
                Log.Error(nameof(Migrations), e,
                    "DeleteAcceleratorCertificateFail, file: {file}", certFiles[i]);
            }
        }
    }
}