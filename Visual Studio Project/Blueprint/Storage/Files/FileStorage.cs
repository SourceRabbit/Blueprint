// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Storage.Files
{
    /// <summary>Defines how files are saved and deleted relative to a storage root.</summary>
    public abstract class FileStorage
    {
        /// <summary>Saves a separate file and returns its path relative to the storage root.</summary>
        /// <param name="content">A readable stream. Read from its current position and leave it open.</param>
        /// <param name="extension">The file extension, including the leading dot, such as <c>.pdf</c>.</param>
        /// <returns>A path of the form <c>ab/cd/{remaining-hash}-{utcMilliseconds}.ext</c>, where the directories and remaining hash come from the lowercase SHA-256 digest of the stored bytes.</returns>
        public abstract string Save(Stream content, string extension);

        /// <summary>Deletes the stored file if it exists.</summary>
        /// <param name="path">The relative path returned by <see cref="Save"/>.</param>
        /// <exception cref="ArgumentException">The path has an invalid storage path format.</exception>
        public abstract void Delete(string path);
    }
}
