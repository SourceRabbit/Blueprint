// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.FileSystem;
using Blueprint.FileSystem.Local;

namespace Blueprint.Tests.FileSystem
{
    /// <summary>Exercises local file storage through the public contract in an isolated directory.</summary>
    internal sealed class LocalFileSystemTest : FileSystemTest
    {
        /// <inheritdoc/>
        public override void RunTest()
        {
            ResetAssertions();
            DirectoryInfo temporary = Directory.CreateTempSubdirectory("Blueprint-FileSystem-");
            try
            {
                string root = Path.Combine(temporary.FullName, "storage");
                LocalFileSystem storage = new LocalFileSystem(root, new Uri("http://localhost:5051/assets"));
                VerifyPublicUrls(storage, root);
                VerifyFileOperationsAsync(storage, root).GetAwaiter().GetResult();
                VerifyDirectWriteAsync((path, content) => storage.WriteNewDirectAsync(path, content), path => storage.FileExistsAsync(path), path => storage.OpenReadAsync(path), path => storage.DeleteAsync(path)).GetAwaiter().GetResult();
                VerifyBulkWritesAsync((files, report) => storage.BulkWriteAsync(files, fileWritten: report), path => storage.OpenReadAsync(path), path => storage.DeleteAsync(path)).GetAwaiter().GetResult();
                VerifyPaths(storage, temporary.FullName, root);
                Console.WriteLine($"Local file system checks passed ({getAssertionCount()} assertions).");
            }
            finally
            {
                temporary.Delete(true);
            }
        }

        /// <summary>Checks the public address of the storage root and the mapping from raw file names to browser URLs.</summary>
        /// <param name="storage">The provider configured with the site's public assets URL.</param>
        /// <param name="root">The local storage directory used for constructor checks.</param>
        private void VerifyPublicUrls(BlueprintFileSystem storage, string root)
        {
            Assert(storage.GetPublicUrl("Products/Photos/1.png").AbsoluteUri == "http://localhost:5051/assets/Products/Photos/1.png", "Photo URLs must use the configured host, port, directory, and file name.");
            Assert(storage.GetPublicUrl("photos/φ #1+50%.png").AbsoluteUri == "http://localhost:5051/assets/photos/%CF%86%20%231%2B50%25.png", "File names must preserve Unicode and URL delimiters through encoding.");
            Assert(storage.GetPublicUrl("photos/a%2Fb.png").AbsoluteUri.EndsWith("/photos/a%252Fb.png", StringComparison.Ordinal), "A literal percent sign must remain part of the file name.");

            BlueprintFileSystem site = new LocalFileSystem(root, new Uri("https://site.example/shop/assets/"));
            Assert(site.GetPublicUrl("Products/Photos/1.png").AbsoluteUri == "https://site.example/shop/assets/Products/Photos/1.png", "An HTTPS directory URL must keep its configured path and origin.");
            AssertThrows<ArgumentNullException>(() => new LocalFileSystem(root, null!), "Every provider must have a public base URL.");
            AssertThrows<ArgumentException>(() => new LocalFileSystem(root, new Uri("/assets", UriKind.Relative)), "A relative public base URL must be rejected.");
            string[] invalidURLs = { "ftp://site.example/assets/", "https://user:password@site.example/assets/", "https://site.example/assets/?x=1", "https://site.example/assets/#photo" };
            foreach (string invalidURL in invalidURLs)
            {
                AssertThrows<ArgumentException>(() => new LocalFileSystem(root, new Uri(invalidURL)), "The constructor must require a public HTTP or HTTPS directory URL.");
            }
        }

        /// <summary>Checks streamed reads, publication, copy conflicts, cancellation, and deletion.</summary>
        /// <param name="storage">The provider under test.</param>
        /// <param name="root">The directory used to verify physical file contents.</param>
        /// <returns>A task that completes after the file checks.</returns>
        private async Task VerifyFileOperationsAsync(LocalFileSystem storage, string root)
        {
            const string PHOTO = "photos/original.jpg";
            const string COPY = "copies/photo.jpg";
            Assert(!await storage.FileExistsAsync(PHOTO), "A file under a missing parent must be absent.");
            AssertThrows<FileNotFoundException>(() => storage.OpenReadAsync(PHOTO).GetAwaiter().GetResult(), "A missing parent must report a missing source.");
            using (MemoryStream input = new MemoryStream(new byte[] { 99, 10, 20 }))
            {
                input.Position = 1;
                await storage.WriteAsync(PHOTO, input);
                Assert(input.CanRead && input.Position == 3, "Writing must consume the remaining bytes and leave the source open.");
            }
            Assert(await storage.FileExistsAsync(PHOTO) && !await storage.FileExistsAsync("photos"), "Only the file must be reported as present.");
            using (Stream read = await storage.OpenReadAsync(PHOTO))
            {
                Assert(read.ReadByte() == 10 && read.ReadByte() == 20 && read.ReadByte() == -1, "Reading must start at the first stored byte.");
            }
            await storage.CopyAsync(PHOTO, COPY);
            string destination = Path.Combine(root, COPY);
            Assert(File.ReadAllBytes(destination).SequenceEqual(new byte[] { 10, 20 }), "Copy must create the parent and preserve the file contents.");
            AssertThrows<IOException>(() => storage.CopyAsync(PHOTO, COPY).GetAwaiter().GetResult(), "Copy must honor the default overwrite policy.");
            AssertThrows<ArgumentException>(() => storage.CopyAsync(PHOTO, PHOTO, true).GetAwaiter().GetResult(), "Copy to the same path must fail.");
            using (MemoryStream replacement = new MemoryStream(new byte[] { 30 }))
            {
                AssertThrows<IOException>(() => storage.WriteAsync(COPY, replacement).GetAwaiter().GetResult(), "Write must honor the default overwrite policy.");
                Assert(File.ReadAllBytes(destination).SequenceEqual(new byte[] { 10, 20 }), "A refused overwrite must preserve the original.");
                replacement.Position = 0;
                await storage.WriteAsync(COPY, replacement, true);
                Assert(File.ReadAllBytes(destination).SequenceEqual(new byte[] { 30 }), "Explicit overwrite must replace all previous bytes.");
            }
            using (InterruptedStream interrupted = new InterruptedStream())
            {
                AssertThrows<IOException>(() => storage.WriteAsync(COPY, interrupted, true).GetAwaiter().GetResult(), "An interrupted upload must report failure.");
                Assert(File.ReadAllBytes(destination).SequenceEqual(new byte[] { 30 }), "An interrupted upload must preserve the previous file.");
                Assert(Directory.GetFiles(Path.GetDirectoryName(destination)!).Length == 1, "An interrupted upload must clean up its temporary file.");
            }
            AssertThrows<OperationCanceledException>(() => storage.DeleteAsync(COPY, new CancellationToken(true)).GetAwaiter().GetResult(), "A canceled delete must fail before removing the file.");
            await storage.CopyAsync(PHOTO, COPY, true);
            Assert(File.ReadAllBytes(destination).SequenceEqual(new byte[] { 10, 20 }), "Copy with overwrite must publish the new contents.");
            await storage.DeleteAsync(COPY);
            await storage.DeleteAsync(COPY);
            await storage.DeleteAsync("missing/child.jpg");
            Assert(!await storage.FileExistsAsync(COPY) && await storage.FileExistsAsync(PHOTO), "Repeated deletion must preserve the original source.");
        }

        /// <summary>Checks relative path rules and rejects directory links on systems that allow their creation.</summary>
        /// <param name="storage">The provider under test.</param>
        /// <param name="temporary">The parent directory used as a link target.</param>
        /// <param name="root">The provider's root directory.</param>
        private void VerifyPaths(LocalFileSystem storage, string temporary, string root)
        {
            string[] invalid = { "", ".", "..", "../photo", "photos/../photo", "photos//photo", "photos/./photo", "photos/", "/photo", "C:/photo", @"photos\photo" };
            foreach (string path in invalid)
            {
                AssertThrows<ArgumentException>(() => storage.FileExistsAsync(path).GetAwaiter().GetResult(), $"Invalid relative path accepted: '{path}'.");
                AssertThrows<ArgumentException>(() => storage.GetPublicUrl(path), $"Invalid relative path accepted for a public URL: '{path}'.");
            }

            if (OperatingSystem.IsWindows())
            {
                AssertThrows<ArgumentException>(() => storage.FileExistsAsync("NUL.jpg").GetAwaiter().GetResult(), "Windows device names must be rejected.");
                AssertThrows<ArgumentException>(() => storage.FileExistsAsync("photos/.. /photo").GetAwaiter().GetResult(), "Windows name normalization must not change the path.");
            }

            string link = Path.Combine(root, "linked");
            try
            {
                Directory.CreateSymbolicLink(link, temporary);
            }
            catch (IOException exception) when (OperatingSystem.IsWindows() && (exception.HResult & 0xffff) == 1314)
            {
                Console.WriteLine("Directory link check skipped: the account lacks the Windows symbolic link privilege.");
                return;
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                Console.WriteLine("Directory link check skipped: access to create a symbolic link was denied.");
                return;
            }
            try
            {
                AssertThrows<IOException>(() => storage.WriteAsync("linked/outside.jpg", Stream.Null).GetAwaiter().GetResult(), "A directory link must not redirect a write.");
                Assert(!File.Exists(Path.Combine(temporary, "outside.jpg")), "Writing through a directory link must leave its target untouched.");
            }
            finally
            {
                Directory.Delete(link);
            }
        }

        /// <summary>Models an upload whose source fails after providing some bytes.</summary>
        private sealed class InterruptedStream : MemoryStream
        {
            /// <inheritdoc/>
            public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            {
                await destination.WriteAsync(new byte[] { 40 }, cancellationToken);
                throw new IOException("The test upload was interrupted.");
            }
        }
    }
}
