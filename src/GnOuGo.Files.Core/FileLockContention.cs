namespace GnOuGo.Files.Core;

/// <summary>Recognizes an occupied exclusive file lease while preserving unrelated I/O errors.</summary>
public static class FileLockContention
{
    public static bool IsBusy(IOException error)
    {
        // FileShare.None uses flock on Unix. Darwin reports EWOULDBLOCK as 35.
        var code = error.HResult & 0xffff;
        if (OperatingSystem.IsWindows()) return code is 32 or 33;
        return code == (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD() ? 35 : 11);
    }
}
