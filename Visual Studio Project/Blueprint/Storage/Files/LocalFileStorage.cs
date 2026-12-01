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

        /// <summary>Placeholder for deleting a stored file. The current implementation performs no file operations.</summary>
        /// <param name="path">The file location returned by <see cref="Save"/>.</param>
        public override void Delete(string path)
        {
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
