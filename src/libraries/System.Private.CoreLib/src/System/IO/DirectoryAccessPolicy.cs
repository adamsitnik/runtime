// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.IO
{
    /// <summary>
    /// Specifies who can access file system entries created by <see cref="Microsoft.Win32.SafeHandles.SafeDirectoryHandle"/>
    /// and what is required from existing entries.
    /// </summary>
    [Flags]
    public enum DirectoryAccessPolicy
    {
        /// <summary>
        /// No checks are performed and new entries get the default permissions provided by the operating system.
        /// </summary>
        None = 0,

        /// <summary>
        /// New entries are owned by and accessible only to the current user.
        /// Existing entries must be owned by the current user and must not be accessible to anybody else.
        /// </summary>
        CurrentUser = 1,

        /// <summary>
        /// On Windows, Administrators are also given full access to new entries and are allowed to access existing entries.
        /// Has no effect on Unix. Must be combined with <see cref="CurrentUser"/>.
        /// </summary>
        Administrators = 2,

        /// <summary>
        /// On Windows, SYSTEM is also given full access to new entries and is allowed to access existing entries.
        /// Has no effect on Unix. Must be combined with <see cref="CurrentUser"/>.
        /// </summary>
        System = 4,
    }
}
