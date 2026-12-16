// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;

namespace Microsoft.Win32.SafeHandles
{
    public sealed partial class SafeDirectoryHandle
    {
        // Names are limited to 255 bytes (NAME_MAX) on most file systems, so they fit in a buffer of this size.
        private const int StackBufferSize = 256;

        private const Interop.Sys.OpenFlags DirectoryOpenFlags = Interop.Sys.OpenFlags.O_RDONLY | Interop.Sys.OpenFlags.O_DIRECTORY | Interop.Sys.OpenFlags.O_CLOEXEC;
        private const Interop.Sys.OpenFlags SubdirectoryOpenFlags = DirectoryOpenFlags | Interop.Sys.OpenFlags.O_NOFOLLOW; // never follow links

        private const UnixFileMode OwnerOnlyDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private const UnixFileMode OwnerOnlyFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private const int GroupAndOthersMask = (int)(
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);

        protected override bool ReleaseHandle() => Interop.Sys.Close(handle) == 0;

        public override bool IsInvalid
        {
            get
            {
                long h = (long)handle;
                return h < 0 || h > int.MaxValue;
            }
        }

        private static unsafe SafeDirectoryHandle? OpenCore(ReadOnlySpan<char> path, DirectoryAccessPolicy policy, bool throwIfNotFound)
        {
            Span<byte> pathUtf8 = GetNullTerminatedUtf8(path, stackalloc byte[StackBufferSize]);

            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            SafeDirectoryHandle result = new SafeDirectoryHandle();
            try
            {
                nint fd;
                fixed (byte* pPath = pathUtf8)
                {
                    fd = Interop.Sys.Open(pPath, DirectoryOpenFlags, 0);
                }

                if (fd < 0)
                {
                    Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                    if (!throwIfNotFound && error.Error == Interop.Error.ENOENT)
                    {
                        result.Dispose();
                        return null;
                    }

                    throw GetExceptionForError(error, path, isDirectory: true);
                }

                result.SetHandle(fd);
                VerifyPolicy(result, policy, path, isDirectory: true);
            }
            catch
            {
                result.Dispose();
                throw;
            }

            return result;
        }

        private unsafe SafeDirectoryHandle OpenDirectoryCore(ReadOnlySpan<char> name, DirectoryMode mode, DirectoryAccessPolicy policy)
        {
            Span<byte> nameUtf8 = GetNullTerminatedUtf8(name, stackalloc byte[StackBufferSize]);
            UnixFileMode createMode = policy != DirectoryAccessPolicy.None ? OwnerOnlyDirectoryMode : FileSystem.DefaultUnixCreateDirectoryMode;

            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            SafeDirectoryHandle result = new SafeDirectoryHandle();
            try
            {
                fixed (byte* pName = nameUtf8)
                {
                    bool created;
                    nint fd;
                    while (true)
                    {
                        created = false;
                        if (mode != DirectoryMode.Open)
                        {
                            if (Interop.Sys.MkDirAt(this, pName, (int)createMode) == 0)
                            {
                                created = true;
                            }
                            else
                            {
                                Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                                if (error.Error != Interop.Error.EEXIST || mode == DirectoryMode.CreateNew)
                                {
                                    throw Interop.GetExceptionForIoErrno(error, name.ToString(), isDirError: true);
                                }
                            }
                        }

                        fd = Interop.Sys.OpenAt(this, pName, SubdirectoryOpenFlags, 0);
                        if (fd >= 0)
                        {
                            break;
                        }

                        Interop.ErrorInfo openError = Interop.Sys.GetLastErrorInfo();
                        if (openError.Error != Interop.Error.ENOENT || mode != DirectoryMode.OpenOrCreate)
                        {
                            throw GetExceptionForError(openError, name, isDirectory: true);
                        }

                        // The directory was removed in the meantime, create it again.
                    }

                    result.SetHandle(fd);

                    // The mode passed to mkdirat is filtered by the umask.
                    if (created && policy != DirectoryAccessPolicy.None && Interop.Sys.FChMod(result, (int)OwnerOnlyDirectoryMode) != 0)
                    {
                        throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), name.ToString(), isDirError: true);
                    }
                }

                VerifyPolicy(result, policy, name, isDirectory: true);
            }
            catch
            {
                result.Dispose();
                throw;
            }

            return result;
        }

        private unsafe SafeFileHandle OpenFileCore(ReadOnlySpan<char> name, FileMode mode, FileAccess access, FileShare share, FileOptions options, long preallocationSize, DirectoryAccessPolicy policy)
        {
            // An existing file must be verified before it gets truncated, so it is never truncated while being opened.
            bool truncate = mode is FileMode.Create or FileMode.Truncate;
            FileMode openMode = mode switch
            {
                FileMode.Create => FileMode.OpenOrCreate,
                FileMode.Truncate => FileMode.Open,
                _ => mode
            };

            Interop.Sys.OpenFlags flags = SafeFileHandle.PreOpenConfigurationFromOptions(openMode, access, share, options, failForSymlink: true);
            Interop.Sys.OpenFlags openExistingFlags = flags & ~(Interop.Sys.OpenFlags.O_CREAT | Interop.Sys.OpenFlags.O_EXCL);
            bool canCreate = (flags & Interop.Sys.OpenFlags.O_CREAT) != 0;
            UnixFileMode createMode = policy != DirectoryAccessPolicy.None ? OwnerOnlyFileMode : SafeFileHandle.DefaultCreateMode;

            Span<byte> nameUtf8 = GetNullTerminatedUtf8(name, stackalloc byte[StackBufferSize]);

            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            SafeFileHandle result = new SafeFileHandle();
            try
            {
                fixed (byte* pName = nameUtf8)
                {
                    bool created = false;
                    nint fd;
                    while (true)
                    {
                        if (canCreate)
                        {
                            // Creating the file with O_EXCL tells whether it was created, so its permissions can be fixed.
                            fd = Interop.Sys.OpenAt(this, pName, openExistingFlags | Interop.Sys.OpenFlags.O_CREAT | Interop.Sys.OpenFlags.O_EXCL, (int)createMode);
                            if (fd >= 0)
                            {
                                created = true;
                                break;
                            }

                            Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                            if (error.Error != Interop.Error.EEXIST || openMode == FileMode.CreateNew)
                            {
                                throw GetExceptionForError(error, name, isDirectory: false);
                            }
                        }

                        fd = Interop.Sys.OpenAt(this, pName, openExistingFlags, 0);
                        if (fd >= 0)
                        {
                            break;
                        }

                        Interop.ErrorInfo openError = Interop.Sys.GetLastErrorInfo();
                        if (openError.Error != Interop.Error.ENOENT || !canCreate)
                        {
                            throw GetExceptionForError(openError, name, isDirectory: false);
                        }

                        // The file was removed in the meantime, create it again.
                    }

                    result.InitializeForRelativeOpen(fd, openMode, access, share, options);

                    // The mode passed to openat is filtered by the umask.
                    if (created && policy != DirectoryAccessPolicy.None && Interop.Sys.FChMod(result, (int)OwnerOnlyFileMode) != 0)
                    {
                        throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), name.ToString());
                    }

                    VerifyPolicy(result, policy, name, isDirectory: false);

                    // Truncating AFTER the verification is intentional: letting the OS truncate the file while opening it
                    // would destroy the content of an existing file that does not meet the policy before we could reject it.
                    if (truncate && Interop.Sys.FTruncate(result, 0) < 0)
                    {
                        Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();

                        // Like File.OpenHandle, ignore the errors returned for special files that can't be truncated.
                        if (error.Error is not (Interop.Error.EBADF or Interop.Error.EINVAL))
                        {
                            throw Interop.GetExceptionForIoErrno(error, name.ToString());
                        }
                    }

                    if (preallocationSize > 0 && Interop.Sys.FAllocate(result, 0, preallocationSize) < 0)
                    {
                        Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();

                        // Like File.OpenHandle, only throw for errors that indicate there is not enough space.
                        if (error.Error is Interop.Error.EFBIG or Interop.Error.ENOSPC)
                        {
                            result.Dispose();
                            if (created)
                            {
                                Interop.Sys.UnlinkAt(this, pName, Interop.Sys.UnlinkAtFlags.None); // ignore errors, the file may have been removed already
                            }

                            throw new IOException(SR.Format(error.Error == Interop.Error.EFBIG
                                                                ? SR.IO_FileTooLarge_Path_AllocationSize
                                                                : SR.IO_DiskFull_Path_AllocationSize,
                                                    name.ToString(), preallocationSize));
                        }
                    }
                }
            }
            catch
            {
                result.Dispose();
                throw;
            }

            return result;
        }

        private unsafe void DeleteFileCore(ReadOnlySpan<char> name)
        {
            Span<byte> nameUtf8 = GetNullTerminatedUtf8(name, stackalloc byte[StackBufferSize]);
            fixed (byte* pName = nameUtf8)
            {
                // unlinkat never follows links, so a link is deleted, not its target.
                if (Interop.Sys.UnlinkAt(this, pName, Interop.Sys.UnlinkAtFlags.None) != 0)
                {
                    throw GetExceptionForError(Interop.Sys.GetLastErrorInfo(), name, isDirectory: false);
                }
            }
        }

        private unsafe void DeleteDirectoryCore(ReadOnlySpan<char> name, bool recursive)
        {
            Span<byte> nameUtf8 = GetNullTerminatedUtf8(name, stackalloc byte[StackBufferSize]);
            fixed (byte* pName = nameUtf8)
            {
                if (recursive)
                {
                    if (!TryGetDevice(this, out long device))
                    {
                        throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), name.ToString(), isDirError: true);
                    }

                    if (TryDeleteDirectoryRecursive(this, pName, device, topLevel: true))
                    {
                        return;
                    }
                }
                else if (Interop.Sys.UnlinkAt(this, pName, Interop.Sys.UnlinkAtFlags.AT_REMOVEDIR) == 0)
                {
                    return;
                }
                else
                {
                    Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                    if (error.Error != Interop.Error.ENOTDIR)
                    {
                        throw GetExceptionForError(error, name, isDirectory: true);
                    }
                }

                // The entry itself is not a directory. Like Directory.Delete, delete it when it is a link to a directory:
                // the link is deleted, not its target. Following the link with O_DIRECTORY only checks the type of
                // the target, it never opens anything else than a directory.
                nint fd = Interop.Sys.OpenAt(this, pName, DirectoryOpenFlags, 0);
                if (fd < 0)
                {
                    throw GetExceptionForError(Interop.Sys.GetLastErrorInfo(), name, isDirectory: true);
                }

                Interop.Sys.Close(fd);

                if (Interop.Sys.UnlinkAt(this, pName, Interop.Sys.UnlinkAtFlags.None) != 0)
                {
                    throw GetExceptionForError(Interop.Sys.GetLastErrorInfo(), name, isDirectory: true);
                }
            }
        }

        /// <summary>Deletes a directory with its content, without following links or going into mount points.</summary>
        /// <returns><see langword="false"/> when the entry is not a directory (for example a link); it is not deleted then.</returns>
        private static unsafe bool TryDeleteDirectoryRecursive(SafeHandle parent, byte* name, long parentDevice, bool topLevel)
        {
            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            using (SafeDirectoryHandle directory = new SafeDirectoryHandle())
            {
                nint fd = Interop.Sys.OpenAt(parent, name, SubdirectoryOpenFlags, 0);
                if (fd < 0)
                {
                    Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                    // O_NOFOLLOW makes opening a link fail with ELOOP (EMLINK on FreeBSD), or ENOTDIR on Linux when combined with O_DIRECTORY.
                    if (error.Error is Interop.Error.ELOOP or Interop.Error.EMLINK or Interop.Error.ENOTDIR)
                    {
                        return false;
                    }

                    if (error.Error == Interop.Error.ENOENT && !topLevel)
                    {
                        return true; // like Directory.Delete, don't throw for entries that go missing
                    }

                    throw GetExceptionForError(error, GetName(name), isDirectory: true);
                }

                directory.SetHandle(fd);

                if (!TryGetDevice(directory, out long device))
                {
                    throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), GetName(name), isDirError: true);
                }

                // The content of a mount point is not deleted, so deleting the mount point itself fails below.
                if (device == parentDevice)
                {
                    DeleteContent(directory, name, parentDevice);
                }
            }

            if (Interop.Sys.UnlinkAt(parent, name, Interop.Sys.UnlinkAtFlags.AT_REMOVEDIR) != 0)
            {
                Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                if (error.Error != Interop.Error.ENOENT || topLevel)
                {
                    throw GetExceptionForError(error, GetName(name), isDirectory: true);
                }
            }

            return true;
        }

        private static unsafe void DeleteContent(SafeDirectoryHandle directory, byte* directoryName, long device)
        {
            // The directory stream takes ownership of the descriptor it is created for, so it gets its own one.
            nint fd;
            fixed (byte* pCurrentDirectory = "."u8)
            {
                fd = Interop.Sys.OpenAt(directory, pCurrentDirectory, DirectoryOpenFlags, 0);
            }

            if (fd < 0)
            {
                throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), GetName(directoryName), isDirError: true);
            }

            IntPtr stream = Interop.Sys.FdOpenDir(fd);
            if (stream == IntPtr.Zero)
            {
                Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                Interop.Sys.Close(fd);
                throw Interop.GetExceptionForIoErrno(error, GetName(directoryName), isDirError: true);
            }

            try
            {
                Interop.Sys.DirectoryEntry entry;
                int result;
                while ((result = Interop.Sys.ReadDir(stream, &entry)) == 0)
                {
                    byte* entryName = entry.Name;
                    if (entryName[0] == '.' && (entryName[1] == 0 || (entryName[1] == '.' && entryName[2] == 0)))
                    {
                        continue;
                    }

                    // Only real directories are entered: links (including links to directories) are deleted like files.
                    // When the type is unknown, opening the entry as a directory without following links tells what it is.
                    if (entry.InodeType is Interop.Sys.NodeType.DT_DIR or Interop.Sys.NodeType.DT_UNKNOWN &&
                        TryDeleteDirectoryRecursive(directory, entryName, device, topLevel: false))
                    {
                        continue;
                    }

                    if (Interop.Sys.UnlinkAt(directory, entryName, Interop.Sys.UnlinkAtFlags.None) != 0)
                    {
                        Interop.ErrorInfo error = Interop.Sys.GetLastErrorInfo();
                        if (error.Error != Interop.Error.ENOENT)
                        {
                            throw GetExceptionForError(error, GetName(entryName), isDirectory: false);
                        }
                    }
                }

                if (result != -1)
                {
                    throw Interop.GetExceptionForIoErrno(new Interop.ErrorInfo(result), GetName(directoryName), isDirError: true);
                }
            }
            finally
            {
                Interop.Sys.CloseDir(stream);
            }
        }

        private static void VerifyPolicy(SafeHandle handle, DirectoryAccessPolicy policy, ReadOnlySpan<char> name, bool isDirectory)
        {
            if (policy == DirectoryAccessPolicy.None)
            {
                return;
            }

            if (Interop.Sys.FStat(handle, out Interop.Sys.FileStatus status) != 0)
            {
                throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), name.ToString(), isDirectory);
            }

            // Administrators and System are not checked: root can access everything anyway.
            bool meetsPolicy = status.Uid == Interop.Sys.GetEUid()
                && (status.Mode & GroupAndOthersMask) == 0
                // Otherwise somebody else could have created a hard link to one of the current user's files.
                && (isDirectory || status.HardLinkCount == 1)
                && !HasExtendedAcl(handle, name);

            if (!meetsPolicy)
            {
                throw new UnauthorizedAccessException(SR.Format(SR.UnauthorizedAccess_DirectoryAccessPolicyNotMet, name.ToString()));
            }
        }

        private static bool HasExtendedAcl(SafeHandle handle, ReadOnlySpan<char> name)
        {
            // Extended ACLs (macOS) are not limited by the permission bits.
            int result = Interop.Sys.FHasExtendedAcl(handle);
            if (result < 0)
            {
                throw Interop.GetExceptionForIoErrno(Interop.Sys.GetLastErrorInfo(), name.ToString());
            }

            return result != 0;
        }

        private static bool TryGetDevice(SafeHandle handle, out long device)
        {
            bool success = Interop.Sys.FStat(handle, out Interop.Sys.FileStatus status) == 0;
            device = status.Dev;
            return success;
        }

        private static Span<byte> GetNullTerminatedUtf8(ReadOnlySpan<char> value, Span<byte> stackBuffer)
        {
            int byteCount = Encoding.UTF8.GetByteCount(value) + 1;
            Span<byte> buffer = byteCount <= stackBuffer.Length ? stackBuffer : new byte[byteCount];
            int written = Encoding.UTF8.GetBytes(value, buffer);
            buffer[written] = 0;
            return buffer.Slice(0, written + 1);
        }

        private static unsafe string GetName(byte* name) => Utf8StringMarshaller.ConvertToManaged(name)!;

        private static Exception GetExceptionForError(Interop.ErrorInfo error, ReadOnlySpan<char> name, bool isDirectory)
        {
            string nameString = name.ToString();
            return error.Error switch
            {
                // O_NOFOLLOW makes opening a link fail with ELOOP (EMLINK on FreeBSD).
                Interop.Error.ELOOP or Interop.Error.EMLINK => new IOException(SR.Format(SR.IO_ReparsePointNotSupported_Path, nameString)),
                Interop.Error.ENOTDIR when isDirectory => new IOException(SR.Format(SR.IO_NotADirectory_Path, nameString)),
                // Interop.GetExceptionForIoErrno would check whether the parent directory exists using a path relative to the current directory.
                Interop.Error.ENOENT when !isDirectory => new FileNotFoundException(SR.Format(SR.IO_FileNotFound_FileName, nameString), nameString),
                // Like File.OpenHandle and Windows: a directory can't be opened or deleted as a file.
                Interop.Error.EISDIR => Interop.GetExceptionForIoErrno(Interop.Error.EACCES.Info(), nameString),
                _ => Interop.GetExceptionForIoErrno(error, nameString, isDirError: isDirectory),
            };
        }
    }
}
