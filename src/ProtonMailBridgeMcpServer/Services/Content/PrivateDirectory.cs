using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace ProtonMailBridgeMcpServer;

// Linux x64. Keep directory operations relative to open descriptors throughout
// the download, including cleanup if an ancestor is moved or replaced.
internal sealed partial class PrivateDirectory : IDisposable
{
    private const int DirectoryFlags = 0x80000 | 0x20000 | 0x10000; // CLOEXEC | NOFOLLOW | DIRECTORY
    private const int FileFlags = 0x80000 | 0x20000 | 0x80 | 0x40 | 1; // CLOEXEC | NOFOLLOW | EXCL | CREAT | WRONLY
    private const int Exists = 17;
    private const int NotFound = 2;
    private const int RenameNoReplace = 1;
    private const int OwnerFile = (int)(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    private const int OwnerDirectory = OwnerFile | (int)UnixFileMode.UserExecute;
    private const int SharedWrite = (int)(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
    private const int Sticky = (int)UnixFileMode.StickyBit;
    private readonly SafeFileHandle handle;

    private PrivateDirectory(SafeFileHandle handle)
    {
        this.handle = handle;
    }

    public static PrivateDirectory Open(string path, bool create)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') || segments.Length == 0 ||
            segments.Any(segment => segment is "." or ".."))
            throw new MailException("unsafe_path");

        var current = OpenRoot("/", DirectoryFlags);
        try
        {
            if (current.IsInvalid)
                throw new MailException("unsafe_path");

            foreach (var segment in segments)
            {
                var next = OpenAt(current, segment, DirectoryFlags, 0);
                if (next.IsInvalid && create && Marshal.GetLastPInvokeError() == NotFound)
                {
                    next.Dispose();
                    if (MakeDirectoryAt(current, segment, OwnerDirectory) != 0 && Marshal.GetLastPInvokeError() != Exists)
                        throw new MailException("download_failed");
                    next = OpenAt(current, segment, DirectoryFlags, 0);
                }
                current.Dispose();
                current = next;
                if (current.IsInvalid)
                    throw new MailException("unsafe_path");
                var status = Inspect(current);
                // Only root or this login may control ancestors. A sticky
                // system directory such as /tmp is safe for private children.
                if (status.User != 0 && status.User != GetEffectiveUser() ||
                    (status.Mode & SharedWrite) != 0 && (status.Mode & Sticky) == 0)
                    throw new MailException("unsafe_path");
            }

            var target = Inspect(current);
            if (target.User != GetEffectiveUser() || (target.Mode & 0x1FF) != OwnerDirectory)
                throw new MailException("unsafe_path");
            return new PrivateDirectory(current);
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    public FileStream Create(string name)
    {
        var file = OpenAt(handle, name, FileFlags, OwnerFile);
        if (file.IsInvalid)
        {
            file.Dispose();
            throw new MailException("download_failed");
        }
        try
        {
            return new FileStream(file, FileAccess.Write);
        }
        catch
        {
            file.Dispose();
            RemoveTemporary(name);
            throw;
        }
    }

    public void Verify(string path, string temporary, SafeFileHandle file)
    {
        using var current = Open(path, create: false);
        var original = Inspect(handle);
        var reopened = Inspect(current.handle);
        var written = Inspect(file);
        var pending = Inspect(handle, temporary);
        if (original.Inode != reopened.Inode || original.Device != reopened.Device ||
            written.Inode != pending.Inode || written.Device != pending.Device ||
            written.User != GetEffectiveUser() || (written.Mode & 0x1FF) != OwnerFile)
            throw new MailException("unsafe_path");
    }

    public bool TryPublish(string temporaryName, string filename)
    {
        if (RenameAt(handle, temporaryName, handle, filename, RenameNoReplace) == 0)
            return true;
        if (Marshal.GetLastPInvokeError() == Exists)
            return false;
        throw new MailException("download_failed");
    }

    public void RemoveTemporary(string name)
    {
        if (UnlinkAt(handle, name, 0) != 0 && Marshal.GetLastPInvokeError() != NotFound)
            throw new MailException("download_failed");
    }

    public void Dispose() => handle.Dispose();

    // Linux struct statx is a stable 256-byte ABI. Read only requested fields.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint User;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public ulong Device;
    }

    private static Stat Inspect(SafeFileHandle handle, string path = "")
    {
        const int EmptyPath = 0x1000;
        const int NoFollow = 0x100;
        const uint fields = 0x10A; // STATX_INO | STATX_UID | STATX_MODE
        if (StatX(handle, path, path.Length == 0 ? EmptyPath : NoFollow, fields, out var status) != 0 ||
            (status.Mask & fields) != fields)
            throw new MailException("unsafe_path");
        return status;
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial SafeFileHandle OpenRoot(string name, int flags);

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial SafeFileHandle OpenAt(SafeFileHandle directory, string name, int flags, int mode);

    [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeDirectoryAt(SafeFileHandle directory, string name, int mode);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatX(SafeFileHandle directory, string name, int flags, uint mask, out Stat stat);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUser();

    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RenameAt(SafeFileHandle source, string oldName, SafeFileHandle destination, string newName, int flags);

    [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnlinkAt(SafeFileHandle directory, string name, int flags);
}
