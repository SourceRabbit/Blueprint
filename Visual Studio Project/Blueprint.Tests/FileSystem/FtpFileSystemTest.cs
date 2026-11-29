// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.FileSystem.Ftp;
using FluentFTP;

namespace Blueprint.Tests.FileSystem
{
    /// <summary>Checks the storage contract against a disposable FTP account on loopback.</summary>
    internal sealed class FtpFileSystemTest : FileSystemTest
    {
        /// <inheritdoc/>
        public override void RunTest()
        {
            ResetAssertions();
            int port = int.Parse(Environment.GetEnvironmentVariable("BLUEPRINT_TEST_FTP_PORT") ?? "21");
            string password = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_FTP_PASSWORD") ?? throw new InvalidOperationException("Configure the loopback blueprint test account.");
            string root = "/blueprint-test-" + Guid.NewGuid().ToString("N");
            Uri publicURL = new Uri("https://assets.example/catalog/");
            FtpFileSystem storage = new FtpFileSystem("127.0.0.1", "blueprint", password, root, publicURL, port, false);
            try
            {
                FtpFileSystem tls = new FtpFileSystem("127.0.0.1", "blueprint", password, root, publicURL, port);
                AssertThrows<IOException>(() => tls.FileExistsAsync("photo.png").GetAwaiter().GetResult(), "Explicit FTPS must refuse a plain FTP endpoint.");
                FtpFileSystem wrongLogin = new FtpFileSystem("127.0.0.1", "blueprint", Guid.NewGuid().ToString("N"), root, publicURL, port, false);
                AssertThrows<UnauthorizedAccessException>(() => wrongLogin.FileExistsAsync("photo.png").GetAwaiter().GetResult(), "A failed login must not be reported as a missing file.");
                VerifyTransfersAsync(storage).GetAwaiter().GetResult();
                VerifyBulkWritesAsync(storage).GetAwaiter().GetResult();
                Console.WriteLine($"FTP file system: {getAssertionCount()} assertions passed.");
            }
            finally
            {
                using (FtpClient cleanup = new FtpClient("127.0.0.1", "blueprint", password, port))
                {
                    cleanup.Config.SanitizeUrlEncoding = false;
                    cleanup.Connect();
                    if (cleanup.DirectoryExists(root))
                    {
                        cleanup.DeleteDirectory(root);
                    }
                }
            }
        }

        /// <summary>Checks file operations, public URLs and preservation of an existing file on failure.</summary>
        /// <param name="storage">The provider rooted in the isolated test directory.</param>
        /// <returns>A task completing after verification.</returns>
        private async Task VerifyTransfersAsync(FtpFileSystem storage)
        {
            const string PHOTO = "Products/Photos/φ #50%.png";
            const string HERO = "Categories/HeroImages/hero.png";
            Assert(storage.GetPublicUrl(PHOTO).AbsoluteUri == "https://assets.example/catalog/Products/Photos/%CF%86%20%2350%25.png", "The URL must use the public HTTP host and encode individual names.");
            AssertThrows<ArgumentException>(() => storage.FileExistsAsync("../other").GetAwaiter().GetResult(), "Paths must stay under the FTP root.");
            AssertThrows<ArgumentException>(() => storage.DeleteAsync("name\r\nNOOP").GetAwaiter().GetResult(), "Control characters must be rejected.");
            Assert(!await storage.FileExistsAsync(PHOTO), "A file under a missing parent must be absent.");
            AssertThrows<FileNotFoundException>(() => storage.OpenReadAsync(PHOTO).GetAwaiter().GetResult(), "A missing source must be reported.");
            using (MemoryStream input = new MemoryStream(new byte[] { 99, 42, 37 }))
            {
                input.Position = 1;
                await storage.WriteAsync(PHOTO, input);
                Assert(input.CanRead && input.Position == 3, "Write must consume the remaining bytes and leave the source open.");
            }
            Assert(await storage.FileExistsAsync(PHOTO) && !await storage.FileExistsAsync("Products/Photos"), "Only a regular file must be reported as present.");
            await storage.CopyAsync(PHOTO, HERO);
            AssertThrows<IOException>(() => storage.CopyAsync(PHOTO, HERO).GetAwaiter().GetResult(), "Copy must honor overwrite.");
            AssertThrows<ArgumentException>(() => storage.CopyAsync(PHOTO, PHOTO, true).GetAwaiter().GetResult(), "Copy to the same file must fail.");
            using (Stream copy = await storage.OpenReadAsync(HERO))
            {
                Assert(copy.ReadByte() == 42 && copy.ReadByte() == 37 && copy.ReadByte() == -1, "The remote copy must preserve exactly the remaining source bytes.");
            }
            using (MemoryStream replacement = new MemoryStream(new byte[] { 7 }))
            {
                await storage.WriteAsync(HERO, replacement, true);
            }
            using (InterruptedUpload interrupted = new InterruptedUpload())
            {
                AssertThrows<IOException>(() => storage.WriteAsync(HERO, interrupted, true).GetAwaiter().GetResult(), "A failed input stream must abort publication.");
            }
            using (Stream preserved = await storage.OpenReadAsync(HERO))
            {
                Assert(preserved.ReadByte() == 7 && preserved.ReadByte() == -1, "A failed overwrite must preserve the original.");
            }
            AssertThrows<OperationCanceledException>(() => storage.DeleteAsync(HERO, new CancellationToken(true)).GetAwaiter().GetResult(), "A canceled delete must leave the file intact.");
            await storage.DeleteAsync(HERO);
            await storage.DeleteAsync(HERO);
            Assert(!await storage.FileExistsAsync(HERO), "Repeated deletion must succeed.");
            using (MemoryStream first = new MemoryStream(new byte[] { 1 }))
            using (MemoryStream second = new MemoryStream(new byte[] { 2 }))
            {
                Task[] writes = { storage.WriteAsync(HERO, first), storage.WriteAsync(HERO, second) };
                AssertThrows<IOException>(() => Task.WhenAll(writes).GetAwaiter().GetResult(), "Concurrent create-only writes must report a conflict.");
                Assert(writes.Count(task => task.IsCompletedSuccessfully) == 1, "Exactly one publisher must win the same file name.");
            }
        }

        /// <summary>Fails after emitting part of a caller-owned stream.</summary>
        private sealed class InterruptedUpload : MemoryStream
        {
            /// <inheritdoc/>
            public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            {
                await destination.WriteAsync(new byte[] { 8 }, cancellationToken);
                throw new IOException("Simulated source read failure.");
            }
        }
    }
}
