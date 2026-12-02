// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;

namespace Storage.Files
{
    /// <summary>Associates a local storage directory with the public URL where its files are served.</summary>
    /// <remarks>For example, a file stored at <c>wwwroot/ImageStorage/photo.jpg</c> can be served at <c>/ImageStorage/photo.jpg</c>.</remarks>
    public class LocalFileStorage : FileStorage
    {
        private readonly string fRootPath;
        private readonly string fPublicBaseURL;
        private readonly Lock fSaveLock = new Lock();

        /// <summary>Configures the local directory, its public base URL, and the file size limit. All extensions are initially allowed.</summary>
        /// <param name="rootPath">The local directory for stored files.</param>
        /// <param name="publicBaseURL">The public URL for that directory, such as <c>/ImageStorage/</c>.</param>
        /// <param name="maxFileSizeBytes">The file size must be smaller than this limit in bytes.</param>
        /// <exception cref="ArgumentNullException">The root path is null.</exception>
        /// <exception cref="ArgumentException">The root path is empty or whitespace.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The size limit is negative.</exception>
        public LocalFileStorage(string rootPath, string publicBaseURL, long maxFileSizeBytes) : base(maxFileSizeBytes)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            fRootPath = rootPath;
            fPublicBaseURL = publicBaseURL;
        }

        /// <summary>Configures the local directory, its public base URL, the file size limit, and the initial allowed extensions.</summary>
        /// <param name="rootPath">The local directory for stored files.</param>
        /// <param name="publicBaseURL">The public URL for that directory, such as <c>/ImageStorage/</c>.</param>
        /// <param name="maxFileSizeBytes">The file size must be smaller than this limit in bytes.</param>
        /// <param name="allowedExtensions">The permitted file extensions. An empty array permits all file names.</param>
        /// <exception cref="ArgumentNullException">The root path or extension array is null.</exception>
        /// <exception cref="ArgumentException">The root path is empty or whitespace.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The size limit is negative.</exception>
        public LocalFileStorage(string rootPath, string publicBaseURL, long maxFileSizeBytes, params string[] allowedExtensions) : base(maxFileSizeBytes, allowedExtensions)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            fRootPath = rootPath;
            fPublicBaseURL = publicBaseURL;
        }

        /// <summary>Saves the file under its SHA-256 hash and UTC Unix timestamp in milliseconds.</summary>
        /// <param name="content">The bytes of the file to store.</param>
        /// <param name="fileName">The original file name.</param>
        /// <returns>The public URL of the stored file.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> is null.</exception>
        /// <exception cref="InvalidDataException">The extension is not permitted or the content reaches or exceeds the size limit.</exception>
        public override string Save(byte[] content, string fileName)
        {
            lock (fSaveLock)
            {
                // Step 1 - Validate File
                ValidateFile(content, fileName);

                // Step 2 - Use the first two pairs of SHA-256 hex digits for the nested directories.
                string hash = Convert.ToHexStringLower(SHA256.HashData(content));
                string firstHashPair = hash[..2];
                string secondHashPair = hash[2..4];
                string firstHashPairDirectory = Path.Combine(RootPath, firstHashPair);
                string secondHashPairDirectory = Path.Combine(firstHashPairDirectory, secondHashPair);

                // Step 3 - Ensure both directories exist.
                if (!Directory.Exists(firstHashPairDirectory))
                {
                    Directory.CreateDirectory(firstHashPairDirectory);
                }

                if (!Directory.Exists(secondHashPairDirectory))
                {
                    Directory.CreateDirectory(secondHashPairDirectory);
                }

                // Step 4 - Name the file with the remaining hash digits, timestamp, and original extension.
                long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string storedFileName = $"{hash[4..]}-{timestamp}{Path.GetExtension(fileName)}";
                string filePath = Path.Combine(secondHashPairDirectory, storedFileName);
                string publicURL = $"{PublicBaseURL.TrimEnd('/')}/{firstHashPair}/{secondHashPair}/{Uri.EscapeDataString(storedFileName)}";

                // Publish the file only after all bytes have been written.
                string temporaryPath = Path.Combine(secondHashPairDirectory, Path.GetRandomFileName());
                try
                {
                    File.WriteAllBytes(temporaryPath, content);
                    File.Move(temporaryPath, filePath, overwrite: true);
                }
                catch
                {
                    File.Delete(temporaryPath);
                    throw;
                }

                return publicURL;
            }
        }

        /// <summary>Deletes the stored file if it exists.</summary>
        /// <param name="path">The public URL returned by <see cref="Save"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
        /// <exception cref="ArgumentException">The URL does not match the storage path format.</exception>
        /// <exception cref="IOException">A storage subdirectory is a link or an I/O error occurs.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the storage location is denied.</exception>
        public override void Delete(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            string publicPrefix = PublicBaseURL.TrimEnd('/') + "/";
            if (!path.StartsWith(publicPrefix, StringComparison.Ordinal))
            {
                throw new ArgumentException("The URL is outside this storage location.", nameof(path));
            }

            string relativeUrl = path[publicPrefix.Length..];
            if (!System.Text.RegularExpressions.Regex.IsMatch(relativeUrl, @"\A[0-9a-f]{2}/[0-9a-f]{2}/[0-9a-f]{60}--?[0-9]+(?:\.[^/.]+)?\z"))
            {
                throw new ArgumentException("The URL does not match a stored file path.", nameof(path));
            }

            string[] segments = relativeUrl.Split('/');
            string fileName = Uri.UnescapeDataString(segments[2]);
            if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !string.Equals(Uri.EscapeDataString(fileName), segments[2], StringComparison.Ordinal))
            {
                throw new ArgumentException("The URL contains an invalid file name.", nameof(path));
            }

            string firstDirectory = Path.Combine(Path.GetFullPath(RootPath), segments[0]);
            string secondDirectory = Path.Combine(firstDirectory, segments[1]);

            lock (fSaveLock)
            {
                try
                {
                    if ((File.GetAttributes(firstDirectory) & FileAttributes.ReparsePoint) != 0 ||
                        (File.GetAttributes(secondDirectory) & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException("Storage subdirectories cannot be file system links.");
                    }

                    File.Delete(Path.Combine(secondDirectory, fileName));
                }
                catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
                {
                    // The file or one of its parent directories is already absent.
                }
            }
        }

        /// <summary>Gets the local storage directory supplied to the constructor.</summary>
        public string RootPath
        {
            get
            {
                return fRootPath;
            }
        }

        /// <summary>Gets the public URL corresponding to <see cref="RootPath"/>, such as <c>/ImageStorage/</c>.</summary>
        public string PublicBaseURL
        {
            get
            {
                return fPublicBaseURL;
            }
        }
    }
}
