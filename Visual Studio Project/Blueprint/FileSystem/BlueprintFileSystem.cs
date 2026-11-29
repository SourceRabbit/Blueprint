// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.FileSystem
{
    /// <summary>Defines file operations relative to a storage provider's configured root.</summary>
    /// <remarks>Use nonempty relative file paths such as <c>photos/product.jpg</c>. Separate names with a forward slash. Providers must reject absolute paths, backslashes, empty segments, and the segments <c>.</c> and <c>..</c>, and keep all operations within their root.</remarks>
    public abstract class BlueprintFileSystem
    {
        /// <summary>Sets the public URL that serves the provider's storage root.</summary>
        /// <param name="publicBaseURL">The absolute HTTP or HTTPS directory URL, with or without a trailing slash.</param>
        /// <exception cref="ArgumentNullException">The public base URL is null.</exception>
        /// <exception cref="ArgumentException">The URL is not an absolute HTTP or HTTPS address, or includes credentials, a query, or a fragment.</exception>
        protected BlueprintFileSystem(Uri publicBaseURL)
        {
            ArgumentNullException.ThrowIfNull(publicBaseURL);
            if (!publicBaseURL.IsAbsoluteUri || (publicBaseURL.Scheme != Uri.UriSchemeHttp && publicBaseURL.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("The public base URL must be an absolute HTTP or HTTPS URL.", nameof(publicBaseURL));
            }
            if (publicBaseURL.UserInfo.Length != 0 || publicBaseURL.Query.Length != 0 || publicBaseURL.Fragment.Length != 0)
            {
                throw new ArgumentException("The public base URL cannot contain credentials, a query, or a fragment.", nameof(publicBaseURL));
            }
            PublicBaseURL = publicBaseURL.AbsoluteUri.EndsWith('/') ? publicBaseURL : new Uri(publicBaseURL.AbsoluteUri + "/");
        }

        /// <summary>Builds the public URL for a file independently of its existence in storage.</summary>
        /// <param name="path">The unescaped file path relative to the storage root, with forward slashes between names.</param>
        /// <returns>The absolute URL with each file or directory name URL-encoded.</returns>
        /// <exception cref="ArgumentException">The path is invalid.</exception>
        public Uri GetPublicUrl(string path)
        {
            string[] segments = SplitRelativePath(path);
            string encodedPath = string.Join('/', segments.Select(segment => Uri.EscapeDataString(segment)));
            return new Uri(PublicBaseURL, encodedPath);
        }

        /// <summary>Checks whether a relative path currently identifies a file.</summary>
        /// <param name="path">The relative file path to check.</param>
        /// <param name="cancellationToken">A token that can cancel the check.</param>
        /// <returns>A task yielding true if the file exists, or false if the path is missing or identifies a directory.</returns>
        /// <exception cref="ArgumentException">The path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">The provider denies access to check the path.</exception>
        /// <exception cref="IOException">An I/O failure prevents the provider from determining whether the file exists.</exception>
        /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
        public abstract Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>Writes the remaining content of a stream to a file, creating parent directories as needed.</summary>
        /// <param name="path">The relative destination file path.</param>
        /// <param name="content">A readable stream positioned at the first byte to write. The caller retains ownership.</param>
        /// <param name="overwrite">Whether an existing destination file may be replaced.</param>
        /// <param name="cancellationToken">A token that can cancel the write.</param>
        /// <returns>A task that completes when the file has been written.</returns>
        /// <exception cref="ArgumentNullException">The content stream is null.</exception>
        /// <exception cref="ArgumentException">The path is invalid or the stream is unreadable.</exception>
        /// <exception cref="IOException">The destination exists and overwriting is disabled, or the write fails.</exception>
        /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
        public abstract Task WriteAsync(string path, Stream content, bool overwrite = false, CancellationToken cancellationToken = default);

        /// <summary>Writes files in order. The FTP provider uses one authenticated session per nonempty batch.</summary>
        /// <param name="files">The destinations and lazily opened source streams.</param>
        /// <param name="overwrite">Whether to allow replacement of existing files.</param>
        /// <param name="fileWritten">Optional notification after each successful write. Earlier writes survive a subsequent failure.</param>
        /// <param name="cancellationToken">Cancels the current transfer or any remaining writes.</param>
        /// <returns>A task completing after all files have been written.</returns>
        /// <exception cref="IOException">A write fails or a create-only destination already exists.</exception>
        /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
        public abstract Task BulkWriteAsync(IReadOnlyList<FileWrite> files, bool overwrite = false, Action<string>? fileWritten = null, CancellationToken cancellationToken = default);

        /// <summary>Opens one source at a time, publishes it and reports completed destinations in order.</summary>
        /// <param name="files">The batch of files.</param>
        /// <param name="write">Writes a stream through the active provider or session.</param>
        /// <param name="fileWritten">Receives the path of each completed file.</param>
        /// <param name="token">The cancellation token.</param>
        /// <returns>The completion of the batch.</returns>
        /// <exception cref="ArgumentException">A file specification or source stream is invalid.</exception>
        protected static async Task WriteBatchAsync(IReadOnlyList<FileWrite> files, Func<string, Stream, Task> write, Action<string>? fileWritten, CancellationToken token)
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

        /// <summary>Opens a file for reading from its beginning.</summary>
        /// <param name="path">The relative file path to open.</param>
        /// <param name="cancellationToken">A token that can cancel opening the file.</param>
        /// <returns>A task yielding a readable stream that the caller must dispose. The stream may be non-seekable.</returns>
        /// <exception cref="ArgumentException">The path is invalid.</exception>
        /// <exception cref="FileNotFoundException">The source file does not exist.</exception>
        /// <exception cref="IOException">Opening the file fails.</exception>
        /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
        public abstract Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>Copies a file within the same provider, creating destination directories as needed.</summary>
        /// <param name="sourcePath">The relative path of the file to copy.</param>
        /// <param name="destinationPath">The relative path of the new copy.</param>
        /// <param name="overwrite">Whether an existing destination file may be replaced.</param>
        /// <param name="cancellationToken">A token that can cancel the copy.</param>
        /// <returns>A task that completes when the copy has been written.</returns>
        /// <exception cref="ArgumentException">Either path is invalid or both refer to the same file.</exception>
        /// <exception cref="FileNotFoundException">The source file does not exist.</exception>
        /// <exception cref="IOException">The destination exists and overwriting is disabled, or the copy fails.</exception>
        /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
        public abstract Task CopyAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken cancellationToken = default);

        /// <summary>Deletes a file. Deleting a missing file succeeds.</summary>
        /// <param name="path">The relative file path to delete.</param>
        /// <param name="cancellationToken">A token that can cancel the deletion.</param>
        /// <returns>A task that completes when the file is absent.</returns>
        /// <exception cref="ArgumentException">The path is invalid.</exception>
        /// <exception cref="IOException">The file could not be deleted.</exception>
        /// <exception cref="OperationCanceledException">The operation is canceled.</exception>
        public abstract Task DeleteAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>Validates the shared relative-path syntax and splits the path into names.</summary>
        /// <param name="path">The file path relative to the provider's root.</param>
        /// <returns>The ordered directory and file names.</returns>
        /// <exception cref="ArgumentException">The path is empty, rooted, or contains an invalid segment or separator.</exception>
        protected static string[] SplitRelativePath(string path)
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

        /// <summary>The absolute public directory URL for the storage root, including its trailing slash.</summary>
        public Uri PublicBaseURL { get; }
    }
}
