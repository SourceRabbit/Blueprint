// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Net.Sockets;
using System.Security.Authentication;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Blueprint.FileSystem.Ftp
{
    /// <summary>A forward-only download stream that owns its FTP data stream and control connection.</summary>
    internal sealed class FtpReadStream : Stream
    {
        private readonly FtpClient fClient;
        private readonly Stream fSource;
        private bool fEndOfStream;
        private bool fDisposed;

        /// <summary>Connects the supplied client and opens a binary download at the start of the file.</summary>
        /// <param name="client">The FTP client whose ownership is transferred to the stream.</param>
        /// <param name="remotePath">The validated absolute FTP file path.</param>
        /// <exception cref="FtpException">The server rejects the login or download.</exception>
        /// <exception cref="IOException">The connection or data stream cannot be opened.</exception>
        internal FtpReadStream(FtpClient client, string remotePath)
        {
            fClient = client;
            try
            {
                client.Connect();
                fSource = client.OpenRead(remotePath, FtpDataType.Binary, restart: 0, checkIfFileExists: false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        public override bool CanRead => !fDisposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(fDisposed, this);
            ValidateBufferArguments(buffer, offset, count);
            if (count == 0 || fEndOfStream)
            {
                return 0;
            }
            try
            {
                int bytesRead = fSource.Read(buffer, offset, count);
                if (bytesRead == 0)
                {
                    fSource.Dispose();
                    FtpReply reply = fClient.GetReply();
                    if (reply.Type != FtpResponseType.PositiveCompletion)
                    {
                        throw new FtpCommandException(reply);
                    }
                    fEndOfStream = true;
                }
                return bytesRead;
            }
            catch (Exception exception) when (exception is IOException or FtpException or SocketException or TimeoutException or AuthenticationException)
            {
                Dispose();
                throw new IOException("The FTP file could not be read.", exception);
            }
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !fDisposed)
            {
                fDisposed = true;
                try
                {
                    if (!fEndOfStream)
                    {
                        fClient.Config.DisconnectWithQuit = false;
                        fSource.Dispose();
                    }
                }
                finally
                {
                    fClient.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        /// <inheritdoc/>
        public override void Flush() => ObjectDisposedException.ThrowIf(fDisposed, this);

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
