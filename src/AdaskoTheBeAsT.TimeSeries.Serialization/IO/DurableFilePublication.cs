using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

#pragma warning disable SCS0018, SEC0116 // Same-directory paths derive from the caller's storage base path.
internal static class DurableFilePublication
{
    internal static void Replace(string source, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            // Replace-existing plus write-through makes the rename durable.
            if (!NativeMethods.MoveFileEx(source, target, 0x1 | 0x8))
            {
                throw new IOException("Durable file publication failed.", new Win32Exception(Marshal.GetLastPInvokeError()));
            }
        }
        else
        {
            File.Move(source, target, overwrite: true);
            SyncDirectory(target);
        }
    }

    internal static void SyncDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new IOException($"Cannot determine parent directory for '{path}'.");
        var openFlags = GetDirectoryOpenFlags();
        var descriptor = NativeMethods.OpenDirectory(directory, openFlags);
        if (descriptor < 0)
        {
            throw new IOException("Cannot open parent directory for synchronization.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                const int fullSyncCommand = 51; // F_FULLFSYNC on macOS
                if (NativeMethods.FileControl(descriptor, fullSyncCommand) == 0)
                {
                    return;
                }
            }

            if (NativeMethods.SyncDescriptor(descriptor) != 0)
            {
                throw new IOException("Parent directory synchronization failed.", new Win32Exception(Marshal.GetLastPInvokeError()));
            }
        }
        finally
        {
            _ = NativeMethods.CloseDescriptor(descriptor);
        }
    }

    private static int GetDirectoryOpenFlags()
    {
        if (OperatingSystem.IsLinux())
        {
            return 0x80000; // O_RDONLY | O_CLOEXEC on Linux
        }

        if (OperatingSystem.IsMacOS())
        {
            return 0x1000000; // O_RDONLY | O_CLOEXEC on macOS
        }

        if (OperatingSystem.IsFreeBSD())
        {
            return 0x100000; // O_RDONLY | O_CLOEXEC on FreeBSD
        }

        return 0;
    }
}

#pragma warning restore SCS0018, SEC0116
