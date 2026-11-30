// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Microsoft.Win32.SafeHandles
{
    public sealed partial class SafeDirectoryHandle
    {
        private const Interop.NtDll.DesiredAccess DirectoryAccess =
            Interop.NtDll.DesiredAccess.FILE_LIST_DIRECTORY |
            Interop.NtDll.DesiredAccess.FILE_TRAVERSE |
            Interop.NtDll.DesiredAccess.FILE_READ_ATTRIBUTES |
            Interop.NtDll.DesiredAccess.READ_CONTROL | // required to verify the policy
            Interop.NtDll.DesiredAccess.SYNCHRONIZE;

        // An open handle must not prevent renaming or deleting the entry, the same as on Unix.
        private const FileShare ShareAll = FileShare.ReadWrite | FileShare.Delete;

        private const int FileDispositionInfo = 4;
        private const int FileDispositionInfoEx = 21;
        private const uint FILE_DISPOSITION_FLAG_DELETE = 0x1;
        private const uint FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2;

        protected override bool ReleaseHandle() => Interop.Kernel32.CloseHandle(handle);

        private static unsafe SafeDirectoryHandle? OpenCore(ReadOnlySpan<char> path, DirectoryAccessPolicy policy, bool throwIfNotFound)
        {
            // Relative and long paths need to be normalized and long paths need the extended prefix.
            // Short, fully qualified paths don't need any processing before being passed to the OS, so no string is allocated.
            string? fullPath = path.Length < PathInternal.MaxShortPath && !PathInternal.IsPartiallyQualified(path)
                ? null
                : System.IO.Path.GetFullPath(path.ToString());

            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            SafeDirectoryHandle result = new SafeDirectoryHandle();
            try
            {
                IntPtr handle;
                if (fullPath is null)
                {
                    Span<char> nullTerminated = stackalloc char[path.Length + 1];
                    path.CopyTo(nullTerminated);
                    nullTerminated[^1] = '\0';

                    fixed (char* pPath = nullTerminated)
                    {
                        handle = Interop.Kernel32.CreateFile_IntPtr(
                            pPath,
                            (int)DirectoryAccess,
                            ShareAll,
                            lpSecurityAttributes: null,
                            FileMode.Open,
                            Interop.Kernel32.FileOperations.FILE_FLAG_BACKUP_SEMANTICS, // required to open directories
                            hTemplateFile: IntPtr.Zero);
                    }
                }
                else
                {
                    handle = Interop.Kernel32.CreateFile_IntPtr(
                        fullPath,
                        (int)DirectoryAccess,
                        ShareAll,
                        FileMode.Open,
                        Interop.Kernel32.FileOperations.FILE_FLAG_BACKUP_SEMANTICS);
                }

                if (handle == IntPtr.Zero || handle == (IntPtr)(-1))
                {
                    int error = Marshal.GetLastPInvokeError();
                    result.Dispose();
                    if (!throwIfNotFound && error is Interop.Errors.ERROR_FILE_NOT_FOUND or Interop.Errors.ERROR_PATH_NOT_FOUND)
                    {
                        return null;
                    }

                    throw GetExceptionForWin32Error(error, path, isDirectory: true);
                }

                result.SetHandle(handle);

                Interop.Kernel32.FILE_ATTRIBUTE_TAG_INFO info = GetAttributeTagInfo(result, path);
                if ((info.FileAttributes & (uint)FileAttributes.Directory) == 0)
                {
                    throw new IOException(SR.Format(SR.IO_NotADirectory_Path, path.ToString()));
                }

                VerifyPolicy(result, policy, path);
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
            Interop.NtDll.CreateDisposition disposition = mode switch
            {
                DirectoryMode.Open => Interop.NtDll.CreateDisposition.FILE_OPEN,
                DirectoryMode.CreateNew => Interop.NtDll.CreateDisposition.FILE_CREATE,
                _ => Interop.NtDll.CreateDisposition.FILE_OPEN_IF,
            };

            Thread.CurrentUserSecurityDescriptorInfo securityDescriptorInfo = default;
            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            SafeDirectoryHandle result = new SafeDirectoryHandle();
            bool addedRef = false;
            try
            {
                if (policy != DirectoryAccessPolicy.None)
                {
                    securityDescriptorInfo = CreateSecurityDescriptor(policy, isDirectory: true);
                }

                DangerousAddRef(ref addedRef);
                (uint status, IntPtr handle) = Interop.NtDll.CreateFile(
                    name,
                    DangerousGetHandle(),
                    disposition,
                    DirectoryAccess,
                    ShareAll,
                    createOptions: Interop.NtDll.CreateOptions.FILE_DIRECTORY_FILE |
                        Interop.NtDll.CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT |
                        Interop.NtDll.CreateOptions.FILE_OPEN_REPARSE_POINT, // never follow links
                    securityDescriptor: policy != DirectoryAccessPolicy.None ? (void*)securityDescriptorInfo.SecurityDescriptor : null);

                ThrowIfFailed(status, name, isDirectory: true);
                result.SetHandle(handle);

                EnsureNotReparsePoint(result, name);
                VerifyPolicy(result, policy, name);

                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
            finally
            {
                if (addedRef)
                {
                    DangerousRelease();
                }

                securityDescriptorInfo.Dispose();
            }
        }

        private unsafe SafeFileHandle OpenFileCore(ReadOnlySpan<char> name, FileMode mode, FileAccess access, FileShare share, FileOptions options, long preallocationSize, DirectoryAccessPolicy policy)
        {
            // An existing file must be verified before it gets truncated (see below).
            // With the default policy nothing is verified, so the file can be truncated while it's being opened.
            bool truncateAfterVerification = policy != DirectoryAccessPolicy.None && mode is FileMode.Create or FileMode.Truncate;
            FileMode openMode = !truncateAfterVerification ? mode : mode switch
            {
                FileMode.Create => FileMode.OpenOrCreate,
                _ => FileMode.Open
            };

            Thread.CurrentUserSecurityDescriptorInfo securityDescriptorInfo = default;
            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            SafeFileHandle result = new SafeFileHandle();
            bool addedRef = false;
            try
            {
                if (policy != DirectoryAccessPolicy.None)
                {
                    securityDescriptorInfo = CreateSecurityDescriptor(policy, isDirectory: false);
                }

                DangerousAddRef(ref addedRef);
                (uint status, IntPtr handle) = Interop.NtDll.NtCreateFile(
                    name,
                    openMode,
                    access,
                    share,
                    options,
                    preallocationSize,
                    rootDirectory: DangerousGetHandle(),
                    securityDescriptor: policy != DirectoryAccessPolicy.None ? (void*)securityDescriptorInfo.SecurityDescriptor : null,
                    additionalAccess: Interop.NtDll.DesiredAccess.READ_CONTROL, // required to verify the policy
                    additionalOptions: Interop.NtDll.CreateOptions.FILE_OPEN_REPARSE_POINT); // never follow links

                ThrowIfFailed(status, name, isDirectory: false);
                result.InitializeForRelativeOpen(handle, access, share, options);

                EnsureNotReparsePoint(result, name);
                VerifyPolicy(result, policy, name);

                if (truncateAfterVerification)
                {
                    // Truncating AFTER the verification is intentional: letting the OS truncate the file while opening it
                    // would destroy the content of an existing file that does not meet the policy before we could reject it.
                    RandomAccess.SetFileLength(result, 0);
                }

                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
            finally
            {
                if (addedRef)
                {
                    DangerousRelease();
                }

                securityDescriptorInfo.Dispose();
            }
        }

        private void DeleteFileCore(ReadOnlySpan<char> name) => DeleteEntry(name, isDirectory: false, recursive: false);

        private void DeleteDirectoryCore(ReadOnlySpan<char> name, bool recursive) => DeleteEntry(name, isDirectory: true, recursive);

        private void DeleteEntry(ReadOnlySpan<char> name, bool isDirectory, bool recursive)
        {
            bool addedRef = false;
            try
            {
                DangerousAddRef(ref addedRef);
                DeleteEntry(DangerousGetHandle(), name, isDirectory, recursive);
            }
            finally
            {
                if (addedRef)
                {
                    DangerousRelease();
                }
            }
        }

        private static unsafe void DeleteEntry(IntPtr parent, ReadOnlySpan<char> name, bool isDirectory, bool recursive)
        {
            Interop.NtDll.DesiredAccess access = Interop.NtDll.DesiredAccess.DELETE |
                Interop.NtDll.DesiredAccess.SYNCHRONIZE |
                Interop.NtDll.DesiredAccess.FILE_READ_ATTRIBUTES;
            Interop.NtDll.CreateOptions createOptions = Interop.NtDll.CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT |
                Interop.NtDll.CreateOptions.FILE_OPEN_REPARSE_POINT; // delete the link, not its target

            if (isDirectory)
            {
                access |= Interop.NtDll.DesiredAccess.FILE_LIST_DIRECTORY;
                createOptions |= Interop.NtDll.CreateOptions.FILE_DIRECTORY_FILE;
            }
            else
            {
                createOptions |= Interop.NtDll.CreateOptions.FILE_NON_DIRECTORY_FILE;
            }

            // Allocated before the handle is opened, so an allocation failure can't leak the handle.
            using SafeFileHandle entry = new SafeFileHandle();

            (uint status, IntPtr handle) = Interop.NtDll.CreateFile(
                name,
                parent,
                Interop.NtDll.CreateDisposition.FILE_OPEN,
                access,
                ShareAll,
                createOptions: createOptions);

            ThrowIfFailed(status, name, isDirectory);
            entry.InitializeForRelativeOpen(handle, FileAccess.Read, ShareAll, FileOptions.None);

            if (isDirectory && recursive && !IsReparsePoint(entry, name))
            {
                DeleteContent(entry, name);
            }

            MarkForDeletion(entry, name);
        }

        private static unsafe void DeleteContent(SafeFileHandle directory, ReadOnlySpan<char> name)
        {
            const int BufferSize = 4096;
            void* buffer = NativeMemory.Alloc(BufferSize);
            try
            {
                while (true)
                {
                    Interop.NtDll.IO_STATUS_BLOCK statusBlock;
                    int status = Interop.NtDll.NtQueryDirectoryFile(
                        FileHandle: directory.DangerousGetHandle(),
                        Event: IntPtr.Zero,
                        ApcRoutine: IntPtr.Zero,
                        ApcContext: IntPtr.Zero,
                        IoStatusBlock: &statusBlock,
                        FileInformation: buffer,
                        Length: BufferSize,
                        FileInformationClass: Interop.NtDll.FILE_INFORMATION_CLASS.FileFullDirectoryInformation,
                        ReturnSingleEntry: Interop.BOOLEAN.FALSE,
                        FileName: null,
                        RestartScan: Interop.BOOLEAN.FALSE);

                    if ((uint)status == Interop.StatusOptions.STATUS_NO_MORE_FILES)
                    {
                        break;
                    }

                    ThrowIfFailed((uint)status, name, isDirectory: true);

                    Interop.NtDll.FILE_FULL_DIR_INFORMATION* info = (Interop.NtDll.FILE_FULL_DIR_INFORMATION*)buffer;
                    while (info is not null)
                    {
                        ReadOnlySpan<char> entryName = info->FileName;
                        if (entryName is not "." and not "..")
                        {
                            // Links to directories are reported as directories and are deleted without following them.
                            DeleteEntry(directory.DangerousGetHandle(), entryName, (info->FileAttributes & FileAttributes.Directory) != 0, recursive: true);
                        }

                        info = Interop.NtDll.FILE_FULL_DIR_INFORMATION.GetNextInfo(info);
                    }
                }
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        private static unsafe void MarkForDeletion(SafeFileHandle entry, ReadOnlySpan<char> name)
        {
            // POSIX semantics remove the name right away, even when other handles are still open, the same as on Unix.
            uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS;
            if (Interop.Kernel32.SetFileInformationByHandle(entry, FileDispositionInfoEx, &flags, sizeof(uint)))
            {
                return;
            }

            int error = Marshal.GetLastPInvokeError();
            if (error is Interop.Errors.ERROR_INVALID_PARAMETER or Interop.Errors.ERROR_NOT_SUPPORTED or Interop.Errors.ERROR_INVALID_FUNCTION)
            {
                // The file system or OS version does not support POSIX semantics.
                byte deleteFile = 1;
                if (Interop.Kernel32.SetFileInformationByHandle(entry, FileDispositionInfo, &deleteFile, sizeof(byte)))
                {
                    return;
                }

                error = Marshal.GetLastPInvokeError();
            }

            throw Win32Marshal.GetExceptionForWin32Error(error, name.ToString());
        }

        private static Thread.CurrentUserSecurityDescriptorInfo CreateSecurityDescriptor(DirectoryAccessPolicy policy, bool isDirectory)
        {
            const int FullAccess = (int)Interop.NtDll.DesiredAccess.FILE_ALL_ACCESS;

            return new Thread.CurrentUserSecurityDescriptorInfo(
                FullAccess,
                administratorsAccessMask: (policy & DirectoryAccessPolicy.Administrators) != 0 ? FullAccess : Interop.Kernel32.READ_CONTROL,
                systemAccessMask: (policy & DirectoryAccessPolicy.System) != 0 ? FullAccess : 0,
                // Entries created in this directory by other code inherit the same rules.
                inheritance: isDirectory ? Interop.Advapi32.SUB_CONTAINERS_AND_OBJECTS_INHERIT : Interop.Advapi32.EXPLICIT_ACCESS_NO_INHERITANCE,
                protectDacl: true);
        }

        private static void VerifyPolicy(SafeHandle handle, DirectoryAccessPolicy policy, ReadOnlySpan<char> name)
        {
            if (policy != DirectoryAccessPolicy.None &&
                !Thread.CurrentUserSecurityDescriptorInfo.IsPrivateFileSystemEntry(
                    handle,
                    allowAdministrators: (policy & DirectoryAccessPolicy.Administrators) != 0,
                    allowSystem: (policy & DirectoryAccessPolicy.System) != 0))
            {
                throw new UnauthorizedAccessException(SR.Format(SR.UnauthorizedAccess_DirectoryAccessPolicyNotMet, name.ToString()));
            }
        }

        private static void EnsureNotReparsePoint(SafeHandle handle, ReadOnlySpan<char> name)
        {
            if (IsReparsePoint(handle, name))
            {
                throw new IOException(SR.Format(SR.IO_ReparsePointNotSupported_Path, name.ToString()));
            }
        }

        private static bool IsReparsePoint(SafeHandle handle, ReadOnlySpan<char> name)
            => (GetAttributeTagInfo(handle, name).FileAttributes & (uint)FileAttributes.ReparsePoint) != 0;

        private static unsafe Interop.Kernel32.FILE_ATTRIBUTE_TAG_INFO GetAttributeTagInfo(SafeHandle handle, ReadOnlySpan<char> name)
        {
            using SafeFileHandle fileHandle = new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: false);
            Interop.Kernel32.FILE_ATTRIBUTE_TAG_INFO info;
            if (!Interop.Kernel32.GetFileInformationByHandleEx(fileHandle, Interop.Kernel32.FileAttributeTagInfo, &info, (uint)sizeof(Interop.Kernel32.FILE_ATTRIBUTE_TAG_INFO)))
            {
                throw Win32Marshal.GetExceptionForLastWin32Error(name.ToString());
            }

            return info;
        }

        private static void ThrowIfFailed(uint status, ReadOnlySpan<char> name, bool isDirectory)
        {
            if (status != Interop.StatusOptions.STATUS_SUCCESS)
            {
                throw GetExceptionForWin32Error((int)Interop.NtDll.RtlNtStatusToDosError((int)status), name, isDirectory);
            }
        }

        private static Exception GetExceptionForWin32Error(int error, ReadOnlySpan<char> name, bool isDirectory)
        {
            if (isDirectory && error == Interop.Errors.ERROR_FILE_NOT_FOUND)
            {
                // Report DirectoryNotFoundException rather than FileNotFoundException.
                error = Interop.Errors.ERROR_PATH_NOT_FOUND;
            }

            return Win32Marshal.GetExceptionForWin32Error(error, name.ToString());
        }
    }
}
