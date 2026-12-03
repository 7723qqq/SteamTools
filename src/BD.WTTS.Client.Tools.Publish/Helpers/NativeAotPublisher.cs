using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BD.WTTS.Client.Tools.Publish.Helpers;

static class NativeAotPublisher
{
    const string Accelerator = "modules/Accelerator/Steam++.Accelerator.exe";

    const string AotInstallerScript = "packaging/watt-toolkit-aot.nsi";

    /// <summary>
    /// Native AOT 打包入口（7z / EXE 安装包 / MSIX）。
    /// <para>
    /// 当前状态：<b>本方法没有任何调用方</b>。它唯一的调用方 <c>Commands/INativeAotPublishCommand.cs</c>
    /// 与 EXE 安装包脚本 <c>packaging/watt-toolkit-aot.nsi</c> 都在上游提交 786442b
    /// （✨ 统一 JIT 和 Native AOT 发布与安装流程）中被删除，现行安装包改由 <see cref="NsisInstaller"/> 生成。
    /// 因此 <c>exe</c> 分支今天不可达；这里保留代码，但 <see cref="BuildInstaller"/> 会先校验脚本存在，
    /// 不会把不存在的路径交给 makensis。是否连同本方法一起移除，需发布流程负责人决定。
    /// </para>
    /// </summary>
    internal static void Publish(string[] rids, string[] formats, string? output, string? makensis, string? thumbprint)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Native AOT EXE, 7z and MSIX packaging runs on Windows. Use build/publish-native.ps1 on Linux or macOS.");
        if (rids.Length == 0 || rids.Any(rid => rid is not ("win-x64" or "win-arm64")))
            throw new ArgumentException("Specify win-x64 or win-arm64 for --rids.");
        if (formats.Length == 0 || formats.Any(format => format is not ("7z" or "exe" or "msix")))
            throw new ArgumentException("Specify 7z, exe or msix for --formats.");

        bool archive = formats.Contains("7z"), installer = formats.Contains("exe"), msix = formats.Contains("msix");
        var root = ProjectUtils.ProjPath;
        if (string.IsNullOrEmpty(root))
            throw new DirectoryNotFoundException("Run the publish tool from its SteamTools checkout.");
        var outputRoot = Path.GetFullPath(output ?? "build/publish/aot-packages", root);
        var nsis = installer ? ResolveMakeNsis(makensis) : null;
        var publisher = thumbprint is not null && (installer || msix) ? GetSigningPublisher(thumbprint) : null;
        var runId = $"{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";

        foreach (var rid in rids.Distinct(StringComparer.Ordinal))
        {
            var ridRoot = Path.Combine(outputRoot, rid);
            var work = Directory.CreateDirectory(Path.Combine(ridRoot, $".staging-{runId}")).FullName;
            var release = Directory.CreateDirectory(Path.Combine(work, "release")).FullName;
            var payload = Path.Combine(work, "payload");
            try
            {
                RunPublishScript(rid, payload);
                var files = ReadPayload(root, payload, rid);
                var stem = $"Steam++_v{AssemblyInfo.InformationalVersion}_{rid.Replace('-', '_')}_aot";
                if (archive)
                    ICompressedPackageCommand.CreateSevenZipPack(Path.Combine(release, stem + ".7z"), files);
                if (installer)
                {
                    var setup = Path.Combine(release, stem + "_setup.exe");
                    BuildInstaller(nsis!, root, work, setup, rid, files);
                    if (publisher is not null)
                        MSIXHelper.SignTool.SignWithThumbprint(setup, thumbprint!);
                }
                if (msix)
                {
                    var package = Path.Combine(release, stem + ".msix");
                    BuildMsix(work, package, rid, files, publisher);
                    if (publisher is not null)
                        MSIXHelper.SignTool.SignWithThumbprint(package, thumbprint!);
                    else
                        Console.WriteLine("MSIX is unsigned. Sign it with a certificate trusted by the target device before installing.");
                }

                using (var hashes = File.CreateText(Path.Combine(release, "SHA256SUMS.txt")))
                {
                    foreach (var file in Directory.EnumerateFiles(release).Where(file => Path.GetFileName(file) != "SHA256SUMS.txt").Order(StringComparer.Ordinal))
                        hashes.WriteLine($"{GetSha256(file)}  {Path.GetFileName(file)}");
                }
                var destination = Path.Combine(ridRoot, runId);
                Directory.Move(release, destination);
                Console.WriteLine($"Native AOT packages ({rid}): {destination}");
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"Could not remove packaging staging directory {work}: {ex.Message}");
                }
            }
        }
    }

    static AppPublishFileInfo[] ReadPayload(string root, string directory, string rid)
    {
        var paths = Directory.EnumerateFiles(directory, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        }).ToDictionary(path => Path.GetRelativePath(directory, path).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
        // Keep the state key in sync with build/publish-native.ps1.
        var stateKey = NativePackageStateKey.Compute(directory, rid);
        var manifestPath = Path.Combine(root, "build", "artifacts", "native", rid, "package-state", $"{stateKey}.json");
        if (!File.Exists(manifestPath) || (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Native AOT payload manifest is missing or not a regular file: {manifestPath}");

        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var info = manifest.RootElement;
        if (info.GetProperty("Schema").GetInt32() != 1 || info.GetProperty("RuntimeIdentifier").GetString() != rid ||
            !paths.ContainsKey("Steam++.exe") || !paths.ContainsKey(Accelerator) || !paths.ContainsKey($"native/{rid}/e_sqlite3.dll"))
            throw new InvalidDataException($"Incomplete or incompatible Native AOT payload for {rid}.");

        var entries = info.GetProperty("Files");
        var files = new AppPublishFileInfo[entries.GetArrayLength()];
        int i = 0;
        foreach (var entry in entries.EnumerateArray())
        {
            var name = entry.GetProperty("Path").GetString();
            if (name is null || !paths.Remove(name, out var path) ||
                !string.Equals(GetSha256(path), entry.GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Native AOT payload file is missing or changed: {name}");
            files[i++] = new() { FilePath = path, RelativePath = name };
        }
        if (paths.Count != 0)
            throw new InvalidDataException("Unexpected files in the Native AOT payload.");
        return files;
    }

    static string GetSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static string ResolveMakeNsis(string? explicitPath)
    {
        if (explicitPath is not null)
        {
            var fullPath = Path.GetFullPath(explicitPath);
            if (File.Exists(fullPath))
                return fullPath;
            throw new FileNotFoundException("MakeNSIS executable does not exist.", fullPath);
        }

        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            var path = Path.Combine(Environment.GetFolderPath(folder), "NSIS", "makensis.exe");
            if (File.Exists(path))
                return path;
        }
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Path.IsPathFullyQualified(folder))
            {
                var path = Path.Combine(folder, "makensis.exe");
                if (File.Exists(path))
                    return path;
            }
        }
        throw new FileNotFoundException("Install NSIS or pass --makensis <path to makensis.exe> to build an EXE installer.");
    }

    static string GetSigningPublisher(string thumbprint)
    {
        string? publisher = null;
        MSIXHelper.SignTool.WithSigningCertificate(thumbprint, certificate => publisher = certificate.Subject);
        return publisher!;
    }

    static void BuildInstaller(string makensis, string root, string work, string output, string rid, AppPublishFileInfo[] files)
    {
        // 先校验安装包脚本存在，绝不把不存在的路径交给 makensis（见 ResolveAotInstallerScript）。
        var script = ResolveAotInstallerScript(root);

        static string Encode(string path) => path.Replace("$", "$$", StringComparison.Ordinal);
        using (var include = new StreamWriter(Path.Combine(work, "payload.nsh"), false, new UTF8Encoding(true)))
        {
            include.WriteLine("!macro InstallPayload");
            foreach (var file in files)
            {
                var path = Encode(file.RelativePath.Replace('/', '\\'));
                var folder = Path.GetDirectoryName(path);
                include.WriteLine(string.IsNullOrEmpty(folder) ? "SetOutPath \"$INSTDIR\"" : $"SetOutPath \"$INSTDIR\\{folder}\"");
                include.WriteLine($"File \"payload\\{path}\"");
            }
            include.WriteLine("!macroend");
            include.WriteLine("!macro UninstallPayload");
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var path = Encode(file.RelativePath.Replace('/', '\\'));
                include.WriteLine($"Delete \"$INSTDIR\\{path}\"");
                for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
                    folders.Add(folder);
            }
            foreach (var folder in folders.OrderByDescending(path => path.Length).ThenBy(path => path, StringComparer.Ordinal))
                include.WriteLine($"RMDir \"$INSTDIR\\{folder}\"");
            include.WriteLine("!macroend");
        }
        Run(makensis, work, "/NOCD", "/NOCONFIG", "/INPUTCHARSET", "UTF8", "/V2", "/WX",
            $"/DAPP_VERSION={AssemblyInfo.FileVersion}", $"/DAPP_ARCH={rid[4..]}", $"/DOUTPUT={Path.GetRelativePath(work, output)}",
            script);
    }

    /// <summary>
    /// 解析并校验 Native AOT 的 NSIS 安装包脚本。
    /// <para>
    /// 该脚本已在上游提交 786442b 中删除，所以这里必然抛出 <see cref="FileNotFoundException"/>。
    /// 保留这段代码而不是删除 <see cref="Publish"/>：上游在同一提交里只删了脚本与调用方，
    /// 显式保留 <see cref="Publish"/>，是否移除属于发布流程负责人的决定。
    /// </para>
    /// <para>
    /// 仓库里现存的 <c>packaging/nsis/SteamPP_setup.nsi</c> <b>不能</b>替代它：那份脚本从不
    /// <c>!include payload.nsh</c>（本方法生成的 <c>InstallPayload</c> / <c>UninstallPayload</c> 宏会被整份忽略）、
    /// 要求 <c>/DPUBLISH_DIR</c>（缺失时 <c>!error</c>）与 <c>/DOUTFILE</c>（而非本方法传的 <c>/DOUTPUT</c>），
    /// 也不认 <c>/DAPP_ARCH</c>。改指向它只会把死引用换成必然失败的调用。
    /// </para>
    /// </summary>
    static string ResolveAotInstallerScript(string root)
    {
        var script = Path.Combine(root, AotInstallerScript);
        if (!File.Exists(script))
            throw new FileNotFoundException(
                $"缺少 Native AOT 安装包脚本 {script}。" +
                $"该脚本与它唯一的调用方 Commands/INativeAotPublishCommand.cs 已在提交 786442b（统一 JIT 和 Native AOT 发布与安装流程）中删除，" +
                $"当前安装包由 Helpers/NsisInstaller.cs 生成，且 NativeAotPublisher.Publish 目前没有调用方。" +
                $"若要恢复 EXE 安装包，请先从 git 历史取回该脚本并重新接线 Publish。",
                script);
        return script;
    }

    static void BuildMsix(string work, string output, string rid, AppPublishFileInfo[] files, string? publisher)
    {
        return;
        //var metadata = Directory.CreateDirectory(Path.Combine(work, "msix")).FullName;
        //var architecture = rid == "win-arm64" ? Architecture.Arm64 : Architecture.X64;
        //MSIXHelper.MakeAppx.GenerateAppxManifestXml(metadata, AssemblyInfo.FileVersion, architecture, publisher);
        //MSIXHelper.MakePri.Start(metadata);
        //var mapping = Path.Combine(work, "msix-files.txt");
        //using (var writer = new StreamWriter(mapping, false, Encoding.Unicode))
        //{
        //    writer.WriteLine("[Files]");
        //    foreach (var file in files)
        //        writer.WriteLine($"\"{file.FilePath}\" \"{file.RelativePath.Replace('/', '\\')}\"");
        //    foreach (var file in Directory.EnumerateFiles(metadata, "*", SearchOption.AllDirectories))
        //        writer.WriteLine($"\"{file}\" \"{Path.GetRelativePath(metadata, file)}\"");
        //}
        //MSIXHelper.MakeAppx.PackMapped(output, mapping);
    }

    internal static void RunPublishScript(string rid, string directory)
    {
        var root = ProjectUtils.ProjPath;
        if (string.IsNullOrEmpty(root))
            throw new DirectoryNotFoundException("Run the publish tool from its SteamTools checkout.");

        string[] arguments =
        [
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root, "build", "publish-native.ps1"), "-RuntimeIdentifier", rid, "-OutputDirectory", directory,
        ];

        if (!OperatingSystem.IsWindows())
        {
            Run("pwsh", root, arguments);
            return;
        }

        try
        {
            Run("pwsh.exe", root, arguments);
            return;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) // File or path not found.
        {
            // Visual Studio can inherit a PATH from before PowerShell 7 was installed.
        }

        var programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ??
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var powerShell7 = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
        if (File.Exists(powerShell7))
        {
            Run(powerShell7, root, arguments);
            return;
        }

        // Sysnative bypasses WOW64 redirection because this script needs a 64-bit shell.
        var systemDirectory = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative")
            : Environment.GetFolderPath(Environment.SpecialFolder.System);
        var windowsPowerShell = Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        Run(windowsPowerShell, root, arguments);
    }

    internal static void Run(string executable, string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        ProcessHelper.StartAndWaitForExit(start);
    }
}
