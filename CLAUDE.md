# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

SW.CloudFiles is a multi-cloud file storage abstraction library for .NET 10. It provides a unified `ICloudFilesService` interface (defined in `SimplyWorks.PrimitiveTypes`) implemented across four cloud providers — AWS S3, Azure Blob Storage, Google Cloud Storage, and Oracle Cloud Object Storage — plus a production filesystem provider (`FileSystem`, for servers without an object store) and a local filesystem provider intended for testing and local development (`LocalTests`).

## Build & Test Commands

```bash
# Build the entire solution
dotnet build SW.CloudFiles.sln

# Run all tests
dotnet test SW.CloudFiles.sln

# Run tests for a specific provider
dotnet test SW.CloudFiles.UnitTests/SW.CloudFiles.UnitTests.csproj
dotnet test SW.CloudFiles.AS.UnitTest/SW.CloudFiles.AS.UnitTest.csproj
dotnet test SW.CloudFiles.GC.UnitTests/SW.CloudFiles.GC.UnitTests.csproj
dotnet test SW.CloudFiles.OC.UnitTest/SW.CloudFiles.OC.UnitTest.csproj
dotnet test SW.CloudFiles.FileSystem.UnitTests/SW.CloudFiles.FileSystem.UnitTests.csproj  # needs nothing but a disk

# Pack a NuGet package
dotnet pack SW.CloudFiles.S3/SW.CloudFiles.S3.csproj -c Release
```

NuGet publishing is handled by CI on push to `main` (see `.github/workflows/nuget-publish.yml`). Tests are currently disabled in that workflow (`run-tests: 'false'`); the FileSystem tests run on Windows and Linux in `filesystem-tests.yml` on every pull request touching them.

## Project Structure

Each cloud provider is split into two packages:

| Core Project | Extensions Project | NuGet Package Prefix |
|---|---|---|
| `SW.CloudFiles.S3/` | `SW.CloudFiles.S3.Extensions/` | `SimplyWorks.CloudFiles.S3` |
| `SW.CloudFiles.AS/` | `SW.CloudFiles.AS.Extensions/` | `SimplyWorks.CloudFiles.AS` |
| `SW.CloudFiles.GC/` | `SW.CloudFiles.GC.Extensions/` | `SimplyWorks.CloudFiles.GC` |
| `SW.CloudFiles.OC/` | `SW.CloudFiles.OC.Extensions/` | `SimplyWorks.CloudFiles.OC` |
| `SW.CloudFiles.FileSystem/` | `SW.CloudFiles.FileSystem.Extensions/` | `SimplyWorks.CloudFiles.FileSystem` |
| `SW.CloudFiles.LocalTests/` | `SW.CloudFiles.LocalTests.Extensions/` | `SimplyWorks.CloudFiles.LocalTests` *(testing only)* |

- **Core projects** contain `CloudFilesService` (implements `ICloudFilesService`) and provider-specific `Options` class.
- **Extensions projects** contain `IServiceCollectionExtensions` for ASP.NET Core DI registration and helper extension methods for creating SDK clients from options.

## Architecture

### Interface Contract

All providers implement `ICloudFilesService` from `SimplyWorks.PrimitiveTypes`:

```csharp
WriteAsync(Stream, WriteFileSettings) -> RemoteBlob
WriteTextAsync(string, WriteFileSettings) -> RemoteBlob
OpenReadAsync(string key) -> Stream
ListAsync(string prefix) -> IEnumerable<CloudFileInfo>
GetMetadataAsync(string key) -> IReadOnlyDictionary<string,string>
DeleteAsync(string key) -> bool
GetUrl(string key) -> string
GetSignedUrl(string key, TimeSpan expiry) -> string
OpenWrite(WriteFileSettings) -> WriteWrapper
```

Note: `GetSignedUrl` throws `NotImplementedException` in Azure and Oracle providers.

`ListAsync` returns every object under the prefix on all providers. Before 10.0.4 the S3 and Oracle providers returned only the first page (1,000 keys) while Azure and GCS walked every page; S3 now follows `NextContinuationToken`, Oracle `NextStartWith` (`List_returns_every_object_beyond_the_first_page` covers S3 against SeaweedFS).

### Options Hierarchy

`CloudFilesOptions` (base, from PrimitiveTypes) holds `AccessKeyId`, `SecretAccessKey`, `BucketName`, `ServiceUrl`. Provider-specific subclasses add their own fields:

- `AzureCloudFilesOptions` — adds `Managed` (bool), `ManagedIdentityClientId`, `PublicServiceUrl`
- `GoogleCloudFilesOptions` — adds full service account JSON fields (`ProjectId`, `PrivateKey`, `ClientEmail`, etc.)
- `OracleCloudFilesOptions` — adds `TenantId`, `UserId`, `FingerPrint`, `RSAKey`, `Region`, `NamespaceName`; also provides `GetFileUrl()` helper

### DI Registration Pattern

Each Extensions project exposes a single method on `IServiceCollection`:

```csharp
services.AddS3CloudFiles(options => { ... });       // or bind from IConfiguration
services.AddAsCloudFiles(options => { ... });
services.AddGoogleCloudFiles(options => { ... });
services.AddOracleCloudFiles(options => { ... });
```

Configuration is read from the `"CloudFiles"` section in `appsettings.json` (`CloudFilesOptions.ConfigurationSection`), with optional programmatic override via the `Action<TOptions>` delegate.

### Automatic Lifecycle Rules

Every provider creates delete rules for temp-prefix objects at DI registration time, checks for existing rules and only adds missing (or disabled) ones, and writes every other rule back unchanged. Each also registers `ICloudFilesLifecycle` (PrimitiveTypes), which reads the rules back; the per-provider mapping lives in an internal static `*LifecycleRules` class with pure unit tests.

| Provider | Mechanism | Opt-out |
|----------|-----------|---------|
| S3 | S3 Lifecycle Configuration API | `S3CloudFilesOptions.DisableAutoLifecycle = true` |
| GCS | GCS Bucket Lifecycle API (`PatchBucket`) | `GoogleCloudFilesOptions.DisableAutoLifecycle = true` |
| Oracle | OCI Object Lifecycle Policy API (`PutObjectLifecyclePolicy`) | `OracleCloudFilesOptions.DisableAutoLifecycle = true` |
| Azure | Account lifecycle management policy via ARM (`Azure.ResourceManager.Storage` 1.6.2), only when `SubscriptionId` + `ResourceGroupName` are set | `AzureCloudFilesOptions.DisableAutoLifecycle = true` |
| FileSystem | No store to hold rules: `CloudFilesService.DeleteExpiredAsync` deletes by file age, run at startup and every `SweepInterval` by the `FileSystemExpirySweeper` hosted service | `FileSystemCloudFilesOptions.DisableAutoLifecycle = true` |
| LocalTests | N/A — call `CloudFilesService.Cleanup()` in test teardown | N/A |

Lifecycle prefixes: `temp1/` (1 day), `temp7/` (7 days), `temp30/` (30 days), `temp365/` (365 days).

The S3 lifecycle API replaces the whole configuration on every write; before 10.0.1 `AddS3CloudFiles` sent only the missing temp rules and so deleted every other rule on the bucket. `S3LifecycleRules.WithTempRules` now returns the full merged set.

`Azure.ResourceManager.Storage` is pinned to 1.6.2: 1.7+ needs an Azure.Core in which the Identity types moved into Core, which clashes with `Azure.Identity` 1.13 (CS0433) here and in every consuming app.

S3 and GCS also auto-create the bucket if it does not exist.

### S3: compatibility with non-AWS stores

`CreateClient()` sets `RequestChecksumCalculation`/`ResponseChecksumValidation` to `WHEN_REQUIRED`: the AWSSDK.S3 3.7.410+ default sends PutObject bodies as `aws-chunked` with a trailing CRC32, and stores that don't decode it (SeaweedFS, older MinIO) save the chunk framing into the object. It also returns a `CloudFilesS3Client`, whose pipeline drops the `x-amz-expiration` response header before unmarshalling, because the SDK throws `FormatException` on a malformed expiry date after the request has already succeeded. `S3CompatibleStoreTests` needs Docker (SeaweedFS via Testcontainers); `S3ExpirationHeaderTests` uses a local `HttpListener`.

### GCS: `StorageClient` and `UrlSigner` via DI

`CloudFilesService` (GCS) takes `GoogleCloudFilesOptions`, `StorageClient`, and `UrlSigner` via constructor injection. `AddGoogleCloudFiles` registers all three as singletons. `BuildGoogleCloudStorageClient()` and `BuildUrlSigner()` are public extension methods on `GoogleCloudFilesOptions` in the Extensions project.

### Oracle-Specific: Config File Auth

`AddOracleCloudFiles` writes PEM and OCI config files to the entry assembly directory, sets `OracleCloudFilesOptions.ConfigPath`, then creates a temporary `ObjectStorageClient` for lifecycle setup if enabled. The service constructor also creates its own `ObjectStorageClient` from `ConfigPath`.

### FileSystem Provider (production)

For servers with no object store (on-premises Windows). `AddFileSystemCloudFiles` binds `CloudFiles`, then applies the delegate (the delegate wins, unlike the older providers), validates (`RootPath` required and absolute — a Windows service's working directory is System32), creates the root, and registers one `CloudFilesService` as itself, `ICloudFilesService` and `ICloudFilesLifecycle`, plus the `FileSystemExpirySweeper` hosted service. Its extension class is `FileSystemServiceCollectionExtensions`, not `IServiceCollectionExtensions`.

- **Names (`KeyNames`).** A key's segments become folders; an object is its entry `{segment}~` (JSON: `Version`, content type, MD5 `Hash`, length, user metadata) and its content `{segment}~{version}` (32 lowercase hex, a fresh GUID per write). `~` is always escaped inside segments, so `a/b` and `a/b/c` coexist. Escaped as `%XX`: `% ~ < > : " \ | ? *`, control chars, trailing `.`/space, first letter of Windows device names; empty segment is `%`. `Decode` accepts only names `Encode` would produce, so hand-copied files are invisible. Don't change the encoding or the layout: they are the on-disk format.
- **Writes** put the content straight into its own `{segment}~{version}` file, `Flush(true)`, write the entry to `{segment}~{guid}.tmp`, then, holding the key's lock, rename the entry over the old one (the single commit point) and delete the previous version's content. A write that fails before the rename deletes its content and leaves the old object untouched. Content files are never replaced, so a write never waits on a reader: on Windows `File.Move(overwrite)` fails while the target is open even with `FileShare.Delete` (this is what failed the first Windows CI run). The entry is only open for the instant it is read whole into memory, and `FileRetry` covers that.
- **Locks.** 64 striped `SemaphoreSlim`s keyed by the entry path order writes, deletes and expiry of one key in one process. Nothing orders them across servers sharing a folder.
- **Readers** read the entry, then open the version it names with `FileShare.ReadWrite | FileShare.Delete`; if that version was deleted in between they read the entry again (3 tries). A damaged entry, or one whose `Version` isn't 32 hex digits, throws `InvalidDataException` (so it can't name a path outside its folder); `ListAsync` skips it. `FileRetry` retries `IOException`/`UnauthorizedAccessException` (not file/dir-not-found) for ~1.3 s.
- **Sweep** walks the whole root without following linked folders (`EnumerationOptions.AttributesToSkip` is `None`: dedup and Azure File Sync mark ordinary files as reparse points, and `.`-names count as hidden on Unix). Per object it expires by the entry's write time, re-checked under the key's lock in `Expire` just before deleting, so an object rewritten mid-sweep stays. It also removes `.tmp` leftovers and content no entry names once an hour old, and empty folders whose write time is an hour old (an emptied folder goes on the next sweep, never under a write that just created it).
- `SweepInterval` is validated to 1 minute–7 days: `PeriodicTimer` throws past ~49.7 days, after startup, which stops the host, and a bare number in configuration is days.
- `GetUrl` is `file:` + root + the URL-escaped key, so the key can be read off its end (Bitween does this); it doesn't open the file. `GetContentPathAsync(key)` gives the current content's path.

### LocalTests Provider

`AddLocalTestsCloudFiles` registers `CloudFilesService` (concrete) as a singleton **in addition to** the `ICloudFilesService` interface alias, so test classes can inject `CloudFilesService` directly and call `Cleanup()` in teardown. Storage root defaults to `Path.GetTempPath()/SW.CloudFiles.LocalTests/{BucketName}` via `LocalTestsCloudFilesOptions.ResolvedStoragePath`. Metadata is persisted as sidecar `.meta.json` files alongside each stored blob. `GetSignedUrl` returns the same `file://` URI as `GetUrl`. `OpenWrite` throws `NotImplementedException`.

## Known Issues / DI Lifetime Audit (2026-08-25)

A production incident on 2026-08-25 (invoice-attachment and shipment-label uploads hanging ~1 minute then failing) traced back to the S3 provider building a brand-new `AmazonS3Client` on every DI resolution (`ICloudFilesService` was `AddTransient`) with no explicit timeout, so any latency to the storage endpoint compounded through the AWS SDK's default ~100s timeout and several backoff retries. Fixed in 8.1.11 (S3 provider): `ICloudFilesService` is now `AddSingleton`, and `S3CloudFilesOptions.TimeoutSeconds`/`MaxErrorRetry` (defaults 15/2) are configurable via the `CloudFiles` config section or the `AddS3CloudFiles(options => ...)` delegate.

Prompted by that incident, the other three network-backed providers were audited for the same class of bug (fresh client construction on every resolution instead of reusing a pooled, thread-safe SDK client):

- **Azure (`SW.CloudFiles.AS`) — same bug, and worse. Fixed alongside S3.** `ICloudFilesService` was also `AddTransient`, and `CloudFilesService`'s constructor called `cloudFilesOptions.CreateClient()` itself rather than using the `BlobContainerClient` the DI extension registered as a singleton — that singleton registration was dead code, never actually injected anywhere. Worse than the S3 case: in the non-managed-identity (shared-key) auth path, `CreateClient()` does a **synchronous, blocking `GetBlobContainers()` list call** plus an existence check — a real network round-trip, not just a fresh TCP/TLS handshake — on every single construction. Fixed: `CloudFilesService` now takes `BlobContainerClient` as a constructor parameter (reusing the singleton), and `ICloudFilesService` is registered `AddSingleton`.
- **Oracle (`SW.CloudFiles.OC`) — milder version, fixed alongside S3.** Was `AddScoped` (so only once per HTTP request rather than per resolution, unlike S3/Azure's `AddTransient`), but the constructor still built a fresh `ObjectStorageClient` + `UploadManager` per request scope, including a `ConfigFileAuthenticationDetailsProvider` re-reading the PEM/config file from disk each time. Fixed: registered `AddSingleton` instead, so the client is built once for the process lifetime.
- **Google Cloud (`SW.CloudFiles.GC`) — already correct, no change needed.** `ICloudFilesService` is `AddScoped`, but the actual `StorageClient`/`UrlSigner` doing the I/O are `AddSingleton` and injected in — no repeated client construction regardless of the wrapper service's lifetime. This is the reference-correct pattern the other providers now follow.
- **LocalTests** and **FileSystem** — file-based, no network client involved, not applicable.

None of Azure/GCS/Oracle are referenced by any Traxis service (only the S3 provider is, via `AddS3CloudFiles()` in all 8 backend microservices) — this was pure library-quality debt with no live-incident urgency, unlike the S3 fix.

Note: `SW.CloudFiles.AS.UnitTest` and `SW.CloudFiles.OC.UnitTest` fail locally regardless of these changes (confirmed by reverting and re-running) — they appear to be integration tests requiring live cloud credentials, consistent with CI's `run-tests: 'false'` in `nuget-publish.yml`. Not a regression from this audit.

## Key Dependencies

- `SimplyWorks.PrimitiveTypes` v8.1.3 — shared interface and base types (all providers)
- `AWSSDK.S3` — S3 provider
- `Azure.Storage.Blobs` + `Azure.Identity` — Azure provider (Managed Identity support)
- `Google.Cloud.Storage.V1` — GCP provider
- `Oci.ObjectstorageService` — Oracle provider
