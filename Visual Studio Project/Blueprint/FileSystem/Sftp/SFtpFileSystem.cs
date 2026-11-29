// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Blueprint.FileSystem.Sftp
{
    /// <summary>Stores files in an SFTP directory on a server identified by its SSH host key.</summary>
    public sealed class SFtpFileSystem : BlueprintFileSystem
    {
        private readonly string fHost;
        private readonly string fUsername;
        private readonly string fPassword;
        private readonly int fPort;
        private readonly string fRootPath;
        private readonly string fHostKeyFingerprint;

        /// <summary>Associates an existing remote directory with its HTTP or HTTPS public address.</summary>
        /// <param name="host">The SSH server host name or IP address.</param>
        /// <param name="username">The SSH login name.</param>
        /// <param name="password">The SSH login password.</param>
        /// <param name="rootPath">The absolute storage directory as seen by the SFTP account.</param>
        /// <param name="publicBaseURL">The absolute HTTP or HTTPS URL serving the directory.</param>
        /// <param name="hostKeyFingerprint">The trusted SSH host key fingerprint in OpenSSH SHA256 format.</param>
        /// <param name="port">The SSH port.</param>
        /// <exception cref="ArgumentException">A connection setting, root path, fingerprint or public URL is invalid.</exception>
        public SFtpFileSystem(string host, string username, string password, string rootPath, Uri publicBaseURL, string hostKeyFingerprint, int port = 22) : base(publicBaseURL)
        {
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            {
                throw new ArgumentException("Specify an SSH host name or IP address.", nameof(host));
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            ArgumentException.ThrowIfNullOrEmpty(password);
            ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            if (!rootPath.StartsWith('/'))
            {
                throw new ArgumentException("Specify an absolute SFTP directory.", nameof(rootPath));
            }
            if (rootPath != "/")
            {
                SplitRelativePath(rootPath[1..].TrimEnd('/'));
            }
            ArgumentNullException.ThrowIfNull(hostKeyFingerprint);
            if (!hostKeyFingerprint.StartsWith("SHA256:", StringComparison.Ordinal) || hostKeyFingerprint.Length != 50 ||
                !Convert.TryFromBase64String(hostKeyFingerprint[7..] + "=", new byte[32], out int length) || length != 32)
            {
                throw new ArgumentException("Specify an OpenSSH SHA256 host key fingerprint.", nameof(hostKeyFingerprint));
            }

            fHost = host;
            fUsername = username;
            fPassword = password;
            fRootPath = rootPath == "/" ? rootPath : rootPath.TrimEnd('/');
            fHostKeyFingerprint = hostKeyFingerprint[7..];
            fPort = port;
        }

        /// <inheritdoc/>
        public override Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            string[] names = SplitRelativePath(path);
            return RunAsync(async client =>
            {
                (string _, ISftpFile? entry) = await ResolveAsync(client, names, false, cancellationToken);
                return entry?.IsRegularFile == true;
            }, cancellationToken);
        }

        /// <inheritdoc/>
        public override Task WriteAsync(string path, Stream content, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            string[] names = SplitRelativePath(path);
            ArgumentNullException.ThrowIfNull(content);
            if (!content.CanRead)
            {
                throw new ArgumentException("The content stream must be readable.", nameof(content));
            }
            return RunAsync(client => WriteFileAsync(client, names, content, overwrite, false, cancellationToken), cancellationToken);
        }

        /// <inheritdoc/>
        public override Task BulkWriteAsync(IReadOnlyList<FileWrite> files, bool overwrite = false, Action<string>? fileWritten = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(files);
            cancellationToken.ThrowIfCancellationRequested();
            if (files.Count == 0)
            {
                return Task.CompletedTask;
            }
            return RunAsync(async client =>
            {
                await WriteBatchAsync(files, (path, source) => WriteFileAsync(client, SplitRelativePath(path), source, overwrite, !overwrite, cancellationToken), fileWritten, cancellationToken);
                return true;
            }, cancellationToken);
        }

        /// <summary>Writes through the caller's connected session, publishing new bulk files directly at their final names.</summary>
        /// <param name="client">The authenticated client.</param>
        /// <param name="names">The validated destination components.</param>
        /// <param name="content">The caller-owned input stream.</param>
        /// <param name="overwrite">Whether the destination may be replaced.</param>
        /// <param name="directCreate">Whether to stream directly into a new destination.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>True after successful publication.</returns>
        /// <exception cref="IOException">The destination exists or the transfer fails.</exception>
        private static async Task<bool> WriteFileAsync(SftpClient client, string[] names, Stream content, bool overwrite, bool directCreate, CancellationToken cancellationToken)
        {
            (string destination, ISftpFile? existing) = await ResolveAsync(client, names, true, cancellationToken);
            if (existing != null && (!overwrite || !existing.IsRegularFile))
            {
                throw new IOException("The SFTP destination already exists.");
            }

            string temporary = directCreate ? destination : destination[..(destination.LastIndexOf('/') + 1)] + ".blueprint-" + Guid.NewGuid().ToString("N") + ".tmp";
            SftpFileStream output = await client.OpenAsync(temporary, FileMode.CreateNew, FileAccess.Write, cancellationToken);
            try
            {
                await using (output)
                {
                    await content.CopyToAsync(output, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (directCreate)
                {
                    return true;
                }
                if (overwrite && existing != null)
                {
                    // SSH.NET exposes OpenSSH atomic replacement through its synchronous rename overload.
                    client.RenameFile(temporary, destination, isPosix: true);
                }
                else
                {
                    try
                    {
                        await client.RenameFileAsync(temporary, destination, CancellationToken.None);
                    }
                    catch (SftpException) when (overwrite)
                    {
                        if ((await ReadEntryAsync(client, destination, cancellationToken))?.IsRegularFile != true)
                        {
                            throw;
                        }
                        client.RenameFile(temporary, destination, isPosix: true);
                    }
                }
            }
            catch (Exception failure)
            {
                try
                {
                    await client.DeleteFileAsync(temporary, CancellationToken.None);
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data["SftpCleanupError"] = cleanupFailure;
                }
                throw;
            }
            return true;
        }

        /// <inheritdoc/>
        public override Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string[] names = SplitRelativePath(path);
            return RunAsync<Stream>(async client =>
            {
                (string source, ISftpFile? entry) = await ResolveAsync(client, names, false, cancellationToken);
                if (entry?.IsRegularFile != true)
                {
                    throw new FileNotFoundException("The SFTP source file does not exist.", path);
                }
                // The returned stream outlives the SSH session without buffering the entire file in memory.
                FileStream copy = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                try
                {
                    await client.DownloadFileAsync(source, copy, cancellationToken);
                    copy.Position = 0;
                    return copy;
                }
                catch
                {
                    await copy.DisposeAsync();
                    throw;
                }
            }, cancellationToken);
        }

        /// <inheritdoc/>
        public override async Task CopyAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SplitRelativePath(destinationPath);
            if (sourcePath == destinationPath)
            {
                throw new ArgumentException("The source and destination must be different files.", nameof(destinationPath));
            }
            await using (Stream source = await OpenReadAsync(sourcePath, cancellationToken))
            {
                await WriteAsync(destinationPath, source, overwrite, cancellationToken);
            }
        }

        /// <inheritdoc/>
        public override Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            string[] names = SplitRelativePath(path);
            return RunAsync(async client =>
            {
                (string remote, ISftpFile? entry) = await ResolveAsync(client, names, false, cancellationToken);
                if (entry != null)
                {
                    if (!entry.IsRegularFile)
                    {
                        throw new IOException("The SFTP path is not a regular file.");
                    }
                    try
                    {
                        await client.DeleteFileAsync(remote, cancellationToken);
                    }
                    catch (SftpPathNotFoundException)
                    {
                        // Another client already deleted the file.
                    }
                }
                return true;
            }, cancellationToken);
        }

        /// <summary>Opens a dedicated authenticated session in the configured root and translates SFTP failures.</summary>
        /// <typeparam name="T">The operation result type.</typeparam>
        /// <param name="operation">The file operation to run.</param>
        /// <param name="token">The cancellation token.</param>
        /// <returns>The file operation result.</returns>
        /// <exception cref="IOException">The server, storage root or file operation is unavailable.</exception>
        /// <exception cref="UnauthorizedAccessException">The server denied login or file access.</exception>
        private async Task<T> RunAsync<T>(Func<SftpClient, Task<T>> operation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (SftpClient client = new SftpClient(fHost, fPort, fUsername, fPassword))
            {
                client.OperationTimeout = TimeSpan.FromSeconds(30);
                client.HostKeyReceived += (sender, key) => key.CanTrust = string.Equals(key.FingerPrintSHA256, fHostKeyFingerprint, StringComparison.Ordinal);
                try
                {
                    await client.ConnectAsync(token);
                    try
                    {
                        await client.ChangeDirectoryAsync(fRootPath, token);
                    }
                    catch (SftpPathNotFoundException exception)
                    {
                        throw new DirectoryNotFoundException("The configured SFTP root directory does not exist.", exception);
                    }
                    return await operation(client);
                }
                catch (Exception exception) when (exception is SftpPermissionDeniedException or SshAuthenticationException)
                {
                    throw new UnauthorizedAccessException("The SFTP server denied access.", exception);
                }
                catch (SftpPathNotFoundException exception)
                {
                    throw new FileNotFoundException("The remote file does not exist.", exception);
                }
                catch (Exception exception) when (exception is SshException or SocketException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new IOException("The SFTP operation failed.", exception);
                }
            }
        }

        /// <summary>Resolves each name under the canonical storage root and creates missing parents for writes.</summary>
        /// <param name="client">The connected client in the storage root.</param>
        /// <param name="names">The validated relative path components.</param>
        /// <param name="createParents">Whether to create missing parent directories.</param>
        /// <param name="token">The cancellation token.</param>
        /// <returns>The absolute path and its entry, or a null entry when missing.</returns>
        /// <exception cref="IOException">An ancestor is not a directory, or an entry is a link.</exception>
        private static async Task<(string Path, ISftpFile? Entry)> ResolveAsync(SftpClient client, string[] names, bool createParents, CancellationToken token)
        {
            string current = client.WorkingDirectory.TrimEnd('/');
            for (int i = 0; i < names.Length - 1; i++)
            {
                current += "/" + names[i];
                ISftpFile? directory = await ReadEntryAsync(client, current, token);
                if (directory == null)
                {
                    if (!createParents)
                    {
                        return (current + "/" + string.Join('/', names[(i + 1)..]), null);
                    }
                    try
                    {
                        await client.CreateDirectoryAsync(current, token);
                        continue;
                    }
                    catch (SftpException)
                    {
                        directory = await ReadEntryAsync(client, current, token);
                        if (directory == null)
                        {
                            throw;
                        }
                    }
                }
                if (!directory.IsDirectory)
                {
                    throw new IOException("The SFTP parent path is not a directory.");
                }
            }
            string remote = current + "/" + names[^1];
            return (remote, await ReadEntryAsync(client, remote, token));
        }

        /// <summary>Reads entry metadata and rejects links, including targets resolved by the server's REALPATH command.</summary>
        /// <param name="client">The connected client.</param>
        /// <param name="path">An absolute path beneath a checked parent.</param>
        /// <param name="token">The cancellation token.</param>
        /// <returns>The entry, or null when missing.</returns>
        /// <exception cref="IOException">The entry is a link or resolves to another path.</exception>
        private static async Task<ISftpFile?> ReadEntryAsync(SftpClient client, string path, CancellationToken token)
        {
            try
            {
                ISftpFile entry = await client.GetAsync(path, token);
                if (entry.IsSymbolicLink || !string.Equals(entry.FullName, path, StringComparison.Ordinal))
                {
                    throw new IOException("Links are not supported in the SFTP storage path.");
                }
                return entry;
            }
            catch (SftpPathNotFoundException)
            {
                return null;
            }
        }
    }
}
