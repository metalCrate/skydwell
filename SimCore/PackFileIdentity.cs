using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SimCore;

internal readonly record struct PackFileIdentity(ulong Device, ulong FileId)
{
    internal static PackFileIdentity Read(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(handle, out WindowsFileInformation info))
            {
                throw new IOException("Unable to identify a pack file.");
            }

            return new PackFileIdentity(info.VolumeSerial, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        }

        if (OperatingSystem.IsLinux())
        {
            // AT_EMPTY_PATH asks statx to identify the already-open file descriptor.
            if (StatX(handle, [0], 0x1000, 0x100, out LinuxFileInformation info) != 0 || (info.Mask & 0x100) == 0)
            {
                throw new IOException("Unable to identify a pack file.");
            }

            return new PackFileIdentity(((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode);
        }

        if (OperatingSystem.IsMacOS())
        {
            int result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? DarwinStatInode64(handle, out DarwinFileInformation info)
                : DarwinStat(handle, out info);
            if (result != 0)
            {
                throw new IOException("Unable to identify a pack file.");
            }

            return new PackFileIdentity(info.Device, info.Inode);
        }

        throw new PlatformNotSupportedException("The file-backed pack loader requires Windows, Linux, or macOS.");
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WindowsFileInformation
    {
        [FieldOffset(28)] public uint VolumeSerial;
        [FieldOffset(44)] public uint FileIndexHigh;
        [FieldOffset(48)] public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFileInformation
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinFileInformation
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(8)] public ulong Inode;
    }

    // DllImport keeps the project's unsafe-code setting disabled.
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInformation info);

    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
    private static extern int StatX(SafeFileHandle handle, [In, MarshalAs(UnmanagedType.LPArray)] byte[] path,
        int flags, uint mask, out LinuxFileInformation info);

    [DllImport("libSystem.B.dylib", EntryPoint = "fstat$INODE64", ExactSpelling = true)]
    private static extern int DarwinStatInode64(SafeFileHandle handle, out DarwinFileInformation info);

    [DllImport("libSystem.B.dylib", EntryPoint = "fstat", ExactSpelling = true)]
    private static extern int DarwinStat(SafeFileHandle handle, out DarwinFileInformation info);
}
