// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Blueprint.FileSystem.Ftp
{
    /// <summary>Stores files beneath an FTP account directory and serves their URLs from a separate HTTP or HTTPS base.</summary>
    public sealed class FtpFileSystem : BlueprintFileSystem
    {
        private const string WORK_PREFIX = ".blueprint-ftp-";
        private readonly string fHost;
        private readonly string fUsername;
        private readonly string fPassword;
        private readonly string fRootPath;
        private readonly int fPort;
        private readonly bool fUseTls;

        /// <summary>Configures an FTP provider. Each operation opens its own connection.</summary>
        /// <param name="host">The FTP server host name or IP address.</param>
        /// <param name="username">The FTP login name.</param>
        /// <param name="password">The FTP login password.</param>
        /// <param name="rootPath">An absolute slash-separated directory within the FTP account.</param>
        /// <param name="publicBaseURL">The HTTP or HTTPS address serving that directory.</param>
        /// <param name="port">The FTP control port.</param>
        /// <param name="useTls">Whether to require explicit TLS for the control and data connections.</param>
        /// <exception cref="ArgumentException">A connection setting, root path or public URL is invalid.</exception>
        public FtpFileSystem(string host, string username, string password, string rootPath, Uri publicBaseURL, int port = 21, bool useTls = true) : base(publicBaseURL)
        {
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            {
                throw new ArgumentException("Specify an FTP host name or IP address.", nameof(host));
            }
            ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            ArgumentException.ThrowIfNullOrEmpty(password);
            if (username.Any(char.IsControl) || password.Any(char.IsControl))
            {
                throw new ArgumentException("FTP credentials cannot contain control characters.");
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
            if (!rootPath.StartsWith('/'))
            {
                throw new ArgumentException("Specify an absolute FTP directory starting with '/'.", nameof(rootPath));
            }
            fRootPath = rootPath == "/" ? "" : "/" + ValidatePath(rootPath[1..].TrimEnd('/'));
            fHost = host;
            fPort = port;
            fUsername = username;
            fPassword = password;
            fUseTls = useTls;
        }

        /// <inheritdoc/>
        public override Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            return RunAsync(async client => await ResolveAsync(client, remote, false, cancellationToken) == FtpObjectType.File, cancellationToken);
        }

        /// <inheritdoc/>
        public override Task WriteAsync(string path, Stream content, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            ArgumentNullException.ThrowIfNull(content);
            if (!content.CanRead)
            {
                throw new ArgumentException("The content stream must be readable.", nameof(content));
            }

            return RunAsync(client => WriteFileAsync(client, remote, content, overwrite, false, cancellationToken), cancellationToken);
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
                await WriteBatchAsync(files, (path, source) => WriteFileAsync(client, fRootPath + "/" + ValidatePath(path), source, overwrite, !overwrite, cancellationToken), fileWritten, cancellationToken);
                return true;
            }, cancellationToken);
        }

        /// <summary>Writes through the caller's connected session, publishing new bulk files directly at their final names.</summary>
        /// <param name="client">The authenticated client.</param>
        /// <param name="remote">The validated destination path.</param>
        /// <param name="content">The caller-owned input stream.</param>
        /// <param name="overwrite">Whether the destination may be replaced.</param>
        /// <param name="directCreate">Whether to stream directly into a new destination.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>True after successful publication.</returns>
        /// <exception cref="IOException">The destination exists or the transfer fails.</exception>
        private async Task<bool> WriteFileAsync(AsyncFtpClient client, string remote, Stream content, bool overwrite, bool directCreate, CancellationToken cancellationToken)
        {
            FtpObjectType? existing = await ResolveAsync(client, remote, true, cancellationToken);
            if (existing.HasValue && (!overwrite || existing != FtpObjectType.File))
            {
                throw new IOException("The FTP destination already exists.");
            }

            // MKD reserves a destination across CMS processes, including on case-insensitive servers.
            int slash = remote.LastIndexOf('/');
            byte[] name = Encoding.UTF8.GetBytes(remote[(slash + 1)..].ToUpperInvariant());
            string work = remote[..(slash + 1)] + WORK_PREFIX + Convert.ToHexString(SHA256.HashData(name));
            FtpReply reservation = await client.Execute("MKD " + work, cancellationToken);
            if (!reservation.Success)
            {
                throw new IOException("Could not reserve the FTP destination for writing.", new FtpCommandException(reservation));
            }

            string upload = directCreate ? remote : work + "/upload";
            bool ownsUpload = !directCreate;
            try
            {
                if (directCreate && await ReadTypeAsync(client, remote, cancellationToken) != null)
                {
                    throw new IOException("The FTP destination already exists.");
                }
                await using (Stream output = await client.OpenWrite(upload, FtpDataType.Binary, false, cancellationToken))
                {
                    ownsUpload = true;
                    await content.CopyToAsync(output, cancellationToken);
                }
                await ConfirmTransferAsync(client, cancellationToken);
                if (!directCreate)
                {
                    existing = await ReadTypeAsync(client, remote, cancellationToken);
                    if (existing.HasValue && (!overwrite || existing != FtpObjectType.File))
                    {
                        throw new IOException("The FTP destination already exists.");
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    await PublishAsync(client, upload, remote, existing.HasValue, work);
                }
            }
            catch (Exception failure)
            {
                // An interrupted transfer can leave unread replies on the original connection.
                try
                {
                    FtpReply cleanupReply = await RunAsync(async cleanup =>
                    {
                        if (ownsUpload)
                        {
                            await cleanup.Execute("DELE " + upload);
                        }
                        return await cleanup.Execute("RMD " + work);
                    }, CancellationToken.None);
                    if (!cleanupReply.Success)
                    {
                        failure.Data["FtpCleanupError"] = new FtpCommandException(cleanupReply);
                    }
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data["FtpCleanupError"] = cleanupFailure;
                }
                throw;
            }
            FtpReply removed = await client.Execute("RMD " + work);
            if (!removed.Success)
            {
                throw new IOException("The file was published but its FTP reservation could not be released.", new FtpCommandException(removed));
            }
            return true;
        }

        /// <inheritdoc/>
        public override Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            return RunAsync<Stream>(async client =>
            {
                if (await ResolveAsync(client, remote, false, cancellationToken) != FtpObjectType.File)
                {
                    throw new FileNotFoundException("The FTP source file does not exist.", path);
                }

                // Release the FTP connection before returning, without holding an entire asset in memory.
                string temporary = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
                FileStream result = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                try
                {
                    await using (Stream input = await client.OpenRead(remote, FtpDataType.Binary, 0, false, cancellationToken))
                    {
                        await input.CopyToAsync(result, cancellationToken);
                    }
                    await ConfirmTransferAsync(client, cancellationToken);
                    result.Position = 0;
                    return result;
                }
                catch (FtpCommandException exception) when (exception.CompletionCode == "550")
                {
                    await result.DisposeAsync();
                    if (await ResolveAsync(client, remote, false, cancellationToken) == null)
                    {
                        throw new FileNotFoundException("The FTP source file does not exist.", path, exception);
                    }
                    throw;
                }
                catch
                {
                    await result.DisposeAsync();
                    throw;
                }
            }, cancellationToken);
        }

        /// <inheritdoc/>
        public override async Task CopyAsync(string sourcePath, string destinationPath, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidatePath(sourcePath);
            ValidatePath(destinationPath);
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
            string remote = fRootPath + "/" + ValidatePath(path);
            return RunAsync(async client =>
            {
                if (await ResolveAsync(client, remote, false, cancellationToken) != null)
                {
                    try
                    {
                        await client.DeleteFile(remote, cancellationToken);
                    }
                    catch (FtpCommandException exception) when (exception.CompletionCode == "550")
                    {
                        if (await ResolveAsync(client, remote, false, cancellationToken) != null)
                        {
                            throw;
                        }
                    }
                }
                return true;
            }, cancellationToken);
        }

        /// <summary>Rejects ambiguous FTP names and names reserved for pending writes.</summary>
        /// <param name="path">A slash-separated relative path.</param>
        /// <returns>The validated, unescaped path.</returns>
        /// <exception cref="ArgumentException">The path is invalid or contains a reserved name.</exception>
        private static string ValidatePath(string path)
        {
            string[] segments = SplitRelativePath(path);
            if (segments.Any(segment => segment.Any(char.IsControl) || char.IsWhiteSpace(segment[^1]) || segment.StartsWith(WORK_PREFIX, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("The path contains an invalid or reserved FTP name.", nameof(path));
            }
            return path;
        }

        /// <summary>Runs an operation on a dedicated connection and maps transport failures to the storage contract.</summary>
        /// <typeparam name="T">The operation's result type.</typeparam>
        /// <param name="operation">The operation to run after login.</param>
        /// <param name="token">A token that can cancel connection and transfer.</param>
        /// <returns>The operation result.</returns>
        /// <exception cref="IOException">The FTP command or connection failed.</exception>
        /// <exception cref="UnauthorizedAccessException">FTP authentication failed.</exception>
        private async Task<T> RunAsync<T>(Func<AsyncFtpClient, Task<T>> operation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            FtpConfig config = new FtpConfig
            {
                EncryptionMode = fUseTls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None,
                SanitizeUrlEncoding = false,
                SanitizeTraversal = false
            };
            try
            {
                await using (AsyncFtpClient client = new AsyncFtpClient(fHost, fUsername, fPassword, fPort, config))
                {
                    await client.Connect(token);
                    return await operation(client);
                }
            }
            catch (FtpAuthenticationException exception)
            {
                throw new UnauthorizedAccessException("FTP authentication failed.", exception);
            }
            catch (Exception exception) when (exception is FtpException or SocketException or TimeoutException or AuthenticationException)
            {
                token.ThrowIfCancellationRequested();
                throw new IOException("The FTP operation failed.", exception);
            }
        }

        /// <summary>Checks each component from the account root and optionally creates missing parent directories.</summary>
        /// <param name="client">The connected FTP client.</param>
        /// <param name="remote">The validated absolute remote path.</param>
        /// <param name="createParents">Whether missing parents should be created.</param>
        /// <param name="token">The operation cancellation token.</param>
        /// <returns>The final entry type, or null for a missing path.</returns>
        /// <exception cref="IOException">A parent is inaccessible or is not a directory.</exception>
        private static async Task<FtpObjectType?> ResolveAsync(AsyncFtpClient client, string remote, bool createParents, CancellationToken token)
        {
            int end = remote.IndexOf('/', 1);
            while (end >= 0)
            {
                string directory = remote[..end];
                FtpObjectType? type = await ReadTypeAsync(client, directory, token);
                if (type == null)
                {
                    if (!createParents)
                    {
                        return null;
                    }
                    if (await client.CreateDirectory(directory, false, token))
                    {
                        type = FtpObjectType.Directory;
                    }
                    else
                    {
                        type = await ReadTypeAsync(client, directory, token);
                    }
                }
                if (type != FtpObjectType.Directory)
                {
                    throw new IOException("The FTP parent path is not an accessible directory.");
                }
                end = remote.IndexOf('/', end + 1);
            }
            return await ReadTypeAsync(client, remote, token);
        }

        /// <summary>Distinguishes a missing entry from a failed metadata lookup by listing its known parent when needed.</summary>
        /// <param name="client">The connected FTP client.</param>
        /// <param name="path">The absolute path beneath an existing parent.</param>
        /// <param name="token">The operation cancellation token.</param>
        /// <returns>The entry type, or null when absent.</returns>
        /// <exception cref="IOException">Metadata is unavailable or the entry is a symbolic link.</exception>
        private static async Task<FtpObjectType?> ReadTypeAsync(AsyncFtpClient client, string path, CancellationToken token)
        {
            FtpListItem? item = null;
            if (client.HasFeature(FtpCapability.MLST))
            {
                item = await client.GetObjectInfo(path, token: token);
                FtpReply reply = client.LastReply;
                if (reply.Code == "550" && (reply.Message == "No such file or directory." || reply.Message == "File not found."))
                {
                    return null;
                }
                if (item == null && reply.Code != "550")
                {
                    throw new IOException("The FTP server did not return entry metadata.", new FtpCommandException(reply));
                }
            }
            if (item == null)
            {
                int slash = path.LastIndexOf('/');
                string parent = slash == 0 ? "/" : path[..slash];
                string name = path[(slash + 1)..];
                // Some servers recognize LIST -a only when the directory was selected with CWD.
                await client.SetWorkingDirectory(parent, token);
                FtpListItem[] entries = await client.GetListing(parent, FtpListOption.NoPath | FtpListOption.AllFiles, token);
                if (!client.LastReply.Success)
                {
                    throw new IOException("The FTP directory could not be inspected.", new FtpCommandException(client.LastReply));
                }
                item = Array.Find(entries, entry => entry.Name == name);
            }
            if (item?.Type == FtpObjectType.Link)
            {
                throw new IOException("Symbolic links are not supported in the FTP storage path.");
            }
            return item?.Type;
        }

        /// <summary>Reads the transfer result on the control connection after the data stream has closed.</summary>
        /// <param name="client">The connected FTP client.</param>
        /// <param name="token">The operation cancellation token.</param>
        /// <returns>A task that completes when the server confirms the transfer.</returns>
        /// <exception cref="IOException">The server did not confirm the transfer.</exception>
        private static async Task ConfirmTransferAsync(AsyncFtpClient client, CancellationToken token)
        {
            FtpReply reply = await client.GetReply(token);
            if (reply.Type != FtpResponseType.PositiveCompletion)
            {
                throw new IOException("The FTP server did not confirm the transfer.", new FtpCommandException(reply));
            }
        }

        /// <summary>Publishes the completed upload, preserving the original on servers that reject rename over an existing file.</summary>
        /// <param name="client">The connected FTP client holding the reservation.</param>
        /// <param name="upload">The staged file.</param>
        /// <param name="destination">The final remote name.</param>
        /// <param name="replace">Whether the destination was found and may be replaced.</param>
        /// <param name="work">The private directory that can hold the previous version during replacement.</param>
        /// <returns>A task that completes after publication.</returns>
        /// <exception cref="FtpException">A rename or cleanup command failed.</exception>
        private static async Task PublishAsync(AsyncFtpClient client, string upload, string destination, bool replace, string work)
        {
            try
            {
                await client.Rename(upload, destination);
            }
            catch (FtpCommandException exception) when (replace && exception.CompletionCode is "550" or "553")
            {
                string backup = work + "/previous";
                await client.Rename(destination, backup);
                try
                {
                    await client.Rename(upload, destination);
                }
                catch
                {
                    await client.Rename(backup, destination);
                    throw;
                }
                await client.DeleteFile(backup);
            }
        }
    }
}
