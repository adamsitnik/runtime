// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace System.IO.Tests
{
    [PlatformSpecific(TestPlatforms.AnyUnix & ~TestPlatforms.Browser & ~TestPlatforms.Wasi)]
    public class SafeDirectoryHandleTests_Unix : FileSystemTest
    {
        private const UnixFileMode OwnerOnlyDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private const UnixFileMode OwnerOnlyFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        [Theory]
        [InlineData(DirectoryAccessPolicy.CurrentUser)]
        [InlineData(DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.Administrators | DirectoryAccessPolicy.System)]
        public void NewEntries_AreAccessibleOnlyToTheOwner(DirectoryAccessPolicy policy)
        {
            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using (SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew, policy))
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write, policy: policy))
            {
            }

            Assert.Equal(OwnerOnlyDirectoryMode, File.GetUnixFileMode(Path.Combine(TestDirectory, name)));
            Assert.Equal(OwnerOnlyFileMode, File.GetUnixFileMode(Path.Combine(TestDirectory, name, "file.txt")));
        }

        [Theory]
        [InlineData(UnixFileMode.GroupRead)]
        [InlineData(UnixFileMode.GroupWrite)]
        [InlineData(UnixFileMode.GroupExecute)]
        [InlineData(UnixFileMode.OtherRead)]
        [InlineData(UnixFileMode.OtherWrite)]
        [InlineData(UnixFileMode.OtherExecute)]
        public void ExistingEntriesAccessibleToOthers_DoNotMeetThePolicy(UnixFileMode extraMode)
        {
            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using (SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew))
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }

            string directoryPath = Path.Combine(TestDirectory, name);
            string filePath = Path.Combine(directoryPath, "file.txt");
            File.SetUnixFileMode(filePath, OwnerOnlyFileMode | extraMode);

            using (SafeDirectoryHandle directory = parent.OpenDirectory(name))
            {
                Assert.Throws<UnauthorizedAccessException>(() => directory.OpenFile("file.txt"));
                File.SetUnixFileMode(filePath, OwnerOnlyFileMode);
                using SafeFileHandle file = directory.OpenFile("file.txt");
            }

            File.SetUnixFileMode(directoryPath, OwnerOnlyDirectoryMode | extraMode);
            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenDirectory(name));
            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenDirectory(name, DirectoryMode.OpenOrCreate));
            Assert.Throws<UnauthorizedAccessException>(() => SafeDirectoryHandle.Open(directoryPath, DirectoryAccessPolicy.CurrentUser));
        }

        [Fact]
        public void FileWithMultipleHardLinks_DoesNotMeetThePolicy()
        {
            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew);
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }

            string filePath = Path.Combine(TestDirectory, name, "file.txt");
            Assert.Equal(0, link(filePath, Path.Combine(TestDirectory, GetTestFileName())));

            Assert.Throws<UnauthorizedAccessException>(() => directory.OpenFile("file.txt"));
            Assert.Throws<UnauthorizedAccessException>(() => directory.OpenFile("file.txt", FileMode.Truncate, FileAccess.Write));
            using SafeFileHandle file = directory.OpenFile("file.txt", policy: DirectoryAccessPolicy.None);
        }

        [Fact]
        public void DeleteOnClose_IsNotSupported()
        {
            using SafeDirectoryHandle directory = SafeDirectoryHandle.Open(TestDirectory);

            Assert.Throws<PlatformNotSupportedException>(() => directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write, options: FileOptions.DeleteOnClose));
            Assert.False(File.Exists(Path.Combine(TestDirectory, "file.txt")));
        }

        [ConditionalFact(typeof(PlatformDetection), nameof(PlatformDetection.IsStartingProcessesSupported))]
        [PlatformSpecific(TestPlatforms.OSX)]
        public void EntryWithExtendedAcl_DoesNotMeetThePolicy()
        {
            using SafeDirectoryHandle directory = SafeDirectoryHandle.Open(TestDirectory);
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }

            using (Process chmod = Process.Start("chmod", ["+a", "everyone allow read", Path.Combine(TestDirectory, "file.txt")]))
            {
                chmod.WaitForExit();
                Assert.Equal(0, chmod.ExitCode);
            }

            Assert.Throws<UnauthorizedAccessException>(() => directory.OpenFile("file.txt"));
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int link(string oldpath, string newpath);
    }
}
