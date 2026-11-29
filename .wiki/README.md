# Blueprint User Manual

<img src="https://raw.githubusercontent.com/SourceRabbit/Blueprint/main/Assets/BlueprintLogo.png" alt="Blueprint logo" width="120" align="left">

Blueprint is a backend application framework for .NET, **designed to provide a stable, consistent API across different underlying technologies**. Applications interact with Blueprint’s contracts and services, allowing infrastructure choices to evolve independently of business logic.

This manual describes the consumer API available in this repository. Examples target **.NET 10 and C# 14**. Start with [Getting Started](GettingStarted.md) to add Blueprint to your project, then follow [EShop - Checkout Tutorial](Database-EShopCheckoutTutorial.md) for a complete application example.

<br clear="left">

## Getting Started

- [Getting Started](GettingStarted.md): install Blueprint from NuGet or use the DLL and PDB from the latest GitHub release.

## Entities

- [BlueprintEntity](Entitites-BlueprintEntity.md) describes the entity contract, inherited properties, and shared Entity API.
  - [BlueprintEntityDB](Entitites-BlueprintEntityDB.md) reads from and writes to SQL.
  - [BlueprintEntityRAM](Entitites-BlueprintEntityRAM.md) serves eligible queries from RAM and uses SQL Server Change Tracking to synchronize the cache.
- [Data Annotations](Entitites-DataAnnotations.md): configure fields, indexes, generated values, and concurrency tokens.
  - [Relationships](Entitites-Relationships.md): define foreign keys, reference properties, inverse collections, and automatic loading.
  - [Multilingual Entities](Entitites-MultilingualEntities.md): configure languages and read or update translations.
- [Entity Triggers](Entitites-EntityTriggers.md) shows how to maintain counts and calculated values from C# entity declarations.

## Blueprint Database

- [BlueprintDatabase](Database-BlueprintDatabase.md): understand the abstract base class, shared configuration, entity registration, and application lifetime.
  - [SqlDatabase](Database-SqlDatabase.md): database provider for Microsoft SQL Server.
  - [MySQL](Database-MySqlServer.md): Coming Soon.
- Entity Mapping
  - [Schema Synchronization](Database-SchemaSynchronization.md): understand which database changes registration applies automatically.
- Reading and Writing Data
  - [Query Executors](Database-QueryExecutors.md): the shared LINQ API and per-entity DB/RAM execution, including mixed AutoInclude graphs.
  - [Transactions](Database-Transactions.md): group writes, prepare operations, validate before commit, and handle rollback or cancellation.
- Caching
  - [RAM Caching](Database-RAMCaching.md): cache selected tables and synchronize committed SQL changes.
- Tutorials
  - [EShop - Checkout Tutorial](Database-EShopCheckoutTutorial.md): create a website user, add an iPhone to the basket, and complete checkout with a transaction that saves the order, reduces stock, and clears the basket.

## File System

[`BlueprintFileSystem`](../Visual%20Studio%20Project/Blueprint/FileSystem/BlueprintFileSystem.cs) in `Blueprint.FileSystem` defines asynchronous file operations for paths relative to the provider's root. `FileExistsAsync` returns `true` for a file and `false` for a missing path or a directory. Access and I/O failures propagate to the caller. `WriteAsync` accepts a readable stream, `OpenReadAsync` returns a stream for the caller to dispose, `CopyAsync` copies a file within the provider, and `DeleteAsync` removes a file. Writing or copying over an existing file requires `overwrite: true`.

Every provider requires a `publicBaseURL`, the absolute HTTP or HTTPS directory URL at which the web server serves the storage root. Configure it without credentials, a query, or a fragment. The read-only `PublicBaseURL` property includes a trailing slash. `GetPublicUrl(path)` takes the same unescaped relative path used to store a file, encodes each name, and returns its absolute `Uri` without checking whether the file exists.

[`LocalFileSystem`](../Visual%20Studio%20Project/Blueprint/FileSystem/Local/LocalFileSystem.cs) in `Blueprint.FileSystem.Local` stores files on disk. Pass the storage directory and its public base URL to the constructor. For example, when the site serves `wwwroot/assets` at `http://localhost:5051/assets/`, both the CMS and the site can use this mapping:

```csharp
using Blueprint.FileSystem;
using Blueprint.FileSystem.Local;

BlueprintFileSystem storage = new LocalFileSystem("wwwroot/assets", new Uri("http://localhost:5051/assets/"));
Uri photoURL = storage.GetPublicUrl("Products/Photos/1.png");
// http://localhost:5051/assets/Products/Photos/1.png
```

The constructor creates the storage directory if needed. Writes and copies publish the completed file from a temporary file in the destination directory. Use a storage directory controlled by the application, including its directory structure. The provider rejects symbolic links and reparse points at the root and in relative paths.

[`FtpFileSystem`](../Visual%20Studio%20Project/Blueprint/FileSystem/Ftp/FtpFileSystem.cs) in `Blueprint.FileSystem.Ftp` maps an FTP directory to the same public URL contract. For example, given the configured login password:

```csharp
using Blueprint.FileSystem;
using Blueprint.FileSystem.Ftp;

BlueprintFileSystem storage = new FtpFileSystem("ftp.example.com", "catalog", password, "/assets", new Uri("https://cdn.example.com/assets/"));
```

The default is explicit FTPS on port 21 with certificate validation. Use `useTls: false` for a plain FTP server. Use a dedicated account confined by the server to application-controlled storage. Give it permission to list, read, write, rename and delete files, and to create and remove directories. Point the HTTP server or CDN at the same assets directory.

Writes reserve the destination with a temporary directory beginning with `.blueprint-ftp-` and publish the file after the server confirms the transfer. If the process or server stops during publication, inspect that directory before removing it. A file named `previous` is the saved original on servers that require a two-step replacement. Reads and copies use temporary local disk space released when the read stream is disposed.

[`SFtpFileSystem`](../Visual%20Studio%20Project/Blueprint/FileSystem/Sftp/SFtpFileSystem.cs) in `Blueprint.FileSystem.Sftp` uses SFTP over SSH (port 22 by default). Pass the host, username, password, existing absolute SFTP directory, public HTTP(S) URL and trusted SSH host key fingerprint to its constructor. Use the OpenSSH `SHA256:…` fingerprint for the host key negotiated by the client. Each operation verifies the server key before login. Writes create missing subdirectories and stage the data before renaming the completed file. Replacing an existing file uses the OpenSSH POSIX rename extension. Use an application-controlled storage directory. Dispose returned read streams to release temporary local disk space.

`BulkWriteAsync(files, overwrite, fileWritten, cancellationToken)` accepts an ordered list of `FileWrite` destinations and stream factories. Each provider opens and disposes one source at a time. FTP and SFTP reuse one authenticated connection for a successful batch. Create-only remote batches stream directly to new destination names, which may be visible during transfer. Publish database references after the batch completes. The optional callback reports completed files in order, including those preceding an error.

## Background Tasks

- [Background Tasks](BackgroundTasks.md): register work, use interval or daily schedules, and control execution.

## Email

- **Messages**
  - [BlueprintEmail](Email-BlueprintEmail.md) describes the sender address, recipients, subject, and body of a message.
  - [BlueprintEmailAttachment](Email-BlueprintEmail.md#blueprintemailattachment) describes an attached file, its contents, and its MIME type.
- **Senders**
  - [BlueprintEmailSender](Email-BlueprintEmailSender.md) defines the shared methods for synchronous and asynchronous email submission.
  - [SMTPEmailSender](Email-SMTPEmailSender.md) covers SMTP connection settings, authentication, and sending an invoice by email.

## Log

- [BlueprintLog](Log-BlueprintLog.md): understand the abstract `BlueprintLog` API, log levels, results, and available or planned implementations.
  - [SqlLog](Log-SqlLog.md): log provider for Microsoft SQL Server.
  - [MySqlLog (Coming Soon)](Log-MySqlLog.md)

## Help

- [Troubleshooting](Troubleshooting.md): identify common configuration, mapping, query, and transaction problems.
- [Contributing](Contributing.md): coding style, naming rules, documentation comments, and contribution guidelines.

## Reading the examples

Use `using Blueprint.Entities;` for the static Entity API. Most examples use the [Product contract](Database-EShopCheckoutTutorial.md#define-a-contract) from the EShop checkout tutorial and assume its registration and an active `BlueprintDatabase`. A page that requires another contract shows that contract explicitly.

Code blocks are independent examples unless stated otherwise. Replace sample connection strings and IDs with values for your application. All database writes should be explicit: editing a loaded object's properties does not save it automatically.

[Repository overview](../Readme.md)
