namespace BD.WTTS;

#if WINDOWS
public static partial class HandleWindowExtensions
{
    public static bool IsHasProcessExits(this NativeWindowModel window)
    {
        if (window?.Process?.HasExited == false)
        {
            // Process.GetCurrentProcess() 每次调用都会新建一个持有进程句柄的 Process 对象，必须释放，
            // 否则每次窗口操作都会泄漏一个句柄
            using var currentProcess = Process.GetCurrentProcess();
            if (window.Name != currentProcess.ProcessName)
            {
                return false;
            }
        }
        return true;
    }

    public static void Kill(this NativeWindowModel window)
    {
        if (!window.IsHasProcessExits())
        {
            window.Process?.Kill();
        }
    }
}
#endif
