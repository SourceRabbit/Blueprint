// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.FileSystem.Local
{
    /// <summary>Stores files on disk beneath a configured directory.</summary>
    public sealed class LocalFileSystem : BlueprintFileSystem
    {
        private readonly string fRootPath;

        /// <summary>Associates the storage directory with its public URL and creates the directory if needed.</summary>
        /// <param name="rootPath">The local directory containing the provider's files.</param>
        /// <param name="publicBaseURL">The absolute HTTP or HTTPS directory URL serving the storage root.</param>
        /// <exception cref="ArgumentNullException">The public base URL is null.</exception>
        /// <exception cref="ArgumentException">The root path or public base URL is invalid.</exception>
        /// <exception cref="IOException">The root is a link or cannot be created as a directory.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the root is denied.</exception>
        public LocalFileSystem(string rootPath, Uri publicBaseURL) : base(publicBaseURL)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            fRootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            ReadAttributes(fRootPath);
            Directory.CreateDirectory(fRootPath);
        }

        /// <inheritdoc/>
        public override Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolvePath(path, out FileAttributes? attributes);
            return Task.FromResult(attributes.HasValue && !attributes.Value.HasFlag(FileAttributes.Directory));
        }

        /// <inheritdoc/>
        public override Task WriteAsync(string path, Stream content, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(content);
            if (!content.CanRead)
            {
                throw new ArgumentException("The content stream must be readable.", nameof(content));
            }

            string destination = ResolvePath(path, out _);
            return WriteFileAsync(destination, content, overwrite, cancellationToken);
        }

        /// <inheritdoc/>
        public override Task BulkWriteAsync(IReadOnlyList<FileWrite> files, bool overwrite = false, Action<string>? fileWritten = null, CancellationToken cancellationToken = default)
        {
            return WriteBatchAsync(files, (path, source) => WriteAsync(path, source, overwrite, cancellationToken), fileWritten, cancellationToken);
        }

        /// <inheritdoc/>
        public override Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = ResolvePath(path, out _);
            return Task.FromResult<Stream>(OpenFile(source));
        }

        /// <inheritdoc/>
        public override async Task CopyAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = ResolvePath(sourcePath, out _);
            string destination = ResolvePath(destinationPath, out _);
            if (Path.GetRelativePath(source, destination) == ".")
            {
                throw new ArgumentException("The source and destination must be different files.", nameof(destinationPath));
            }

            using (FileStream input = OpenFile(source))
            {
                await WriteFileAsync(destination, input, overwrite, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        public override Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = ResolvePath(path, out _);
            try
            {
                File.Delete(destination);
            }
            catch (DirectoryNotFoundException)
            {
                // A missing parent also means the file is absent.
            }
            return Task.CompletedTask;
        }

        /// <summary>Validates each relative name and checks existing components for symbolic links and reparse points.</summary>
        /// <param name="path">The slash-separated path within the storage root.</param>
        /// <param name="attributes">The final entry's attributes, or null when it is missing.</param>
        /// <returns>The validated local file path.</returns>
        /// <exception cref="ArgumentException">The path does not identify a valid relative file name.</exception>
        /// <exception cref="IOException">A component is a link or its attributes cannot be read.</exception>
        private string ResolvePath(string path, out FileAttributes? attributes)
        {
            string[] segments = SplitRelativePath(path);
            string current = fRootPath;
            attributes = ReadAttributes(current);
            foreach (string segment in segments)
            {
                if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || (OperatingSystem.IsWindows() && IsReservedWindowsName(segment)))
                {
                    throw new ArgumentException("The path contains an invalid file name.", nameof(path));
                }
                current = Path.Combine(current, segment);
                attributes = ReadAttributes(current);
            }
            return current;
        }

        /// <summary>Recognizes Windows device names and names whose trailing characters Windows may discard.</summary>
        /// <param name="name">A nonempty path segment.</param>
        /// <returns>True when the segment cannot be used as an ordinary Windows file name.</returns>
        private static bool IsReservedWindowsName(string name)
        {
            int dot = name.IndexOf('.');
            string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
            return name[^1] is '.' or ' ' || stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "123456789¹²³".Contains(stem[3]));
        }

        /// <summary>Reads entry metadata and rejects links before the provider uses the path.</summary>
        /// <param name="path">The local path to inspect.</param>
        /// <returns>The attributes of an existing entry, or null when it or its parent is missing.</returns>
        /// <exception cref="IOException">The entry is a link or reading metadata fails.</exception>
        /// <exception cref="UnauthorizedAccessException">Reading metadata is denied.</exception>
        private static FileAttributes? ReadAttributes(string path)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new IOException("File system links are not supported in the storage path.");
                }
                return attributes;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }

        /// <summary>Opens an asynchronous reader and reports a missing parent as a missing source file.</summary>
        /// <param name="source">The validated source file path.</param>
        /// <returns>An open stream owned by the caller.</returns>
        /// <exception cref="FileNotFoundException">The file or its parent is missing.</exception>
        /// <exception cref="IOException">Opening the file fails.</exception>
        private static FileStream OpenFile(string source)
        {
            try
            {
                return new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (DirectoryNotFoundException exception)
            {
                throw new FileNotFoundException("The source file does not exist.", source, exception);
            }
        }

        /// <summary>Stages a stream beside its destination and publishes it after the write completes.</summary>
        /// <param name="destination">The validated local destination path.</param>
        /// <param name="content">The caller-owned source stream.</param>
        /// <param name="overwrite">Whether the publication may replace an existing file.</param>
        /// <param name="cancellationToken">A token that can cancel the write before publication.</param>
        /// <returns>A task that completes when the destination has been published.</returns>
        /// <exception cref="IOException">Writing or publishing the file fails.</exception>
        /// <exception cref="OperationCanceledException">The write is canceled before publication.</exception>
        private static async Task WriteFileAsync(string destination, Stream content, bool overwrite, CancellationToken cancellationToken)
        {
            string directory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
            try
            {
                await using (output)
                {
                    await content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite);
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
    }
}
