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
        public override bool FileExists(string path)
        {
            return File.Exists(Path.Join(fRootPath, path));
        }

        /// <inheritdoc/>
        public override bool DirectoryExists(string path)
        {
            FileSystemOperations.SplitRelativePath(path);
            return Directory.Exists(Path.Join(fRootPath, path));
        }

        /// <inheritdoc/>
        public override List<string> GetFiles(string path)
        {
            FileSystemOperations.SplitRelativePath(path);
            string directory = Path.Join(fRootPath, path);
            return Directory.EnumerateFiles(directory).Select(file => Path.GetFileName(file)).ToList();
        }

        /// <inheritdoc/>
        public override List<string> GetDirectories(string path)
        {
            FileSystemOperations.SplitRelativePath(path);
            string directory = Path.Join(fRootPath, path);
            return Directory.EnumerateDirectories(directory).Select(subdirectory => Path.GetFileName(subdirectory)).ToList();
        }

        /// <inheritdoc/>
        public override void CreateDirectory(string path)
        {
            FileSystemOperations.SplitRelativePath(path);
            Directory.CreateDirectory(Path.Join(fRootPath, path));
        }

        /// <inheritdoc/>
        public override void DeleteDirectory(string path, bool recursiveDelete = false)
        {
            FileSystemOperations.SplitRelativePath(path);
            Directory.Delete(Path.Join(fRootPath, path), recursiveDelete);
        }

        /// <inheritdoc/>
        public override Stream ReadFile(string path)
        {
            FileSystemOperations.SplitRelativePath(path);
            return File.OpenRead(Path.Join(fRootPath, path));
        }

        /// <inheritdoc/>
        public override List<Stream> ReadFiles(string path, List<string> fileNames)
        {
            FileSystemOperations.SplitRelativePath(path);
            FileSystemOperations.ValidateFileNames(fileNames);
            return FileSystemOperations.ReadBatch(fileNames, name => ReadFile(path + "/" + name));
        }

        /// <inheritdoc/>
        public override void WriteFile(string path, Stream content)
        {
            FileSystemOperations.SplitRelativePath(path);
            FileSystemOperations.ValidateWriteContent(content);
            using (FileStream destination = File.Create(Path.Join(fRootPath, path)))
            {
                content.CopyTo(destination);
            }
        }

        /// <inheritdoc/>
        public override void WriteFiles(string path, List<Stream> streams, List<string> finalNames)
        {
            FileSystemOperations.SplitRelativePath(path);
            FileSystemOperations.ValidateWriteBatch(streams, finalNames);
            for (int i = 0; i < streams.Count; i++)
            {
                WriteFile(path + "/" + finalNames[i], streams[i]);
            }
        }

        /// <inheritdoc/>
        public override void MoveFile(string sourcePath, string destinationPath)
        {
            FileSystemOperations.SplitRelativePath(sourcePath);
            FileSystemOperations.SplitRelativePath(destinationPath);
            File.Move(Path.Join(fRootPath, sourcePath), Path.Join(fRootPath, destinationPath));
        }

        /// <inheritdoc/>
        public override void DeleteFile(string path)
        {
            FileSystemOperations.SplitRelativePath(path);
            File.Delete(Path.Join(fRootPath, path));
        }

        /// <inheritdoc/>
        public override void DeleteFiles(string path, List<string> fileNames)
        {
            FileSystemOperations.SplitRelativePath(path);
            FileSystemOperations.ValidateFileNames(fileNames);
            string directory = Path.Join(fRootPath, path);
            foreach (string name in fileNames)
            {
                File.Delete(Path.Join(directory, name));
            }
        }

        /// <summary>Reads entry attributes and rejects links in the storage path.</summary>
        /// <param name="path">The absolute path of the entry.</param>
        /// <returns>The entry's attributes, or null if it or its parent does not exist.</returns>
        /// <exception cref="IOException">The entry is a link or its attributes cannot be read.</exception>
        /// <exception cref="UnauthorizedAccessException">Access to the entry is denied.</exception>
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
    }
}
