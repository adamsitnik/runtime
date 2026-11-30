// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Win32.SafeHandles;
using Xunit;

namespace System.IO.Tests
{
    [PlatformSpecific(~TestPlatforms.Browser)]
    public class SafeDirectoryHandleTests : FileSystemTest
    {
        [Fact]
        public void Open_DoesNotExist_Throws()
        {
            string path = GetTestFilePath();

            Assert.Throws<DirectoryNotFoundException>(() => SafeDirectoryHandle.Open(path));
            Assert.False(SafeDirectoryHandle.TryOpen(path, out SafeDirectoryHandle? handle));
            Assert.Null(handle);
            Assert.False(SafeDirectoryHandle.TryOpen(Path.Combine(path, "child"), out handle)); // missing parent
            Assert.Null(handle);
        }

        [Fact]
        public void Open_File_ThrowsIOException()
        {
            string path = GetTestFilePath();
            File.WriteAllText(path, "content");

            Assert.Throws<IOException>(() => SafeDirectoryHandle.Open(path));
            Assert.Throws<IOException>(() => SafeDirectoryHandle.TryOpen(path, out _));
        }

        [Fact]
        public void Open_LongAndRelativePaths()
        {
            string longPath = Path.Combine(TestDirectory, new string('a', 200), new string('b', 200));
            Directory.CreateDirectory(longPath);
            using (SafeDirectoryHandle directory = SafeDirectoryHandle.Open(longPath))
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }
            Assert.True(File.Exists(Path.Combine(longPath, "file.txt")));

            using (SafeDirectoryHandle directory = SafeDirectoryHandle.Open(Path.GetRelativePath(Environment.CurrentDirectory, TestDirectory)))
            using (directory.OpenFile("relative.txt", FileMode.CreateNew, FileAccess.Write)) { }
            Assert.True(File.Exists(Path.Combine(TestDirectory, "relative.txt")));
        }

        [Fact]
        public void Open_InvalidPath_Throws()
        {
            AssertExtensions.Throws<ArgumentException>("path", () => SafeDirectoryHandle.Open(ReadOnlySpan<char>.Empty));
            // Without the check, the OS would open the path up to the null character.
            AssertExtensions.Throws<ArgumentException>("path", () => SafeDirectoryHandle.Open(TestDirectory + "\0suffix"));
            AssertExtensions.Throws<ArgumentException>("path", () => SafeDirectoryHandle.TryOpen(TestDirectory + "\0suffix", out _));
        }

        [Theory]
        [InlineData(DirectoryAccessPolicy.Administrators)]
        [InlineData(DirectoryAccessPolicy.System)]
        [InlineData(DirectoryAccessPolicy.Administrators | DirectoryAccessPolicy.System)]
        public void PolicyWithoutCurrentUser_Throws(DirectoryAccessPolicy policy)
        {
            using SafeDirectoryHandle directory = SafeDirectoryHandle.Open(TestDirectory);

            AssertExtensions.Throws<ArgumentException>("policy", () => SafeDirectoryHandle.Open(TestDirectory, policy));
            AssertExtensions.Throws<ArgumentException>("policy", () => directory.OpenDirectory("name", DirectoryMode.OpenOrCreate, policy));
            AssertExtensions.Throws<ArgumentException>("policy", () => directory.OpenFile("name", FileMode.OpenOrCreate, FileAccess.Write, policy: policy));
        }

        [Fact]
        public void InvalidEnumValues_Throw()
        {
            using SafeDirectoryHandle directory = SafeDirectoryHandle.Open(TestDirectory);

            AssertExtensions.Throws<ArgumentOutOfRangeException>("policy", () => SafeDirectoryHandle.Open(TestDirectory, (DirectoryAccessPolicy)8));
            AssertExtensions.Throws<ArgumentOutOfRangeException>("mode", () => directory.OpenDirectory("name", (DirectoryMode)3));
            AssertExtensions.Throws<ArgumentOutOfRangeException>("share", () => directory.OpenFile("name", FileMode.OpenOrCreate, FileAccess.Write, FileShare.Inheritable));
        }

        public static TheoryData<string> InvalidNames()
        {
            TheoryData<string> data = new() { "", ".", "..", "a/b", "/a", "a\0b" };
            if (OperatingSystem.IsWindows())
            {
                data.Add(@"a\b");
                data.Add(@"C:\a");
            }
            return data;
        }

        [Theory]
        [MemberData(nameof(InvalidNames))]
        public void InvalidName_Throws(string name)
        {
            using SafeDirectoryHandle directory = SafeDirectoryHandle.Open(TestDirectory);

            AssertExtensions.Throws<ArgumentException>("name", () => directory.OpenDirectory(name, DirectoryMode.OpenOrCreate));
            AssertExtensions.Throws<ArgumentException>("name", () => directory.OpenFile(name, FileMode.OpenOrCreate, FileAccess.Write));
            AssertExtensions.Throws<ArgumentException>("name", () => directory.DeleteFile(name));
            AssertExtensions.Throws<ArgumentException>("name", () => directory.DeleteDirectory(name));
        }

        [Fact]
        public void DisposedHandle_Throws()
        {
            SafeDirectoryHandle directory = SafeDirectoryHandle.Open(TestDirectory);
            directory.Dispose();

            Assert.Throws<ObjectDisposedException>(() => directory.OpenDirectory("name", DirectoryMode.OpenOrCreate));
            Assert.Throws<ObjectDisposedException>(() => directory.OpenFile("name", FileMode.OpenOrCreate, FileAccess.Write));
            Assert.Throws<ObjectDisposedException>(() => directory.DeleteFile("name"));
            Assert.Throws<ObjectDisposedException>(() => directory.DeleteDirectory("name"));
        }

        [Theory]
        [InlineData(DirectoryAccessPolicy.None)]
        [InlineData(DirectoryAccessPolicy.CurrentUser)]
        public void OpenDirectory_Modes(DirectoryAccessPolicy policy)
        {
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            string name = GetTestFileName();

            Assert.Throws<DirectoryNotFoundException>(() => parent.OpenDirectory(name, DirectoryMode.Open, policy));
            Assert.False(Directory.Exists(Path.Combine(TestDirectory, name)));

            using (SafeDirectoryHandle created = parent.OpenDirectory(name, DirectoryMode.CreateNew, policy))
            {
                Assert.False(created.IsInvalid);
            }
            Assert.True(Directory.Exists(Path.Combine(TestDirectory, name)));

            Assert.Throws<IOException>(() => parent.OpenDirectory(name, DirectoryMode.CreateNew, policy));

            using (SafeDirectoryHandle opened = parent.OpenDirectory(name, DirectoryMode.Open, policy))
            using (SafeDirectoryHandle openedOrCreated = parent.OpenDirectory(name, DirectoryMode.OpenOrCreate, policy))
            {
                Assert.False(opened.IsInvalid);
                Assert.False(openedOrCreated.IsInvalid);
            }

            string otherName = GetTestFileName();
            using (parent.OpenDirectory(otherName, DirectoryMode.OpenOrCreate, policy))
            {
                Assert.True(Directory.Exists(Path.Combine(TestDirectory, otherName)));
            }
        }

        [Theory]
        [InlineData(DirectoryAccessPolicy.None)]
        [InlineData(DirectoryAccessPolicy.CurrentUser)]
        public void OpenFile_WriteAndRead(DirectoryAccessPolicy policy)
        {
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using SafeDirectoryHandle directory = parent.OpenDirectory(GetTestFileName(), DirectoryMode.CreateNew, policy);

            Assert.Throws<FileNotFoundException>(() => directory.OpenFile("file.txt", FileMode.Open, policy: policy));

            using (SafeFileHandle file = directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write, policy: policy))
            using (FileStream stream = new FileStream(file, FileAccess.Write))
            {
                stream.Write(TestBuffer);
            }

            Assert.Throws<IOException>(() => directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write, policy: policy));

            using (SafeFileHandle file = directory.OpenFile("file.txt", policy: policy))
            {
                Assert.Equal(TestBuffer.Length, RandomAccess.GetLength(file));
                byte[] buffer = new byte[TestBuffer.Length];
                Assert.Equal(TestBuffer.Length, RandomAccess.Read(file, buffer, fileOffset: 0));
                Assert.Equal(TestBuffer, buffer);
            }
        }

        [Theory]
        [InlineData(FileMode.Create, DirectoryAccessPolicy.None)]
        [InlineData(FileMode.Truncate, DirectoryAccessPolicy.None)]
        [InlineData(FileMode.Create, DirectoryAccessPolicy.CurrentUser)]
        [InlineData(FileMode.Truncate, DirectoryAccessPolicy.CurrentUser)]
        public void OpenFile_TruncatesExistingFile(FileMode mode, DirectoryAccessPolicy policy)
        {
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using SafeDirectoryHandle directory = parent.OpenDirectory(GetTestFileName(), DirectoryMode.CreateNew, policy);

            using (SafeFileHandle file = directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write, policy: policy))
            {
                RandomAccess.Write(file, TestBuffer, fileOffset: 0);
            }

            using (SafeFileHandle file = directory.OpenFile("file.txt", mode, FileAccess.Write, policy: policy))
            {
                Assert.Equal(0, RandomAccess.GetLength(file));
            }
        }

        [Fact]
        public void ExistingEntriesCreatedWithDefaultPermissions_DoNotMeetCurrentUserPolicy()
        {
            // Directory.CreateDirectory inherits permissions from the parent on Windows (which include SYSTEM and Administrators)
            // and uses the umask on Unix (which allows reading by others).
            string name = GetTestFileName();
            Directory.CreateDirectory(Path.Combine(TestDirectory, name));
            File.WriteAllText(Path.Combine(TestDirectory, "file.txt"), "content");

            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);

            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenDirectory(name, DirectoryMode.Open, DirectoryAccessPolicy.CurrentUser));
            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenDirectory(name, DirectoryMode.OpenOrCreate, DirectoryAccessPolicy.CurrentUser));
            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenFile("file.txt", FileMode.Open, policy: DirectoryAccessPolicy.CurrentUser));
            Assert.Throws<UnauthorizedAccessException>(() => SafeDirectoryHandle.Open(Path.Combine(TestDirectory, name), DirectoryAccessPolicy.CurrentUser));

            // None skips all the checks, it is what the migration of existing data needs.
            using SafeDirectoryHandle legacy = parent.OpenDirectory(name, DirectoryMode.Open, DirectoryAccessPolicy.None);
            using SafeFileHandle legacyFile = parent.OpenFile("file.txt", FileMode.Open, policy: DirectoryAccessPolicy.None);
        }

        [Fact]
        public void OpenFile_DoesNotTruncateFileThatDoesNotMeetThePolicy()
        {
            string path = Path.Combine(TestDirectory, "file.txt");
            File.WriteAllBytes(path, TestBuffer);

            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);

            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenFile("file.txt", FileMode.Create, FileAccess.Write, policy: DirectoryAccessPolicy.CurrentUser));
            Assert.Equal(TestBuffer, File.ReadAllBytes(path));
        }

        [Fact]
        public void HandleKeepsPointingToTheSameDirectoryAfterRename()
        {
            string originalPath = GetTestFilePath();
            string newPath = GetTestFilePath();

            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using SafeDirectoryHandle directory = parent.OpenDirectory(Path.GetFileName(originalPath), DirectoryMode.CreateNew);

            // The handle does not prevent renaming the directory, the same as on Unix.
            Directory.Move(originalPath, newPath);
            // Somebody else creates a directory with the original name.
            Directory.CreateDirectory(originalPath);

            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }

            Assert.True(File.Exists(Path.Combine(newPath, "file.txt")));
            Assert.False(File.Exists(Path.Combine(originalPath, "file.txt")));
        }

        [Fact]
        public void DeleteFile()
        {
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            string name = GetTestFileName();
            using SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew);
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }

            directory.DeleteFile("file.txt");

            Assert.False(File.Exists(Path.Combine(TestDirectory, name, "file.txt")));
            Assert.Throws<FileNotFoundException>(() => directory.OpenFile("file.txt"));
            Assert.Throws<FileNotFoundException>(() => directory.DeleteFile("file.txt"));
        }

        [Fact]
        public void DeleteDirectory()
        {
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            string name = GetTestFileName();
            using (SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew))
            {
                using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write)) { }
                using SafeDirectoryHandle subdirectory = directory.OpenDirectory("subdirectory", DirectoryMode.CreateNew);
                using (subdirectory.OpenFile("nested.txt", FileMode.CreateNew, FileAccess.Write)) { }
            }

            Assert.Throws<IOException>(() => parent.DeleteDirectory(name, recursive: false)); // not empty
            Assert.True(Directory.Exists(Path.Combine(TestDirectory, name)));

            parent.DeleteDirectory(name, recursive: true);

            Assert.False(Directory.Exists(Path.Combine(TestDirectory, name)));
            Assert.Throws<DirectoryNotFoundException>(() => parent.DeleteDirectory(name));
        }

        [Fact]
        public void DeleteDirectory_Empty()
        {
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            string name = GetTestFileName();
            using (parent.OpenDirectory(name, DirectoryMode.CreateNew)) { }

            parent.DeleteDirectory(name);

            Assert.False(Directory.Exists(Path.Combine(TestDirectory, name)));
        }

        [ConditionalFact(typeof(MountHelper), nameof(MountHelper.CanCreateSymbolicLinks))]
        public void Links_AreNotFollowed()
        {
            string targetDirectory = GetTestFilePath();
            Directory.CreateDirectory(targetDirectory);
            string targetFile = Path.Combine(targetDirectory, "target.txt");
            File.WriteAllBytes(targetFile, TestBuffer);

            string directoryPath = GetTestFilePath();
            Directory.CreateDirectory(directoryPath);
            Directory.CreateSymbolicLink(Path.Combine(directoryPath, "directoryLink"), targetDirectory);
            File.CreateSymbolicLink(Path.Combine(directoryPath, "fileLink"), targetFile);

            using SafeDirectoryHandle directory = SafeDirectoryHandle.Open(directoryPath);

            Assert.Throws<IOException>(() => directory.OpenDirectory("directoryLink", DirectoryMode.Open, DirectoryAccessPolicy.None));
            Assert.Throws<IOException>(() => directory.OpenDirectory("directoryLink", DirectoryMode.OpenOrCreate, DirectoryAccessPolicy.None));
            Assert.Throws<IOException>(() => directory.OpenFile("fileLink", FileMode.Open, policy: DirectoryAccessPolicy.None));
            Assert.Throws<IOException>(() => directory.OpenFile("fileLink", FileMode.Create, FileAccess.Write, policy: DirectoryAccessPolicy.None));
            Assert.Equal(TestBuffer, File.ReadAllBytes(targetFile));

            // Deleting removes the links, not their targets.
            directory.DeleteFile("fileLink");
            directory.DeleteDirectory("directoryLink");
            Assert.Equal(TestBuffer, File.ReadAllBytes(targetFile));
            Assert.False(File.Exists(Path.Combine(directoryPath, "fileLink")));
            Assert.False(Directory.Exists(Path.Combine(directoryPath, "directoryLink")));
        }

        [ConditionalFact(typeof(MountHelper), nameof(MountHelper.CanCreateSymbolicLinks))]
        public void DeleteDirectory_Recursive_DoesNotFollowLinks()
        {
            string targetDirectory = GetTestFilePath();
            Directory.CreateDirectory(targetDirectory);
            string targetFile = Path.Combine(targetDirectory, "target.txt");
            File.WriteAllBytes(targetFile, TestBuffer);

            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using (parent.OpenDirectory(name, DirectoryMode.CreateNew)) { }
            Directory.CreateSymbolicLink(Path.Combine(TestDirectory, name, "directoryLink"), targetDirectory);
            File.CreateSymbolicLink(Path.Combine(TestDirectory, name, "fileLink"), targetFile);

            parent.DeleteDirectory(name, recursive: true);

            Assert.False(Directory.Exists(Path.Combine(TestDirectory, name)));
            Assert.Equal(TestBuffer, File.ReadAllBytes(targetFile));
        }
    }
}
