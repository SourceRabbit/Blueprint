// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Globalization;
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

        /// <summary>Configures the local directory, its public base URL, the file size limit, the duplicate setting, and the initial allowed extensions.</summary>
        /// <param name="rootPath">The local directory for stored files.</param>
        /// <param name="publicBaseURL">The public URL for that directory, such as <c>/ImageStorage/</c>.</param>
        /// <param name="maxFileSizeBytes">The file size must be smaller than this limit in bytes.</param>
        /// <param name="allowDuplicates">Whether the provider may store multiple files with identical content.</param>
        /// <param name="allowedExtensions">The permitted file extensions. An empty array permits all file names.</param>
        /// <exception cref="ArgumentNullException">The root path or extension array is null.</exception>
        /// <exception cref="ArgumentException">The root path is empty or whitespace.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The size limit is negative.</exception>
        public LocalFileStorage(string rootPath, string publicBaseURL, long maxFileSizeBytes, bool allowDuplicates, params string[] allowedExtensions)
            : base(maxFileSizeBytes, allowDuplicates, allowedExtensions)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            fRootPath = rootPath;
            fPublicBaseURL = publicBaseURL;
        }

        /// <summary>Saves the file under its SHA-256 hash and original extension.</summary>
        /// <param name="content">The bytes of the file to store.</param>
        /// <param name="fileName">The original file name.</param>
        /// <returns>The public URL of the stored file.</returns>
        /// <remarks>When duplicates are disabled, an existing file is reused. When duplicates are allowed, an occupied name is followed by the first available numbered suffix before the extension.</remarks>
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

                string extension = Path.GetExtension(fileName);
                string publicDirectoryURL = $"{PublicBaseURL.TrimEnd('/')}/{firstHashPair}/{secondHashPair}/";
                string storedFileName = StoreFile(content, secondHashPairDirectory, hash[4..], extension);
                return publicDirectoryURL + Uri.EscapeDataString(storedFileName);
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
            if (!System.Text.RegularExpressions.Regex.IsMatch(relativeUrl, @"\A[0-9a-f]{2}/[0-9a-f]{2}/[0-9a-f]{60}(?:-[1-9][0-9]*)?(?:\.[^/.]+)?\z"))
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

        /// <summary>Reuses an existing file or writes a new file under the name selected by the duplicate setting.</summary>
        /// <param name="content">The bytes to store if a new file is needed.</param>
        /// <param name="directory">The destination directory.</param>
        /// <param name="hashFileName">The hash digits used as the base file name.</param>
        /// <param name="extension">The original extension, including the leading dot when present.</param>
        /// <returns>The final file name.</returns>
        /// <exception cref="IOException">The new file cannot be written or published.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the destination is denied.</exception>
        private string StoreFile(byte[] content, string directory, string hashFileName, string extension)
        {
            string unnumberedName = hashFileName + extension;
            string unnumberedPath = Path.Combine(directory, unnumberedName);
            if (!AllowDuplicates && File.Exists(unnumberedPath))
            {
                return unnumberedName;
            }

            // Publish the file only after all bytes have been written.
            string temporaryPath = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                File.WriteAllBytes(temporaryPath, content);

                if (!AllowDuplicates)
                {
                    if (!TryPublishFile(temporaryPath, unnumberedPath))
                    {
                        File.Delete(temporaryPath);
                    }
                    return unnumberedName;
                }

                for (long suffix = 0; ; suffix++)
                {
                    string storedFileName = suffix == 0 ? unnumberedName : $"{hashFileName}-{suffix.ToString(CultureInfo.InvariantCulture)}{extension}";
                    string filePath = Path.Combine(directory, storedFileName);
                    if (!Path.Exists(filePath) && TryPublishFile(temporaryPath, filePath))
                    {
                        return storedFileName;
                    }
                }
            }
            catch
            {
                File.Delete(temporaryPath);
                throw;
            }
        }

        /// <summary>Publishes a completed temporary file without replacing an existing file.</summary>
        /// <param name="temporaryPath">The path of the completed temporary file.</param>
        /// <param name="destinationPath">The final file path.</param>
        /// <returns>True when the move succeeds, or false when a file already occupies the destination.</returns>
        /// <exception cref="IOException">The file cannot be moved for an I/O reason other than an existing file.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the source or destination is denied.</exception>
        private static bool TryPublishFile(string temporaryPath, string destinationPath)
        {
            try
            {
                File.Move(temporaryPath, destinationPath, overwrite: false);
                return true;
            }
            catch (IOException) when (File.Exists(destinationPath))
            {
                return false;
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
