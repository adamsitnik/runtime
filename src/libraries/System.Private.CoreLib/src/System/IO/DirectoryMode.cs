// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.IO
{
    /// <summary>
    /// Specifies how a directory should be opened by <see cref="Microsoft.Win32.SafeHandles.SafeDirectoryHandle.OpenDirectory(ReadOnlySpan{char}, DirectoryMode, DirectoryAccessPolicy)"/>.
    /// </summary>
    public enum DirectoryMode : byte
    {
        /// <summary>
        /// Opens an existing directory. An exception is thrown if the directory does not exist.
        /// </summary>
        Open = 0,

        /// <summary>
        /// Creates a new directory. An exception is thrown if the directory already exists.
        /// </summary>
        CreateNew = 1,

        /// <summary>
        /// Opens the directory if it exists; otherwise, creates a new directory.
        /// </summary>
        OpenOrCreate = 2,
    }
}
