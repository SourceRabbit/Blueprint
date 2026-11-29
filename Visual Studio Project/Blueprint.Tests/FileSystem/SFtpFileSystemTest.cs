// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.FileSystem.Sftp;
using Renci.SshNet;

namespace Blueprint.Tests.FileSystem
{
    /// <summary>Checks SFTP configuration and, when configured, exercises transfers in a unique remote directory.</summary>
    internal sealed class SFtpFileSystemTest : FileSystemTest
    {
        /// <inheritdoc/>
        public override void RunTest()
        {
            ResetAssertions();
            string pin = "SHA256:" + Convert.ToBase64String(new byte[32]).TrimEnd('=');
            Uri url = new Uri("https://example.org/Assets/");
            SFtpFileSystem offline = new SFtpFileSystem("localhost", "demo", "test", "/assets", url, pin);
            Assert(offline.GetPublicUrl("Products/Photos/φ 1.png").AbsoluteUri.EndsWith("Products/Photos/%CF%86%201.png"), "SFTP paths must use the public HTTPS base and encode file names.");
            AssertThrows<ArgumentException>(() => new SFtpFileSystem("localhost", "demo", "test", "/assets", url, "invalid"), "Reject invalid host key fingerprints.");
            AssertThrows<ArgumentException>(() => offline.FileExistsAsync("../other").GetAwaiter().GetResult(), "Reject paths outside the root.");
            AssertThrows<OperationCanceledException>(() => offline.DeleteAsync("image.png", new CancellationToken(true)).GetAwaiter().GetResult(), "Cancellation must occur before connecting.");

            string? host = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SFTP_HOST");
            if (!string.IsNullOrEmpty(host))
            {
                string username = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SFTP_USER") ?? throw new InvalidOperationException("Set the SFTP test user.");
                string password = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SFTP_PASSWORD") ?? throw new InvalidOperationException("Set the SFTP test password.");
                string root = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SFTP_ROOT") ?? throw new InvalidOperationException("Set an existing SFTP test directory.");
                string fingerprint = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SFTP_HOST_KEY") ?? throw new InvalidOperationException("Set the trusted SFTP test fingerprint.");
                int port = int.Parse(Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SFTP_PORT") ?? "22");
                using (SftpClient fixture = new SftpClient(host, port, username, password))
                {
                    fixture.HostKeyReceived += (sender, key) => key.CanTrust = "SHA256:" + key.FingerPrintSHA256 == fingerprint;
                    fixture.Connect();
                    string directory = root.TrimEnd('/') + "/blueprint-test-" + Guid.NewGuid().ToString("N");
                    fixture.CreateDirectory(directory);
                    try
                    {
                        SFtpFileSystem storage = new SFtpFileSystem(host, username, password, directory, url, fingerprint, port);
                        VerifyTransfersAsync(storage).GetAwaiter().GetResult();
                        VerifyBulkWritesAsync(storage).GetAwaiter().GetResult();
                        Assert(!fixture.ListDirectory(directory + "/photos").Any(entry => entry.IsRegularFile), "Deleting the image must leave no staged files.");
                    }
                    finally
                    {
                        if (fixture.Exists(directory + "/photos"))
                        {
                            foreach (Renci.SshNet.Sftp.ISftpFile entry in fixture.ListDirectory(directory + "/photos"))
                            {
                                if (entry.IsRegularFile)
                                {
                                    fixture.DeleteFile(entry.FullName);
                                }
                            }
                            fixture.DeleteDirectory(directory + "/photos");
                        }
                        if (fixture.Exists(directory + "/copy.png"))
                        {
                            fixture.DeleteFile(directory + "/copy.png");
                        }
                        fixture.DeleteDirectory(directory);
                    }
                }
            }
            Console.WriteLine($"SFTP file system: {getAssertionCount()} assertions passed.");
        }

        /// <summary>Checks nested writes and copies, overwrite policy, owned stream lifetimes and idempotent deletion.</summary>
        /// <param name="storage">The SFTP provider rooted in the disposable fixture.</param>
        /// <returns>A task that completes when the checks finish.</returns>
        private async Task VerifyTransfersAsync(SFtpFileSystem storage)
        {
            const string PHOTO = "photos/original.png";
            const string COPY = "copy.png";
            Assert(!await storage.FileExistsAsync(PHOTO), "A missing parent must report no file.");
            AssertThrows<FileNotFoundException>(() => storage.OpenReadAsync(PHOTO).GetAwaiter().GetResult(), "Missing files must be reported to the caller.");
            using (MemoryStream source = new MemoryStream(new byte[] { 0, 2, 3 }))
            {
                source.Position = 1;
                await storage.WriteAsync(PHOTO, source);
                Assert(source.CanRead && source.Position == 3, "Write must consume only the remaining bytes and leave the stream open.");
            }
            Assert(!await storage.FileExistsAsync("photos"), "A directory must not be reported as a file.");
            await storage.CopyAsync(PHOTO, COPY);
            AssertThrows<IOException>(() => storage.CopyAsync(PHOTO, COPY).GetAwaiter().GetResult(), "An existing destination must survive a create-only copy.");
            using (Stream copy = await storage.OpenReadAsync(COPY))
            {
                Assert(copy.ReadByte() == 2 && copy.ReadByte() == 3 && copy.ReadByte() == -1, "Copy must return the exact source bytes.");
            }
            using (MemoryStream replacement = new MemoryStream(new byte[] { 9 }))
            {
                await storage.WriteAsync(COPY, replacement, true);
            }
            using (Stream copy = await storage.OpenReadAsync(COPY))
            {
                Assert(copy.ReadByte() == 9 && copy.ReadByte() == -1, "Overwrite must replace the complete file.");
            }
            await storage.DeleteAsync(PHOTO);
            await storage.DeleteAsync(PHOTO);
            await storage.DeleteAsync(COPY);
            Assert(!await storage.FileExistsAsync(COPY), "Deleted files must be absent.");
        }
    }
}
