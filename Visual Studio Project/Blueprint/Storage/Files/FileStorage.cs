// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Storage.Files
{
    /// <summary>Defines how files are saved and deleted relative to a storage root.</summary>
    public abstract class FileStorage
    {
        /// <summary>The exclusive file size limit in bytes.</summary>
        private readonly long fMaxFileSizeBytes;
        /// <summary>Whether the provider may store multiple files with identical content.</summary>
        private readonly bool fAllowDuplicates;
        /// <summary>The extension list shared with callers through <see cref="AllowedExtensions"/>.</summary>
        private readonly List<string> fAllowedExtensions = new List<string>();

        /// <summary>Sets the file size limit, duplicate setting, and allowed extensions.</summary>
        /// <param name="maxFileSizeBytes">Each file must be smaller than this limit in bytes.</param>
        /// <param name="allowDuplicates">Whether the provider may store multiple files with identical content.</param>
        /// <param name="allowedExtensions">The permitted file extensions. An empty array permits all file names.</param>
        /// <exception cref="ArgumentOutOfRangeException">The size limit is negative.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="allowedExtensions"/> is null.</exception>
        protected FileStorage(long maxFileSizeBytes, bool allowDuplicates, params string[] allowedExtensions)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxFileSizeBytes);
            ArgumentNullException.ThrowIfNull(allowedExtensions);
            fMaxFileSizeBytes = maxFileSizeBytes;
            fAllowDuplicates = allowDuplicates;
            fAllowedExtensions.AddRange(allowedExtensions);
        }

        /// <summary>Saves the file and returns its location.</summary>
        /// <param name="content">The bytes of the file to store.</param>
        /// <param name="fileName">The original file name from which the implementation determines the extension.</param>
        /// <returns>The stored file's location, such as its public URL, which can be passed to <see cref="Delete"/>.</returns>
        /// <remarks>Each derived class must enforce <see cref="MaxFileSizeBytes"/> on every save. An empty
        /// <see cref="AllowedExtensions"/> list permits any extension, including files with no extension.
        /// When the list contains entries, the implementation must reject files whose extension is absent from the list.</remarks>
        public abstract string Save(byte[] content, string fileName);

        /// <summary>Deletes the stored file if it exists.</summary>
        /// <param name="path">The file location returned by <see cref="Save"/>.</param>
        /// <exception cref="ArgumentException">The path has an invalid storage path format.</exception>
        public abstract void Delete(string path);

        /// <summary>Validates the final file name extension and file size before storage.</summary>
        /// <param name="content">The bytes of the file to store.</param>
        /// <param name="fileName">The original file name. An empty extension list permits names without an extension.</param>
        /// <exception cref="ArgumentNullException"><paramref name="content"/> is null.</exception>
        /// <exception cref="InvalidDataException">The extension is not permitted or the file size reaches or exceeds the limit.</exception>
        protected void ValidateFile(byte[] content, string fileName)
        {
            ArgumentNullException.ThrowIfNull(content);
            if (AllowedExtensions.Count > 0)
            {
                string extension = Path.GetExtension(fileName);
                bool isAllowed = !string.IsNullOrEmpty(extension) && (AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) || AllowedExtensions.Contains(extension[1..], StringComparer.OrdinalIgnoreCase));
                if (!isAllowed)
                {
                    throw new InvalidDataException($"The file name '{fileName}' must have an allowed extension.");
                }
            }

            if (content.LongLength >= MaxFileSizeBytes)
            {
                throw new InvalidDataException($"The file size must be less than {MaxFileSizeBytes} bytes.");
            }
        }

        /// <summary>Gets the exclusive file size limit in bytes for each call to <see cref="Save"/>.</summary>
        protected long MaxFileSizeBytes
        {
            get
            {
                return fMaxFileSizeBytes;
            }
        }

        /// <summary>Gets whether the provider may store multiple files with identical content.</summary>
        protected bool AllowDuplicates
        {
            get
            {
                return fAllowDuplicates;
            }
        }

        /// <summary>Gets the permitted extensions, matched case-insensitively with or without a leading dot. Clearing the list permits all extensions.</summary>
        public List<string> AllowedExtensions
        {
            get
            {
                return fAllowedExtensions;
            }
        }
    }
}
