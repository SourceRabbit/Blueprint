// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.FileSystem;

namespace Blueprint.Tests.FileSystem
{
    /// <summary>Shared file creation and batch-write checks for the local and FTP providers.</summary>
    internal abstract class FileSystemTest : BlueprintTest
    {
        /// <summary>Checks direct creation, collision handling and cleanup of an interrupted upload.</summary>
        /// <param name="writeNew">Creates a file directly at its final path.</param>
        /// <param name="exists">Checks for a file on the provider.</param>
        /// <param name="openRead">Opens a file on the provider.</param>
        /// <param name="delete">Deletes the test file.</param>
        /// <returns>The completion of the checks.</returns>
        protected async Task VerifyDirectWriteAsync(Func<string, Stream, Task> writeNew, Func<string, Task<bool>> exists, Func<string, Task<Stream>> openRead, Func<string, Task> delete)
        {
            const string PATH = "direct/photo.png";
            using (InterruptedUpload interrupted = new InterruptedUpload())
            {
                AssertThrows<IOException>(() => writeNew(PATH, interrupted).GetAwaiter().GetResult(), "A source failure must abort the direct write.");
                Assert(!await exists(PATH), "A failed direct write must remove its partial file.");
            }
            using (MemoryStream content = new MemoryStream(new byte[] { 9, 2, 3 }))
            {
                content.Position = 1;
                await writeNew(PATH, content);
                Assert(content.CanRead && content.Position == 3, "Direct writes leave the consumed source open.");
                AssertThrows<IOException>(() => writeNew(PATH, content).GetAwaiter().GetResult(), "A direct write must refuse an existing file.");
            }
            using (Stream saved = await openRead(PATH))
            {
                Assert(saved.ReadByte() == 2 && saved.ReadByte() == 3 && saved.ReadByte() == -1, "A conflicting direct write must preserve the first file.");
            }
            await delete(PATH);
        }

        /// <summary>Fails after emitting part of a caller-owned stream.</summary>
        protected sealed class InterruptedUpload : MemoryStream
        {
            /// <inheritdoc/>
            public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            {
                await destination.WriteAsync(new byte[] { 8 }, cancellationToken);
                throw new IOException("Simulated source read failure.");
            }
        }

        /// <summary>Checks sequential stream ownership, successful notifications and partial failure.</summary>
        /// <param name="writeBatch">Writes the batch and reports each completed path.</param>
        /// <param name="openRead">Opens a file on the provider.</param>
        /// <param name="delete">Deletes a test file.</param>
        /// <returns>The completion of the checks.</returns>
        protected async Task VerifyBulkWritesAsync(Func<FileWrite[], Action<string>, Task> writeBatch, Func<string, Task<Stream>> openRead, Func<string, Task> delete)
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
                await writeBatch(files, written.Add);
            }
            Assert(written.SequenceEqual(new[] { FIRST, SECOND }), "Report each completed path in order.");
            using (Stream input = await openRead(FIRST))
            {
                Assert(input.ReadByte() == 7 && input.ReadByte() == -1, "Bulk writes must consume the remaining stream bytes.");
            }
            await delete(SECOND);
            written.Clear();
            FileWrite[] conflict =
            {
                new FileWrite(SECOND, () => new MemoryStream(new byte[] { 3 })),
                new FileWrite(FIRST, () => new MemoryStream(new byte[] { 0 }))
            };
            AssertThrows<IOException>(() => writeBatch(conflict, written.Add).GetAwaiter().GetResult(), "Create-only batches must reject existing files.");
            Assert(written.SequenceEqual(new[] { SECOND }), "Only successful writes may be reported after a failure.");
            using (Stream input = await openRead(FIRST))
            {
                Assert(input.ReadByte() == 7, "A refused write must preserve the existing destination.");
            }
            await delete(FIRST);
            await delete(SECOND);
        }
    }
}
