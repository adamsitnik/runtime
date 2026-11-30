// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;

namespace Microsoft.Win32.SafeHandles
{
    // TODO: implement using openat/mkdirat/unlinkat/fstat. Until then, the API is not supported on Unix.
    public sealed partial class SafeDirectoryHandle
    {
        protected override bool ReleaseHandle() => Interop.Sys.Close(handle) == 0;

        public override bool IsInvalid
        {
            get
            {
                long h = (long)handle;
                return h < 0 || h > int.MaxValue;
            }
        }
        private static SafeDirectoryHandle? OpenCore(ReadOnlySpan<char> path, DirectoryAccessPolicy policy, bool throwIfNotFound)
            => throw new PlatformNotSupportedException();

        private SafeDirectoryHandle OpenDirectoryCore(ReadOnlySpan<char> name, DirectoryMode mode, DirectoryAccessPolicy policy)
            => throw new PlatformNotSupportedException();

        private SafeFileHandle OpenFileCore(ReadOnlySpan<char> name, FileMode mode, FileAccess access, FileShare share, FileOptions options, long preallocationSize, DirectoryAccessPolicy policy)
            => throw new PlatformNotSupportedException();

        private void DeleteFileCore(ReadOnlySpan<char> name)
            => throw new PlatformNotSupportedException();

        private void DeleteDirectoryCore(ReadOnlySpan<char> name, bool recursive)
            => throw new PlatformNotSupportedException();
    }
}
