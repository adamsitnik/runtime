// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace Microsoft.Win32.SafeHandles
{
    /// <summary>
    /// Represents a handle to an open directory. Subdirectories and files are opened relative to this handle,
    /// so their location can't be changed by modifying the path in the meantime.
    /// </summary>
    public sealed partial class SafeDirectoryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private const DirectoryAccessPolicy AllPolicies = DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.Administrators | DirectoryAccessPolicy.System;

        // Directory separators and the null character (which the OS treats as the end of the name), checked in a single scan.
        private const string InvalidNameChars = PathInternal.DirectorySeparators + "\0";

        /// <summary>
        /// Creates a <see cref="SafeDirectoryHandle"/> around a directory handle.
        /// </summary>
        /// <param name="preexistingHandle">Handle to wrap.</param>
        /// <param name="ownsHandle">Whether to control the handle lifetime.</param>
        public SafeDirectoryHandle(IntPtr preexistingHandle, bool ownsHandle) : base(ownsHandle)
        {
            SetHandle(preexistingHandle);
        }

        private SafeDirectoryHandle() : base(ownsHandle: true)
        {
            // 0 is a valid file descriptor on Unix.
            SetHandle(new IntPtr(-1));
        }

        /// <summary>
        /// Opens an existing directory.
        /// </summary>
        /// <param name="path">The path of the directory to open. Links in the path are followed.</param>
        /// <param name="policy">The policy the directory must meet.</param>
        /// <returns>A handle to the opened directory.</returns>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        /// <exception cref="UnauthorizedAccessException">Access is denied, or the directory does not meet <paramref name="policy"/>.</exception>
        /// <exception cref="IOException">The path is not a directory.</exception>
        public static SafeDirectoryHandle Open(ReadOnlySpan<char> path, DirectoryAccessPolicy policy = DirectoryAccessPolicy.None)
        {
            ValidatePath(path);
            ValidatePolicy(policy);

            return OpenCore(path, policy, throwIfNotFound: true)!;
        }

        /// <summary>
        /// Tries to open an existing directory.
        /// </summary>
        /// <param name="path">The path of the directory to open. Links in the path are followed.</param>
        /// <param name="handle">When this method returns <see langword="true"/>, the handle to the opened directory.</param>
        /// <param name="policy">The policy the directory must meet.</param>
        /// <returns><see langword="true"/> if the directory was opened; <see langword="false"/> if the directory (or its parent) does not exist.</returns>
        /// <exception cref="UnauthorizedAccessException">Access is denied, or the directory does not meet <paramref name="policy"/>.</exception>
        /// <exception cref="IOException">The path is not a directory.</exception>
        public static bool TryOpen(ReadOnlySpan<char> path, [NotNullWhen(true)] out SafeDirectoryHandle? handle, DirectoryAccessPolicy policy = DirectoryAccessPolicy.None)
        {
            ValidatePath(path);
            ValidatePolicy(policy);

            handle = OpenCore(path, policy, throwIfNotFound: false);
            return handle is not null;
        }

        /// <summary>
        /// Opens or creates a subdirectory of this directory.
        /// </summary>
        /// <param name="name">The name of the subdirectory. Must be a single path segment.</param>
        /// <param name="mode">Specifies whether the subdirectory is opened, created, or both.</param>
        /// <param name="policy">The policy used for a new subdirectory, and required from an existing one.</param>
        /// <returns>A handle to the subdirectory.</returns>
        public SafeDirectoryHandle OpenDirectory(ReadOnlySpan<char> name, DirectoryMode mode = DirectoryMode.Open, DirectoryAccessPolicy policy = DirectoryAccessPolicy.CurrentUser)
        {
            ValidateName(name);
            if (mode is < DirectoryMode.Open or > DirectoryMode.OpenOrCreate)
            {
                throw new ArgumentOutOfRangeException(nameof(mode), SR.ArgumentOutOfRange_Enum);
            }
            ValidatePolicy(policy);
            ObjectDisposedException.ThrowIf(IsClosed, this);

            return OpenDirectoryCore(name, mode, policy);
        }

        /// <summary>
        /// Opens or creates a file in this directory.
        /// </summary>
        /// <param name="name">The name of the file. Must be a single path segment.</param>
        /// <param name="mode">One of the enumeration values that determines how to open or create the file.</param>
        /// <param name="access">A bitwise combination of the enumeration values that determines how the file can be accessed.</param>
        /// <param name="share">A bitwise combination of the enumeration values that determines how the file will be shared by processes.</param>
        /// <param name="options">An object that describes optional file parameters to use.</param>
        /// <param name="preallocationSize">The initial allocation size in bytes for the file.</param>
        /// <param name="policy">The policy used for a new file, and required from an existing one.</param>
        /// <returns>A handle to the file.</returns>
        /// <exception cref="PlatformNotSupportedException"><paramref name="options"/> includes <see cref="FileOptions.DeleteOnClose"/> and the current platform is not Windows.</exception>
        public SafeFileHandle OpenFile(ReadOnlySpan<char> name, FileMode mode = FileMode.Open, FileAccess access = FileAccess.Read, FileShare share = FileShare.Read,
            FileOptions options = FileOptions.None, long preallocationSize = 0, DirectoryAccessPolicy policy = DirectoryAccessPolicy.CurrentUser)
        {
            ValidateName(name);
            System.IO.Strategies.FileStreamHelpers.ValidateArguments(mode, access, share, bufferSize: 0, options, preallocationSize);
            if ((share & FileShare.Inheritable) != 0)
            {
                // Handles created by this type are never inheritable, use ProcessStartInfo.InheritedHandles instead.
                throw new ArgumentOutOfRangeException(nameof(share), SR.ArgumentOutOfRange_Enum);
            }
            ValidatePolicy(policy);
            if ((options & FileOptions.DeleteOnClose) != 0 && !OperatingSystem.IsWindows())
            {
                // Unix has no such feature: .NET emulates it by deleting the file by its path when the handle is disposed,
                // which is not reliable for files opened relative to a directory handle.
                throw new PlatformNotSupportedException(SR.PlatformNotSupported_DeleteOnCloseRelativeToDirectory);
            }
            ObjectDisposedException.ThrowIf(IsClosed, this);

            return OpenFileCore(name, mode, access, share, options, preallocationSize, policy);
        }

        /// <summary>
        /// Deletes a file in this directory. If the file is a link, the link itself is deleted.
        /// </summary>
        /// <param name="name">The name of the file. Must be a single path segment.</param>
        public void DeleteFile(ReadOnlySpan<char> name)
        {
            ValidateName(name);
            ObjectDisposedException.ThrowIf(IsClosed, this);

            DeleteFileCore(name);
        }

        /// <summary>
        /// Deletes a subdirectory of this directory. If the subdirectory is a link, the link itself is deleted.
        /// </summary>
        /// <param name="name">The name of the subdirectory. Must be a single path segment.</param>
        /// <param name="recursive"><see langword="true"/> to delete the subdirectory with its content; <see langword="false"/> to delete it only when it is empty.
        /// Links are never followed.</param>
        public void DeleteDirectory(ReadOnlySpan<char> name, bool recursive = false)
        {
            ValidateName(name);
            ObjectDisposedException.ThrowIf(IsClosed, this);

            DeleteDirectoryCore(name, recursive);
        }

        private static void ValidatePath(ReadOnlySpan<char> path)
        {
            if (path.IsEmpty)
            {
                throw new ArgumentException(SR.Arg_PathEmpty, nameof(path));
            }

            // The OS treats a null character as the end of the path, so it would open a different directory.
            if (path.Contains('\0'))
            {
                throw new ArgumentException(SR.Argument_NullCharInPath, nameof(path));
            }
        }

        private static void ValidateName(ReadOnlySpan<char> name, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(name))] string? paramName = null)
        {
            if (name.IsEmpty || name is "." or ".." || name.ContainsAny(InvalidNameChars))
            {
                throw new ArgumentException(SR.Argument_InvalidDirectoryEntryName, paramName);
            }
        }

        private static void ValidatePolicy(DirectoryAccessPolicy policy)
        {
            if ((policy & ~AllPolicies) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(policy), SR.ArgumentOutOfRange_Enum);
            }

            if (policy != DirectoryAccessPolicy.None && (policy & DirectoryAccessPolicy.CurrentUser) == 0)
            {
                throw new ArgumentException(SR.Argument_InvalidDirectoryAccessPolicy, nameof(policy));
            }
        }
    }
}
