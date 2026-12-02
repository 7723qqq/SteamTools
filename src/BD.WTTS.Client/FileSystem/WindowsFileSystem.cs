#if WINDOWS

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

/// <summary>
/// <list type="bullet">
/// <item>AppData: \AppData or %LocalAppData%\Steam++</item>
/// <item>Cache: \Cache or %Tmp%\Steam++</item>
/// <item>Logs: \Logs or %Tmp%\Steam++\Logs</item>
/// </list>
/// </summary>
sealed class WindowsFileSystem : IOPath.FileSystemBase
{
    private WindowsFileSystem() => throw new NotSupportedException();

    /// <inheritdoc cref="FileSystem2.InitFileSystem"/>
    public static void InitFileSystem()
    {
        if (WindowsPlatformServiceImpl.CurrentAppIsInstallVersion)
        {
            /* 安装版将使用以下路径，但如果根目录上有文件夹则会优先使用根目录上的文件夹(从 2.7.0+ 开始)
             * Environment.SpecialFolder.LocalApplicationData
             * Path.GetTempPath()
             */
            InitFileSystemByInstallVersion();
            return;
        }
        FileSystem2.InitFileSystem();
    }

    /// <summary>
    /// 初始化文件系统，将旧目录上的文件夹复制到新的上，并使用新的
    /// </summary>
    /// <param name="destAppDataPath">新的 AppData 文件夹路径</param>
    /// <param name="destCachePath">新的 Cache 文件夹路径</param>
    /// <param name="sourceAppDataPath">旧的 AppData 文件夹路径</param>
    /// <param name="sourceCachePath">旧的 Cache 文件夹路径</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void InitFileSystemByInstallVersion()
    {
        var appDataDirectory = AppDataDirectory;
        var cacheDirectory = CacheDirectory;
        IOPath.DirCreateByNotExists(appDataDirectory);
        IOPath.DirCreateByNotExists(cacheDirectory);

        DirectoryInfo oldAppDataDirectoryInfo = new(FileSystem2.BaseDirectory.AppDataDirectory);
        if (oldAppDataDirectoryInfo.Exists)
        {
            string[] db1Files = new[]
            {
                "application.dbf",
                "application.dbf-shm",
                "application.dbf-wal",
            };
            MigrateDbFiles(oldAppDataDirectoryInfo.FullName, appDataDirectory, db1Files, WindowsPlatformServiceImpl.IsPrivilegedProcess);
            string[] db2Files = new[]
            {
                "application2.dbf",
                "application2.dbf-shm",
                "application2.dbf-wal",
            };
            MigrateDbFiles(oldAppDataDirectoryInfo.FullName, appDataDirectory, db2Files, WindowsPlatformServiceImpl.IsPrivilegedProcess);
        }

        InitFileSystem(GetAppDataDirectory, GetCacheDirectory);
        string GetAppDataDirectory() => appDataDirectory;
        string GetCacheDirectory() => cacheDirectory;
    }

    /// <summary>
    /// 将旧目录上的数据库文件复制到新的目录，校验通过后由特权进程删除旧文件
    /// </summary>
    /// <param name="oldAppData">旧的 AppData 文件夹路径</param>
    /// <param name="newAppData">新的 AppData 文件夹路径</param>
    /// <param name="dbFiles">数据库文件名，第一个为主数据库文件</param>
    /// <param name="isPrivilegedProcess">当前进程是否有权删除旧文件</param>
    internal static void MigrateDbFiles(string oldAppData, string newAppData, string[] dbFiles, bool isPrivilegedProcess)
    {
        var dbFilePath = Path.Combine(oldAppData, dbFiles[0]);
        if (!File.Exists(dbFilePath))
            return;

        var destFilePath = Path.Combine(newAppData, dbFiles[0]);
        var hashFilePath = destFilePath + "_hash.tmp";

        // 主进程将数据库文件复制到当前存储目录，并标记
        if (!File.Exists(destFilePath))
        {
            // Hash 文件存在但目标库缺失说明上次复制被中断（磁盘满 / IO 错误 / 进程被杀），
            // 删掉陈旧标记后重做，否则迁移会永久卡住：应用在新目录建空库启动，用户数据永远留在旧目录
            if (File.Exists(hashFilePath))
                IOPath.FileTryDelete(hashFilePath);

            // 复制文件并记录 Hash
            var hash = CalcHashData(dbFilePath);
            File.WriteAllBytes(hashFilePath, hash);
            File.Copy(dbFilePath, destFilePath, true);
            for (var i = 1; i < dbFiles.Length; i++)
            {
                // -shm / -wal 只在数据库连接打开时存在，缺失时不能中断启动
                IOPath.CopyFile(Path.Combine(oldAppData, dbFiles[i]), Path.Combine(newAppData, dbFiles[i]), true);
            }
        }

        if (isPrivilegedProcess && File.Exists(hashFilePath) && File.Exists(destFilePath))
        {
            // 只有新目录上的文件与记录的 Hash 一致时才删除旧文件，复制中断时保留旧文件
            var hash = CalcHashData(destFilePath);
            if (hash.Length > 0 && hash.SequenceEqual(File.ReadAllBytes(hashFilePath)))
            {
                foreach (var item in dbFiles)
                {
                    IOPath.FileTryDelete(Path.Combine(oldAppData, item));
                }
                IOPath.FileTryDelete(hashFilePath);
            }
        }

        static byte[] CalcHashData(string path)
        {
            using var fs = IOPath.OpenRead(path);
            var hashData = fs == null ? Array.Empty<byte>() : Hashs.ByteArray.SHA384(fs);
            return hashData;
        }
    }

    internal static string AppDataDirectory
    {
        get
        {
            var value = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(value, Constants.HARDCODED_APP_NAME);
        }
    }

    static string CacheDirectory
    {
        get
        {
            var value = Path.GetTempPath();
            return Path.Combine(value, Constants.HARDCODED_APP_NAME);
        }
    }
}
#endif