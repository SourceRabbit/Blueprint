// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Net.Sockets;
using System.Security.Authentication;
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
        public override bool FileExists(string path)
        {
            return CheckExists(path, directory: false);
        }

        /// <inheritdoc/>
        public override bool DirectoryExists(string path)
        {
            return CheckExists(path, directory: true);
        }

        /// <inheritdoc/>
        /// <remarks>Sends MKD for the requested path. The parent directory must exist and the server may reject an existing directory.</remarks>
        public override void CreateDirectory(string path)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            try
            {
                using FtpClient client = CreateClient();
                client.Connect();
                FtpReply reply = client.Execute("MKD " + remote);
                if (!reply.Success)
                {
                    throw new FtpCommandException(reply);
                }
            }
            catch (FtpAuthenticationException exception)
            {
                throw new UnauthorizedAccessException("FTP authentication failed.", exception);
            }
            catch (Exception exception) when (exception is FtpException or SocketException or TimeoutException or AuthenticationException)
            {
                throw new IOException("The FTP directory could not be created.", exception);
            }
        }

        /// <inheritdoc/>
        public override void WriteFile(string path, Stream content)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            FileSystemOperations.ValidateWriteContent(content);
            UploadFiles([remote], [content]);
        }

        /// <inheritdoc/>
        public override void WriteFiles(string path, List<Stream> streams, List<string> finalNames)
        {
            string directory = fRootPath + "/" + ValidatePath(path);
            FileSystemOperations.ValidateWriteBatch(streams, finalNames);
            string[] remotePaths = finalNames.Select(name => directory + "/" + ValidatePath(name)).ToArray();
            UploadFiles(remotePaths, streams);
        }

        /// <summary>Uploads the given streams in order and confirms each transfer over the same FTP control connection.</summary>
        /// <param name="remotePaths">The validated absolute FTP destination paths.</param>
        /// <param name="streams">The corresponding caller-owned source streams.</param>
        /// <exception cref="UnauthorizedAccessException">FTP authentication fails.</exception>
        /// <exception cref="IOException">A source cannot be read or a transfer fails.</exception>
        private void UploadFiles(string[] remotePaths, IReadOnlyList<Stream> streams)
        {
            if (remotePaths.Length == 0)
            {
                return;
            }
            try
            {
                using FtpClient client = CreateClient();
                client.Connect();
                for (int i = 0; i < remotePaths.Length; i++)
                {
                    using (Stream destination = client.OpenWrite(remotePaths[i], FtpDataType.Binary, checkIfFileExists: false))
                    {
                        streams[i].CopyTo(destination);
                    }
                    FtpReply reply = client.GetReply();
                    if (reply.Type != FtpResponseType.PositiveCompletion)
                    {
                        throw new FtpCommandException(reply);
                    }
                }
            }
            catch (FtpAuthenticationException exception)
            {
                throw new UnauthorizedAccessException("FTP authentication failed.", exception);
            }
            catch (Exception exception) when (exception is FtpException or SocketException or TimeoutException or AuthenticationException)
            {
                throw new IOException("The FTP file could not be written.", exception);
            }
        }

        /// <inheritdoc/>
        public override void DeleteFile(string path)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            DeleteRemoteFiles([remote]);
        }

        /// <inheritdoc/>
        public override void DeleteFiles(string path, List<string> fileNames)
        {
            string directory = fRootPath + "/" + ValidatePath(path);
            FileSystemOperations.ValidateFileNames(fileNames);
            string[] remotePaths = fileNames.Select(name => directory + "/" + ValidatePath(name)).ToArray();
            DeleteRemoteFiles(remotePaths);
        }

        /// <summary>Deletes the given files in order over one FTP control connection.</summary>
        /// <param name="remotePaths">The validated absolute FTP file paths.</param>
        /// <exception cref="UnauthorizedAccessException">FTP authentication fails.</exception>
        /// <exception cref="IOException">The server cannot complete a deletion.</exception>
        private void DeleteRemoteFiles(string[] remotePaths)
        {
            if (remotePaths.Length == 0)
            {
                return;
            }
            try
            {
                using FtpClient client = CreateClient();
                client.Connect();
                foreach (string remote in remotePaths)
                {
                    FtpReply reply = client.Execute("DELE " + remote);
                    if (reply.Type != FtpResponseType.PositiveCompletion)
                    {
                        throw new FtpCommandException(reply);
                    }
                }
            }
            catch (FtpAuthenticationException exception)
            {
                throw new UnauthorizedAccessException("FTP authentication failed.", exception);
            }
            catch (Exception exception) when (exception is FtpException or SocketException or TimeoutException or AuthenticationException)
            {
                throw new IOException("The FTP file could not be deleted.", exception);
            }
        }

        /// <summary>Checks the requested entry over one FTP connection.</summary>
        /// <param name="path">The relative path of the entry.</param>
        /// <param name="directory">Whether to check for a directory instead of a file.</param>
        /// <returns>True if the requested entry exists.</returns>
        /// <exception cref="ArgumentException">The relative path is invalid.</exception>
        /// <exception cref="UnauthorizedAccessException">FTP authentication fails.</exception>
        /// <exception cref="IOException">The FTP check fails.</exception>
        private bool CheckExists(string path, bool directory)
        {
            string remote = fRootPath + "/" + ValidatePath(path);
            try
            {
                using (FtpClient client = CreateClient())
                {
                    client.Connect();
                    return directory ? client.DirectoryExists(remote) : client.FileExists(remote);
                }
            }
            catch (FtpAuthenticationException exception)
            {
                throw new UnauthorizedAccessException("FTP authentication failed.", exception);
            }
            catch (Exception exception) when (exception is FtpException or SocketException or TimeoutException or AuthenticationException)
            {
                throw new IOException(directory ? "The FTP directory could not be checked." : "The FTP file could not be checked.", exception);
            }
        }

        /// <summary>Creates a client with the provider's credentials and connection settings.</summary>
        /// <returns>An unconnected FTP client owned by the caller.</returns>
        private FtpClient CreateClient()
        {
            FtpConfig config = new FtpConfig
            {
                EncryptionMode = fUseTls ? FtpEncryptionMode.Explicit : FtpEncryptionMode.None,
                SanitizeUrlEncoding = false,
                SanitizeTraversal = false
            };
            return new FtpClient(fHost, fUsername, fPassword, fPort, config);
        }

        /// <summary>Rejects invalid FTP path components and names reserved by the provider.</summary>
        /// <param name="path">The unescaped relative FTP path.</param>
        /// <returns>The validated path.</returns>
        /// <exception cref="ArgumentException">The path contains an invalid or reserved name.</exception>
        private static string ValidatePath(string path)
        {
            string[] segments = FileSystemOperations.SplitRelativePath(path);
            if (segments.Any(segment => segment.Any(char.IsControl) || char.IsWhiteSpace(segment[^1]) || segment.StartsWith(WORK_PREFIX, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("The path contains an invalid or reserved FTP name.", nameof(path));
            }
            return path;
        }
    }
}
