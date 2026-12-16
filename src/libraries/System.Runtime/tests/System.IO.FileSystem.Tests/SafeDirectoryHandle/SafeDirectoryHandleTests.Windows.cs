// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace System.IO.Tests
{
    [PlatformSpecific(TestPlatforms.Windows)]
    public class SafeDirectoryHandleTests_Windows : FileSystemTest
    {
        private static readonly SecurityIdentifier s_currentUser = WindowsIdentity.GetCurrent().User!;
        private static readonly SecurityIdentifier s_administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly SecurityIdentifier s_system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        [Theory]
        [InlineData(DirectoryAccessPolicy.CurrentUser)]
        [InlineData(DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.Administrators)]
        [InlineData(DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.System)]
        [InlineData(DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.Administrators | DirectoryAccessPolicy.System)]
        public void NewEntries_GetExpectedPermissions(DirectoryAccessPolicy policy)
        {
            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using (SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew, policy))
            using (directory.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write, policy: policy))
            {
            }

            string directoryPath = Path.Combine(TestDirectory, name);
            AssertPermissions(new DirectoryInfo(directoryPath).GetAccessControl(), policy);
            AssertPermissions(new FileInfo(Path.Combine(directoryPath, "file.txt")).GetAccessControl(), policy);
        }

        [Fact]
        public void EntriesCreatedByOtherCodeInPrivateDirectory_InheritItsPermissions()
        {
            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using SafeDirectoryHandle directory = parent.OpenDirectory(name, DirectoryMode.CreateNew);

            File.WriteAllText(Path.Combine(TestDirectory, name, "file.txt"), "content");

            using SafeFileHandle file = directory.OpenFile("file.txt", policy: DirectoryAccessPolicy.CurrentUser);
        }

        [Fact]
        public void DirectoryWithInheritedPermissions_MeetsPolicyThatAllowsAdministratorsAndSystem()
        {
            // The test directory inherits its permissions, which give access to SYSTEM and Administrators.
            using SafeDirectoryHandle handle = SafeDirectoryHandle.Open(TestDirectory, DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.Administrators | DirectoryAccessPolicy.System);
            Assert.Throws<UnauthorizedAccessException>(() => SafeDirectoryHandle.Open(TestDirectory, DirectoryAccessPolicy.CurrentUser));
        }

        [Fact]
        public void EntryAccessibleToEveryone_DoesNotMeetThePolicy()
        {
            string name = GetTestFileName();
            using SafeDirectoryHandle parent = SafeDirectoryHandle.Open(TestDirectory);
            using (parent.OpenDirectory(name, DirectoryMode.CreateNew)) { }

            DirectoryInfo info = new DirectoryInfo(Path.Combine(TestDirectory, name));
            DirectorySecurity security = info.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Read, AccessControlType.Allow));
            info.SetAccessControl(security);

            Assert.Throws<UnauthorizedAccessException>(() => parent.OpenDirectory(name, DirectoryMode.Open, DirectoryAccessPolicy.CurrentUser | DirectoryAccessPolicy.Administrators | DirectoryAccessPolicy.System));
        }

        private static void AssertPermissions(FileSystemSecurity security, DirectoryAccessPolicy policy)
        {
            Assert.True(security.AreAccessRulesProtected);
            Assert.Equal(s_currentUser, security.GetOwner(typeof(SecurityIdentifier)));

            FileSystemAccessRule[] rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToArray();

            Assert.All(rules, rule => Assert.Equal(AccessControlType.Allow, rule.AccessControlType));
            Assert.Equal(FileSystemRights.FullControl, Assert.Single(rules, rule => rule.IdentityReference.Equals(s_currentUser)).FileSystemRights);

            FileSystemAccessRule administrators = Assert.Single(rules, rule => rule.IdentityReference.Equals(s_administrators));
            Assert.Equal((policy & DirectoryAccessPolicy.Administrators) != 0 ? FileSystemRights.FullControl : FileSystemRights.ReadPermissions, administrators.FileSystemRights);

            if ((policy & DirectoryAccessPolicy.System) != 0)
            {
                Assert.Equal(FileSystemRights.FullControl, Assert.Single(rules, rule => rule.IdentityReference.Equals(s_system)).FileSystemRights);
                Assert.Equal(3, rules.Length);
            }
            else
            {
                Assert.Equal(2, rules.Length);
            }
        }
    }
}
