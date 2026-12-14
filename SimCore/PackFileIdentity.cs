using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimCore;

internal readonly record struct PackFileIdentity(ulong Device, ulong FileId)
{
    internal static SafeFileHandle OpenRoot(string path) => Open(path, directory: true);

    internal static FileStream OpenPack(SafeFileHandle root, string relative, out PackFileIdentity identity)
    {
        string expected = Path.Combine(FinalPath(root), relative.Replace('/', Path.DirectorySeparatorChar));
        SafeFileHandle file = OperatingSystem.IsWindows()
            ? Open(expected, directory: false)
            : OpenRelativeUnix(root, relative);
        try
        {
            identity = ReadRegularFile(file);
            if (!string.Equals(FinalPath(file), expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException("A pack resolved outside its declared path.");
            }

            return new FileStream(file, FileAccess.Read);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static SafeFileHandle Open(string path, bool directory)
    {
        SafeFileHandle handle;
        if (OperatingSystem.IsWindows())
        {
            const uint genericRead = 0x80000000;
            const uint shareRead = 1;
            const uint shareWrite = 2;
            const uint openExisting = 3;
            const uint backupSemantics = 0x02000000;
            const uint openReparsePoint = 0x00200000;
            handle = CreateFileW(path, directory ? 0u : genericRead, directory ? shareRead | shareWrite : shareRead,
                IntPtr.Zero, openExisting, directory ? backupSemantics : openReparsePoint, IntPtr.Zero);
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            int flags = UnixFlags(directory, noFollow: false);
            handle = AdoptUnixHandle(OpenUnix(EncodeUnixPath(path), flags));
        }
        else
        {
            throw new PlatformNotSupportedException("The file-backed pack loader requires Windows, Linux, or macOS.");
        }

        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new InvalidDataException("Unable to open the declared asset path.");
        }

        return handle;
    }

    private static SafeFileHandle OpenRelativeUnix(SafeFileHandle root, string relative)
    {
        string[] components = relative.Split('/');
        SafeFileHandle parent = root;
        try
        {
            for (int i = 0; i < components.Length - 1; i++)
            {
                SafeFileHandle child = AdoptUnixHandle(OpenAtUnix(parent, EncodeUnixPath(components[i]),
                    UnixFlags(directory: true, noFollow: true)));
                if (parent != root)
                {
                    parent.Dispose();
                }

                parent = child;
            }

            return AdoptUnixHandle(OpenAtUnix(parent, EncodeUnixPath(components[^1]),
                UnixFlags(directory: false, noFollow: true)));
        }
        finally
        {
            if (parent != root)
            {
                parent.Dispose();
            }
        }
    }

    private static int UnixFlags(bool directory, bool noFollow)
    {
        if (OperatingSystem.IsMacOS())
        {
            const int closeOnExec = 0x1000000;
            const int directoryOnly = 0x100000;
            const int noSymlinks = 0x20000000;
            const int nonBlocking = 0x4;
            return closeOnExec | (directory ? directoryOnly : nonBlocking) | (noFollow ? noSymlinks : 0);
        }

        bool arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
        int linuxDirectory = arm ? 0x4000 : 0x10000;
        int linuxNoFollow = arm ? 0x8000 : 0x20000;
        const int linuxCloseOnExec = 0x80000;
        const int linuxNonBlocking = 0x800;
        return linuxCloseOnExec | (directory ? linuxDirectory : linuxNonBlocking) | (noFollow ? linuxNoFollow : 0);
    }

    private static byte[] EncodeUnixPath(string path)
    {
        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(path) + 1];
        Encoding.UTF8.GetBytes(path, bytes);
        return bytes;
    }

    private static SafeFileHandle AdoptUnixHandle(int descriptor) => descriptor >= 0
        ? new SafeFileHandle((IntPtr)descriptor, ownsHandle: true)
        : throw new InvalidDataException("Unable to open the declared asset path.");

    private static string FinalPath(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            // FILE_NAME_NORMALIZED | VOLUME_NAME_DOS.
            var buffer = new char[32768];
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length)
            {
                throw new InvalidDataException("Unable to resolve the opened asset path.");
            }

            return new string(buffer, 0, (int)length);
        }

        if (OperatingSystem.IsLinux())
        {
            string descriptor = Path.Join("/proc/self/fd", handle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture));
            // Keep the descriptor alive until the procfs link has been read.
            string? path = new FileInfo(descriptor).LinkTarget;
            GC.KeepAlive(handle);
            return path ?? throw new InvalidDataException("Unable to resolve the opened asset path.");
        }

        var bytes = new byte[1024];
        if (DarwinGetPath(handle, 50, bytes) != 0 || Array.IndexOf(bytes, (byte)0) is not (>= 1 and var end))
        {
            throw new InvalidDataException("Unable to resolve the opened asset path.");
        }

        return Encoding.UTF8.GetString(bytes, 0, end);
    }

    private static PackFileIdentity ReadRegularFile(SafeFileHandle handle)
    {
        const ushort typeMask = 0xf000;
        const ushort regularFile = 0x8000;
        if (OperatingSystem.IsWindows())
        {
            const uint disk = 1;
            const uint directoryOrReparsePoint = 0x10 | 0x400;
            if (GetFileType(handle) != disk || !GetFileInformationByHandle(handle, out WindowsFileInformation info) ||
                (info.Attributes & directoryOrReparsePoint) != 0)
            {
                throw new InvalidDataException("A pack must be a regular file.");
            }

            return new PackFileIdentity(info.VolumeSerial, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        }

        if (OperatingSystem.IsLinux())
        {
            const int emptyPath = 0x1000;
            const uint typeAndInode = 0x101;
            if (StatX(handle, [0], emptyPath, typeAndInode, out LinuxFileInformation info) != 0 ||
                (info.Mask & typeAndInode) != typeAndInode || (info.Mode & typeMask) != regularFile)
            {
                throw new InvalidDataException("A pack must be a regular file.");
            }

            return new PackFileIdentity(((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode);
        }

        int result = RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? DarwinStatInode64(handle, out DarwinFileInformation darwin)
            : DarwinStat(handle, out darwin);
        if (result != 0 || (darwin.Mode & typeMask) != regularFile)
        {
            throw new InvalidDataException("A pack must be a regular file.");
        }

        return new PackFileIdentity(darwin.Device, darwin.Inode);
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WindowsFileInformation
    {
        [FieldOffset(0)] public uint Attributes;
        [FieldOffset(28)] public uint VolumeSerial;
        [FieldOffset(44)] public uint FileIndexHigh;
        [FieldOffset(48)] public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFileInformation
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinFileInformation
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
    }

    // DllImport keeps the project's unsafe-code setting disabled.
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInformation info);

    [DllImport("libc", EntryPoint = "open", ExactSpelling = true)]
    private static extern int OpenUnix([In, MarshalAs(UnmanagedType.LPArray)] byte[] path, int flags);

    [DllImport("libc", EntryPoint = "openat", ExactSpelling = true)]
    private static extern int OpenAtUnix(SafeFileHandle parent, [In, MarshalAs(UnmanagedType.LPArray)] byte[] path, int flags);

    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
    private static extern int StatX(SafeFileHandle handle, [In, MarshalAs(UnmanagedType.LPArray)] byte[] path,
        int flags, uint mask, out LinuxFileInformation info);

    [DllImport("libSystem.B.dylib", EntryPoint = "fcntl", ExactSpelling = true)]
    private static extern int DarwinGetPath(SafeFileHandle handle, int command, [Out] byte[] path);

    [DllImport("libSystem.B.dylib", EntryPoint = "fstat$INODE64", ExactSpelling = true)]
    private static extern int DarwinStatInode64(SafeFileHandle handle, out DarwinFileInformation info);

    [DllImport("libSystem.B.dylib", EntryPoint = "fstat", ExactSpelling = true)]
    private static extern int DarwinStat(SafeFileHandle handle, out DarwinFileInformation info);
}
