// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.FileSystem
{
    /// <summary>Shares path and stream validation and batch writes between storage providers.</summary>
    internal static class FileSystemOperations
    {
        /// <summary>Checks that the caller supplied a readable source before creating a destination.</summary>
        /// <param name="content">The source stream to validate.</param>
        /// <exception cref="ArgumentNullException">The stream is null.</exception>
        /// <exception cref="ArgumentException">The stream is unreadable.</exception>
        internal static void ValidateWriteContent(Stream content)
        {
            ArgumentNullException.ThrowIfNull(content);
            if (!content.CanRead)
            {
                throw new ArgumentException("The content stream must be readable.", nameof(content));
            }
        }

        /// <summary>Validates the paired streams and file names before a batch is written.</summary>
        /// <param name="streams">The caller-owned source streams.</param>
        /// <param name="finalNames">The corresponding file names within the destination directory.</param>
        /// <exception cref="ArgumentNullException">A list or entry is null.</exception>
        /// <exception cref="ArgumentException">The counts differ, a stream is unreadable, or an entry is not a file name.</exception>
        internal static void ValidateWriteBatch(List<Stream> streams, List<string> finalNames)
        {
            ArgumentNullException.ThrowIfNull(streams);
            ArgumentNullException.ThrowIfNull(finalNames);
            if (streams.Count != finalNames.Count)
            {
                throw new ArgumentException("Provide one final file name for each stream.", nameof(finalNames));
            }
            for (int i = 0; i < streams.Count; i++)
            {
                ValidateWriteContent(streams[i]);
                ValidateFileName(finalNames[i], nameof(finalNames));
            }
        }

        /// <summary>Checks that every batch entry names a single file within the chosen directory.</summary>
        /// <param name="fileNames">The file names supplied for the batch.</param>
        /// <exception cref="ArgumentNullException">The list or an entry is null.</exception>
        /// <exception cref="ArgumentException">An entry is not a valid single file name.</exception>
        internal static void ValidateFileNames(List<string> fileNames)
        {
            ArgumentNullException.ThrowIfNull(fileNames);
            foreach (string name in fileNames)
            {
                ValidateFileName(name, nameof(fileNames));
            }
        }

        /// <summary>Validates a single file name supplied as part of a batch.</summary>
        /// <param name="name">The file name to validate.</param>
        /// <param name="parameterName">The name of the list supplied by the caller.</param>
        /// <exception cref="ArgumentException">The entry is not a single file name.</exception>
        private static void ValidateFileName(string name, string parameterName)
        {
            if (SplitRelativePath(name).Length != 1)
            {
                throw new ArgumentException("Each final name must be a single file name.", parameterName);
            }
        }

        /// <summary>Collects streams in order and closes previously opened streams if a file cannot be opened.</summary>
        /// <param name="paths">The validated paths or file names to read.</param>
        /// <param name="openRead">Opens one independent stream for the specified entry.</param>
        /// <returns>The streams in input order, owned by the caller.</returns>
        /// <exception cref="IOException">A file could not be opened or read.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to a file is denied.</exception>
        internal static List<Stream> ReadBatch(IReadOnlyList<string> paths, Func<string, Stream> openRead)
        {
            List<Stream> streams = new List<Stream>(paths.Count);
            try
            {
                foreach (string path in paths)
                {
                    streams.Add(openRead(path));
                }
                return streams;
            }
            catch
            {
                foreach (Stream stream in streams)
                {
                    stream.Dispose();
                }
                throw;
            }
        }

        /// <summary>Opens one source at a time, publishes it and reports completed destinations in order.</summary>
        /// <param name="files">The batch of files.</param>
        /// <param name="write">Writes a stream through the active provider or session.</param>
        /// <param name="fileWritten">Receives the path of each completed file.</param>
        /// <param name="token">The cancellation token.</param>
        /// <returns>The completion of the batch.</returns>
        /// <exception cref="ArgumentException">A file specification or source stream is invalid.</exception>
        internal static async Task WriteBatchAsync(IReadOnlyList<FileWrite> files, Func<string, Stream, Task> write, Action<string>? fileWritten, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(files);
            token.ThrowIfCancellationRequested();
            foreach (FileWrite file in files)
            {
                token.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(file);
                SplitRelativePath(file.Path);
                ArgumentNullException.ThrowIfNull(file.OpenRead);
                using (Stream source = file.OpenRead())
                {
                    if (source == null || !source.CanRead)
                    {
                        throw new ArgumentException("A batch source must be readable.", nameof(files));
                    }
                    await write(file.Path, source).ConfigureAwait(false);
                    fileWritten?.Invoke(file.Path);
                }
            }
        }

        /// <summary>Validates the shared relative-path syntax and splits the path into names.</summary>
        /// <param name="path">The file path relative to the provider's root.</param>
        /// <returns>The ordered directory and file names.</returns>
        /// <exception cref="ArgumentException">The path is empty, rooted, or contains an invalid segment or separator.</exception>
        internal static string[] SplitRelativePath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (path.Contains('\\') || path.Contains('\0') || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':'))
            {
                throw new ArgumentException("Use a relative file path with forward slashes.", nameof(path));
            }

            string[] segments = path.Split('/');
            if (segments.Any(segment => segment is "" or "." or ".."))
            {
                throw new ArgumentException("The path contains an empty or relative directory name.", nameof(path));
            }
            return segments;
        }
    }
}
