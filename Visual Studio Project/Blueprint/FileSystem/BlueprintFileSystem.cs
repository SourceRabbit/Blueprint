// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.FileSystem
{
    /// <summary>Resolves relative file paths against a storage provider's public URL.</summary>
    /// <remarks>Use nonempty relative file paths such as <c>photos/product.jpg</c>. Separate names with a forward slash. Providers must reject absolute paths, backslashes, empty segments, and the segments <c>.</c> and <c>..</c>, and keep all operations within their root.</remarks>
    public abstract class BlueprintFileSystem
    {
        private readonly Uri fPublicBaseURL;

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
            fPublicBaseURL = publicBaseURL.AbsoluteUri.EndsWith('/') ? publicBaseURL : new Uri(publicBaseURL.AbsoluteUri + "/");
        }

        /// <summary>Checks whether a file exists at a path relative to this provider's root.</summary>
        /// <param name="path">The relative file path, with forward slashes between names.</param>
        /// <returns>True for a file, or false for a missing path or a directory.</returns>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The path contains a link or its metadata cannot be read.</exception>
        public abstract bool FileExists(string path);

        /// <summary>Checks whether a directory exists at a path relative to this provider's root.</summary>
        /// <param name="path">The relative directory path, with forward slashes between names.</param>
        /// <returns>True for a directory, or false for a missing path or a file.</returns>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Authentication with the provider fails.</exception>
        /// <exception cref="IOException">The provider cannot complete the check.</exception>
        public abstract bool DirectoryExists(string path);

        /// <summary>Lists the names of files directly inside the specified directory.</summary>
        /// <param name="path">The directory path relative to the provider's root.</param>
        /// <returns>The file names without directory prefixes, or an empty list if the directory contains no files.</returns>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or directory is denied.</exception>
        /// <exception cref="IOException">The directory is missing or cannot be listed.</exception>
        public abstract List<string> GetFiles(string path);

        /// <summary>Lists the names of the immediate subdirectories of the specified directory.</summary>
        /// <param name="path">The directory path relative to the provider's root.</param>
        /// <returns>The subdirectory names without path prefixes, or an empty list if there are no subdirectories.</returns>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or directory is denied.</exception>
        /// <exception cref="IOException">The directory is missing or cannot be listed.</exception>
        public abstract List<string> GetDirectories(string path);

        /// <summary>Requests creation of the specified directory directly.</summary>
        /// <param name="path">The relative directory path, with forward slashes between names.</param>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The provider cannot create the directory.</exception>
        public abstract void CreateDirectory(string path);

        /// <summary>Deletes the specified directory without checking whether it exists first.</summary>
        /// <param name="path">The directory path relative to the provider's root.</param>
        /// <param name="recursiveDelete">True to delete the directory and its contents. By default the directory must be empty.</param>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The directory is missing, contains entries when recursive deletion is disabled, or cannot be deleted.</exception>
        public abstract void DeleteDirectory(string path, bool recursiveDelete = false);

        /// <summary>Opens the specified file for reading without checking whether it exists first.</summary>
        /// <param name="path">The file path relative to the provider's root.</param>
        /// <returns>A readable stream starting at the first byte. The caller must dispose it.</returns>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or file is denied.</exception>
        /// <exception cref="IOException">The file is missing or cannot be opened for reading.</exception>
        public abstract Stream ReadFile(string path);

        /// <summary>Opens the named files in one directory for reading, in list order.</summary>
        /// <param name="path">The directory path relative to the provider's root.</param>
        /// <param name="fileNames">The file names to read, without directory separators.</param>
        /// <returns>One independent stream per name, each positioned at its first byte. The caller must dispose each stream.</returns>
        /// <exception cref="ArgumentNullException">The list or an entry is null.</exception>
        /// <exception cref="ArgumentException">The directory path or a file name is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or a file is denied.</exception>
        /// <exception cref="IOException">A file is missing or cannot be read.</exception>
        public abstract List<Stream> ReadFiles(string path, List<string> fileNames);

        /// <summary>Writes directly to the final path, creating the file or replacing its contents.</summary>
        /// <param name="path">The relative file path in an existing directory.</param>
        /// <param name="content">A readable stream positioned at the first byte to write. The caller retains ownership.</param>
        /// <remarks>An interrupted write can leave a partial file at the destination.</remarks>
        /// <exception cref="ArgumentNullException">The content stream is null.</exception>
        /// <exception cref="ArgumentException">The relative path is invalid or the content stream is unreadable.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The content cannot be read or the destination cannot be written.</exception>
        public abstract void WriteFile(string path, Stream content);

        /// <summary>Writes each stream directly to its final file name in the specified directory, in list order.</summary>
        /// <param name="path">The relative path of an existing destination directory.</param>
        /// <param name="streams">Readable streams positioned at the first byte to write. The caller retains ownership.</param>
        /// <param name="finalNames">One file name per stream, in matching order, without directory separators.</param>
        /// <remarks>Existing files are overwritten. A failed write stops the batch and can leave the current file incomplete.</remarks>
        /// <exception cref="ArgumentNullException">A list or one of its entries is null.</exception>
        /// <exception cref="ArgumentException">The counts differ, a path or name is invalid, or a stream is unreadable.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">A stream cannot be read or a file cannot be written.</exception>
        public abstract void WriteFiles(string path, List<Stream> streams, List<string> finalNames);

        /// <summary>Moves or renames a file directly within this provider's storage.</summary>
        /// <param name="sourcePath">The current file path relative to the provider's root.</param>
        /// <param name="destinationPath">The new relative file path, including the file name, in an existing directory.</param>
        /// <remarks>The local provider rejects an existing destination file. On FTP, the server determines whether it can be replaced.</remarks>
        /// <exception cref="ArgumentException">Either relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The source is missing or the move cannot be completed.</exception>
        public abstract void MoveFile(string sourcePath, string destinationPath);

        /// <summary>Deletes the specified file directly, without checking whether it exists first.</summary>
        /// <param name="path">The file path relative to the provider's root.</param>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The provider cannot delete the file.</exception>
        public abstract void DeleteFile(string path);

        /// <summary>Deletes the named files from one directory in list order without checking for existence.</summary>
        /// <param name="path">The directory path relative to the provider's root.</param>
        /// <param name="fileNames">The file names to delete, without directory separators.</param>
        /// <remarks>A deletion error stops the batch. Earlier deletions remain in effect.</remarks>
        /// <exception cref="ArgumentNullException">The list or one of its entries is null.</exception>
        /// <exception cref="ArgumentException">The directory path or a file name is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the provider or path is denied.</exception>
        /// <exception cref="IOException">The provider cannot delete a file.</exception>
        public abstract void DeleteFiles(string path, List<string> fileNames);

        /// <summary>Builds the public URL for a file independently of its existence in storage.</summary>
        /// <param name="path">The unescaped file path relative to the storage root, with forward slashes between names.</param>
        /// <returns>The absolute URL with each file or directory name URL-encoded.</returns>
        /// <exception cref="ArgumentException">The path is invalid.</exception>
        public Uri GetPublicUrl(string path)
        {
            string[] segments = FileSystemOperations.SplitRelativePath(path);
            string encodedPath = string.Join('/', segments.Select(segment => Uri.EscapeDataString(segment)));
            return new Uri(fPublicBaseURL, encodedPath);
        }
    }
}
