# Blueprint User Manual

<img src="https://raw.githubusercontent.com/SourceRabbit/Blueprint/main/Assets/BlueprintLogo.png" alt="Blueprint logo" width="120" align="left">

Blueprint is a backend application framework for .NET, **designed to provide a stable, consistent API across different underlying technologies**. Applications interact with Blueprint’s contracts and services, allowing infrastructure choices to evolve independently of business logic.

This manual describes the consumer API available in this repository. Examples target **.NET 10 and C# 14**. Start with [Getting Started](GettingStarted.md) to add Blueprint to your project, then follow [EShop - Checkout Tutorial](Database/Database-EShopCheckoutTutorial.md) for a complete application example.

<br clear="left">

## Getting Started

- [Getting Started](GettingStarted.md): install Blueprint from NuGet or use the DLL and PDB from the latest GitHub release.

<sub>[Full index](GettingStarted/GettingStarted-Index.md)</sub>

## Blueprint Entities

- [BlueprintEntity](Entities/Entitites-BlueprintEntity.md) describes the entity contract, inherited properties, and shared Entity API.
  - [BlueprintEntityDB](Entities/Entitites-BlueprintEntityDB.md) reads from and writes to SQL.
  - [BlueprintEntityRAM](Entities/Entitites-BlueprintEntityRAM.md) serves eligible queries from RAM and uses SQL Server Change Tracking to synchronize the cache.
- [Data Annotations](Entities/Entitites-DataAnnotations.md): configure fields, indexes, generated values, and concurrency tokens.
  - [Relationships](Entities/Entitites-Relationships.md): define foreign keys, reference properties, inverse collections, and automatic loading.
  - [Multilingual Properties](Entities/Entitites-MultilingualEntities.md): configure languages and read or update translations.
- [Entity Triggers](Entities/EntityTriggers/Entitites-EntityTriggers.md) shows how to declare and install prepared triggers, including [default foreign keys](Entities/EntityTriggers/PreparedTriggers/PreparedTrigger_MaintainDefaultForeignKey.md).

<sub>[Full index](Entities/Entities.md)</sub>

## Blueprint Database

- [BlueprintDatabase](Database/Database-BlueprintDatabase.md): understand the abstract base class, shared configuration, entity registration, and application lifetime.
  - [SqlDatabase](Database/Database-SqlDatabase.md): database provider for Microsoft SQL Server.
  - [MySQL](Database/Database-MySqlServer.md): Coming Soon.
- Entity Mapping
  - [Schema Synchronization](Database/Database-SchemaSynchronization.md): understand which database changes registration applies automatically.
- Reading and Writing Data
  - [Query Executors](Database/Database-QueryExecutors.md): the shared LINQ API and per-entity DB/RAM execution, including mixed AutoInclude graphs.
  - [Transactions](Database/Database-Transactions.md): group writes, prepare operations, validate before commit, and handle rollback or cancellation.
- [Lock Factory](Database/Database-BlueprintDatabase.md#lockfactory) coordinates work across servers that share a SQL Server database.
- Caching
  - [RAM Caching](Database/Database-RAMCaching.md): cache selected tables and synchronize committed SQL changes.
- Tutorials
  - [EShop - Checkout Tutorial](Database/Database-EShopCheckoutTutorial.md): create a website user, add an iPhone to the basket, and complete checkout with a transaction that saves the order, reduces stock, and clears the basket.

<sub>[Full index](Database/Database.md)</sub>

## Blueprint File System

- [BlueprintFileSystem](FileSystem/FileSystem-BlueprintFileSystem.md) defines the shared file and directory operations and resolves public URLs.
  - [LocalFileSystem](FileSystem/FileSystem-LocalFileSystem.md) stores files on disk under a configured directory.
  - [FtpFileSystem](FileSystem/FileSystem-FtpFileSystem.md) stores files on an FTP server and uses one session per batch.

<sub>[Full index](FileSystem/FileSystem.md)</sub>

## Blueprint File Storage

- [FileStorage](Storage/Storage-FileStorage.md) defines how to save file bytes with a size limit and optional extension restrictions.
  - [LocalFileStorage](Storage/Storage-LocalFileStorage.md) saves files on disk under names derived from their SHA-256 hash and original extension, and returns their public URLs.

<sub>[Full index](Storage/Storage.md)</sub>

## Blueprint Sessions

- [BlueprintSessionManager](Sessions/Sessions-Overview.md) explains how to open, edit, commit and destroy sessions.
  - [SqlSessionManager](Sessions/Sessions-Overview.md#sql-server) shares sessions across application instances using SQL Server. Configure [connection pooling](Sessions/Sessions-Overview.md#connection-pooling) in the connection string.
  - [Implement a provider](Sessions/Sessions-Overview.md#implement-a-provider) covers the storage operations and version checks.

<sub>[Full index](Sessions/Sessions.md)</sub>

## Blueprint Pipelines

- [Run a pipeline](Pipelines/Pipelines-Overview.md) explains how to register asynchronous steps, pass a shared context and handle failures.

<sub>[Full index](Pipelines/Pipelines.md)</sub>

## Blueprint Background Tasks

- [Background Tasks](BackgroundTasks.md): register work, use interval or daily schedules, and control execution.

<sub>[Full index](BackgroundTasks/BackgroundTasks-Index.md)</sub>

## Blueprint Email

- **Messages**
  - [BlueprintEmail](Email/Email-BlueprintEmail.md) describes the sender address, recipients, subject, and body of a message.
  - [BlueprintEmailAttachment](Email/Email-BlueprintEmail.md#blueprintemailattachment) describes an attached file, its contents, and its MIME type.
- **Senders**
  - [BlueprintEmailSender](Email/Email-BlueprintEmailSender.md) defines the shared methods for synchronous and asynchronous email submission.
  - [SMTPEmailSender](Email/Email-SMTPEmailSender.md) covers SMTP connection settings, authentication, and sending an invoice by email.

<sub>[Full index](Email/Email.md)</sub>

## Blueprint Log

- [BlueprintLog](Log/Log-BlueprintLog.md): understand the abstract `BlueprintLog` API, log levels, results, and available or planned implementations.
  - [SqlLog](Log/Log-SqlLog.md): log provider for Microsoft SQL Server.
  - [MySqlLog (Coming Soon)](Log/Log-MySqlLog.md)

<sub>[Full index](Log/Log.md)</sub>

## Blueprint System Metrics

- [BlueprintSystemMetricsReporter](SystemMetricsReporter/BlueprintSystemMetricsReporter.md) defines the shared API for system metrics reports.
  - [SqlSystemMetricsReporter](SystemMetricsReporter/SqlSystemMetricsReporter.md) stores system metrics reports in SQL Server.

<sub>[Full index](SystemMetricsReporter/SystemMetricsReporter.md)</sub>

## Blueprint Tests

- [Blueprint Tests](Tests/Tests.md) explains how to run tests, how they manage temporary databases, and how to register a new test.

<sub>[Full index](Tests/Tests-Index.md)</sub>

## Help

- [Troubleshooting](Troubleshooting.md): identify common configuration, mapping, query, and transaction problems.
- [Contributing](Contributing/Contributing.md): coding style, naming rules, documentation comments, and contribution guidelines.

<sub>[Full index](Help/Help.md)</sub>

## Reading the examples

Use `using Blueprint.Entities;` for the static Entity API. Most examples use the [Product contract](Database/Database-EShopCheckoutTutorial.md#define-a-contract) from the EShop checkout tutorial and assume its registration and an active `BlueprintDatabase`. A page that requires another contract shows that contract explicitly.

Code blocks are independent examples unless stated otherwise. Replace sample connection strings and IDs with values for your application. All database writes should be explicit: editing a loaded object's properties does not save it automatically.

<sub>[Getting Started index](GettingStarted/GettingStarted-Index.md)</sub>

[Repository overview](../Readme.md)
