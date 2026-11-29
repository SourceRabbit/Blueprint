// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.FileSystem
{
    /// <summary>A relative destination and a factory that opens its source when the batch reaches it.</summary>
    /// <param name="Path">The unescaped relative destination path.</param>
    /// <param name="OpenRead">Opens a readable stream. The batch disposes the stream after this file.</param>
    public sealed record FileWrite(string Path, Func<Stream> OpenRead);
}
