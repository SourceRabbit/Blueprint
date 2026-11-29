// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.FileSystem;

namespace Blueprint.Tests.FileSystem
{
    /// <summary>Shared batch-write contract checks for the local, FTP and SFTP providers.</summary>
    internal abstract class FileSystemTest : BlueprintTest
    {
        /// <summary>Checks sequential stream ownership, successful notifications and partial failure.</summary>
        /// <param name="storage">An isolated provider under test.</param>
        /// <returns>The completion of the checks.</returns>
        protected async Task VerifyBulkWritesAsync(BlueprintFileSystem storage)
        {
            const string FIRST = "batch-first.png";
            const string SECOND = "batch-second.png";
            List<string> written = new List<string>();
            using (MemoryStream first = new MemoryStream(new byte[] { 9, 7 }))
            {
                first.Position = 1;
                FileWrite[] files =
                {
                    new FileWrite(FIRST, () => first),
                    new FileWrite(SECOND, () =>
                    {
                        Assert(!first.CanRead, "Open the next source after disposing the previous stream.");
                        return new MemoryStream(new byte[] { 5 });
                    })
                };
                await storage.BulkWriteAsync(files, fileWritten: written.Add);
            }
            Assert(written.SequenceEqual(new[] { FIRST, SECOND }), "Report each completed path in order.");
            using (Stream input = await storage.OpenReadAsync(FIRST))
            {
                Assert(input.ReadByte() == 7 && input.ReadByte() == -1, "Bulk writes must consume the remaining stream bytes.");
            }
            await storage.DeleteAsync(SECOND);
            written.Clear();
            FileWrite[] conflict =
            {
                new FileWrite(SECOND, () => new MemoryStream(new byte[] { 3 })),
                new FileWrite(FIRST, () => new MemoryStream(new byte[] { 0 }))
            };
            AssertThrows<IOException>(() => storage.BulkWriteAsync(conflict, fileWritten: written.Add).GetAwaiter().GetResult(), "Create-only batches must reject existing files.");
            Assert(written.SequenceEqual(new[] { SECOND }), "Only successful writes may be reported after a failure.");
            using (Stream input = await storage.OpenReadAsync(FIRST))
            {
                Assert(input.ReadByte() == 7, "A refused write must preserve the existing destination.");
            }
            await storage.DeleteAsync(FIRST);
            await storage.DeleteAsync(SECOND);
        }
    }
}
