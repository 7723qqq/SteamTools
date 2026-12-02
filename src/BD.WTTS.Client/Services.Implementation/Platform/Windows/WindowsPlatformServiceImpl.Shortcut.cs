#if WINDOWS
using BD.WTTS.Helpers;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class WindowsPlatformServiceImpl
{
    /// <summary>
    /// 创建快捷方式
    /// </summary>
    /// <param name="pathLink">快捷方式的保存路径</param>
    /// <param name="targetPath">快捷方式的目标路径</param>
    /// <param name="arguments">参数</param>
    /// <param name="description">快捷键描述</param>
    /// <param name="hotkey">设置快捷键</param>
    /// <param name="iconLocation">快捷键方式图标路径</param>
    /// <param name="workingDirectory">应用程序工作目录</param>
    public static void CreateShortcut(
        string pathLink,
        string targetPath,
        string? arguments = null,
        string? description = null,
        string? hotkey = null,
        string? iconLocation = null,
        string? workingDirectory = null)
    {
        try
        {
            CreateShortcutCore(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
        }
        catch (Exception)
        {
            // pathLink 存在 emoji 字符时无法创建快捷方式，需要先创建临时文件再移动
            var dirPath = Path.GetDirectoryName(pathLink);
            if (dirPath == null)
            {
                throw;
            }
            // GetTempFileName 返回绝对路径，Path.Combine 的结果即临时目录中的 .lnk
            var tempFilePath = Path.GetTempFileName();
            var pathLink2 = Path.Combine(dirPath, $"{tempFilePath}.lnk");
            try
            {
                CreateShortcutCore(pathLink2, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
                System.IO.File.Move(pathLink2, pathLink, true);
                // 回退路径已成功创建快捷方式，不能再抛出原始异常，否则调用方会对已创建的快捷方式报错
                return;
            }
            finally
            {
                // 清理 GetTempFileName 产生的 0 字节文件，以及创建/移动失败时残留的临时 .lnk
                IOPath.FileTryDelete(tempFilePath);
                IOPath.FileTryDelete(pathLink2);
            }
        }
    }

    static void CreateShortcutCore(
        string pathLink,
        string targetPath,
        string? arguments = null,
        string? description = null,
        string? hotkey = null,
        string? iconLocation = null,
        string? workingDirectory = null)
    {
        WindowsShellShortcut.Create(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
    }

    void IPCPlatformService.CreateShortcut(
        string pathLink,
        string targetPath,
        string? arguments,
        string? description,
        string? hotkey,
        string? iconLocation,
        string? workingDirectory)
    {
        CreateShortcut(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
    }
}
#endif