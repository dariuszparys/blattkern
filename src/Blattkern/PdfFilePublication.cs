using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Blattkern;

internal static class PdfFilePublication
{
    // The .NET 10 Unix File.Move implementation can check the destination and then rename.
    // Ask the filesystem to test for an existing name and publish in the same operation.
    internal static void Publish(string temporary, string destination)
    {
        int result;
        if (OperatingSystem.IsMacOS())
            result = RenameExclusiveMac(temporary, destination, RenameExcl);
        else if (OperatingSystem.IsLinux())
            result = RenameExclusiveLinux(AtFdcwd, temporary, AtFdcwd, destination, RenameNoReplace);
        else
        {
            File.Move(temporary, destination, overwrite: false);
            return;
        }
        if (result != 0)
        {
            var cause = new Win32Exception(Marshal.GetLastPInvokeError());
            throw new IOException($"Could not publish PDF to '{destination}': {cause.Message}", cause);
        }
    }

    private const uint RenameExcl = 0x4;
    private const uint RenameNoReplace = 1;
    private const int AtFdcwd = -100;

    [DllImport("libc", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int RenameExclusiveMac([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameExclusiveLinux(int sourceDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        int destinationDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);
}
