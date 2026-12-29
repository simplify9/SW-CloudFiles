# SW.CloudFiles

[![Build and Publish NuGet Package](https://github.com/simplify9/SW-CloudFiles/actions/workflows/nuget-publish.yml/badge.svg)](https://github.com/simplify9/SW-CloudFiles/actions/workflows/nuget-publish.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![Contributions welcome](https://img.shields.io/badge/contributions-welcome-orange.svg)](CONTRIBUTING.md)

| **Package** | **Version** |
|-------------|-------------|
| SimplyWorks.CloudFiles.S3 | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.S3.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.S3/) |
| SimplyWorks.CloudFiles.S3.Extensions | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.S3.Extensions.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.S3.Extensions/) |
| SimplyWorks.CloudFiles.AS | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.AS.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.AS/) |
| SimplyWorks.CloudFiles.AS.Extensions | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.AS.Extensions.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.AS.Extensions/) |
| SimplyWorks.CloudFiles.GC | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.GC.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.GC/) |
| SimplyWorks.CloudFiles.GC.Extensions | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.GC.Extensions.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.GC.Extensions/) |
| SimplyWorks.CloudFiles.OC | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.OC.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.OC/) |
| SimplyWorks.CloudFiles.OC.Extensions | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.OC.Extensions.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.OC.Extensions/) |
| SimplyWorks.CloudFiles.FileSystem | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.FileSystem.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.FileSystem/) |
| SimplyWorks.CloudFiles.FileSystem.Extensions | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.FileSystem.Extensions.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.FileSystem.Extensions/) |
| SimplyWorks.CloudFiles.LocalTests | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.LocalTests.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.LocalTests/) |
| SimplyWorks.CloudFiles.LocalTests.Extensions | [![NuGet](https://img.shields.io/nuget/v/SimplyWorks.CloudFiles.LocalTests.Extensions.svg)](https://www.nuget.org/packages/SimplyWorks.CloudFiles.LocalTests.Extensions/) |

## Introduction

**SW.CloudFiles** is a unified, multi-cloud storage abstraction library for .NET 10 that provides a consistent interface across different cloud storage providers. It simplifies cloud storage operations by offering a single API that works with multiple cloud providers without vendor lock-in.

### Supported Cloud Providers

- **🚀 S3-Compatible Storage** (AWS S3, DigitalOcean Spaces, MinIO, etc.)
- **☁️ Azure Blob Storage**
- **🌐 Google Cloud Storage**
- **🔶 Oracle Cloud Storage**
- **🗄️ Filesystem** — a folder on a disk or network share, for production on servers without an object store
- **🧪 Local Filesystem** — for testing and local development only

The library provides both core functionality and ASP.NET Core dependency injection extensions for easy integration into web applications.

## Installation

Choose the appropriate package based on your cloud storage provider:

### S3-Compatible Storage (AWS S3, DigitalOcean Spaces, MinIO, etc.)
```bash
dotnet add package SimplyWorks.CloudFiles.S3.Extensions
```

### Azure Blob Storage
```bash
dotnet add package SimplyWorks.CloudFiles.AS.Extensions
```

### Google Cloud Storage
```bash
dotnet add package SimplyWorks.CloudFiles.GC.Extensions
```

### Oracle Cloud Storage
```bash
dotnet add package SimplyWorks.CloudFiles.OC.Extensions
```

### Filesystem (production: a disk or network share)
```bash
dotnet add package SimplyWorks.CloudFiles.FileSystem.Extensions
```

### Local Filesystem (Testing / Local Development Only)
```bash
dotnet add package SimplyWorks.CloudFiles.LocalTests.Extensions
```

> Install the core package (e.g. `SimplyWorks.CloudFiles.S3`) only if you need to reference the service or options types directly without the DI extensions.

## Getting Started

All providers implement the same `ICloudFilesService` interface from [SimplyWorks.PrimitiveTypes](https://github.com/simplify9/PrimitiveTypes), ensuring a consistent API.

### Configuration

#### Option 1: appsettings.json

```json
{
  "CloudFiles": {
    "AccessKeyId": "your-access-key",
    "SecretAccessKey": "your-secret-key",
    "BucketName": "your-bucket-name",
    "ServiceUrl": "https://your-service-url"
  }
}
```

#### Option 2: Programmatic configuration

```csharp
// S3-Compatible Storage
services.AddS3CloudFiles(o => {
    o.AccessKeyId = "your-access-key";
    o.SecretAccessKey = "your-secret-key";
    o.ServiceUrl = "https://s3.amazonaws.com";
    o.BucketName = "your-bucket-name";
});

// Azure Blob Storage
services.AddAsCloudFiles(o => {
    o.AccessKeyId = "your-account-name";
    o.SecretAccessKey = "your-account-key";
    o.ServiceUrl = "https://youraccount.blob.core.windows.net";
    o.BucketName = "your-container-name";
});

// Google Cloud Storage
services.AddGoogleCloudFiles(o => {
    o.ProjectId = "your-project-id";
    o.BucketName = "your-bucket-name";
    o.ClientEmail = "service-account@project.iam.gserviceaccount.com";
    o.PrivateKey = "-----BEGIN RSA PRIVATE KEY-----\n...";
    // ... other service account fields
});

// Oracle Cloud Storage
services.AddOracleCloudFiles(o => {
    o.TenantId = "your-tenant-ocid";
    o.UserId = "your-user-ocid";
    o.FingerPrint = "xx:xx:xx:...";
    o.Region = "us-ashburn-1";
    o.BucketName = "your-bucket-name";
    o.NamespaceName = "your-namespace";
    o.RSAKey = "-----BEGIN RSA PRIVATE KEY-----\n...";
});

// Local Filesystem — testing and local development only
services.AddLocalTestsCloudFiles(o => {
    o.BucketName = "my-test-bucket";
    // StoragePath is optional — defaults to {GetTempPath()}/SW.CloudFiles.LocalTests/{BucketName}
});
```

### Dependency Injection

Inject `ICloudFilesService` into your controllers or services:

```csharp
public class FileController : ControllerBase
{
    private readonly ICloudFilesService _cloudFilesService;

    public FileController(ICloudFilesService cloudFilesService)
    {
        _cloudFilesService = cloudFilesService;
    }
}
```

## Usage Examples

### Upload a File

```csharp
var result = await _cloudFilesService.WriteAsync(fileStream, new WriteFileSettings
{
    Key = "uploads/document.pdf",
    ContentType = "application/pdf",
    Public = true,
    Metadata = new Dictionary<string, string>
    {
        ["UploadedBy"] = "user123"
    }
});
// result.Location contains the public URL or a 1-hour signed URL
```

### Upload Text Content

```csharp
var result = await _cloudFilesService.WriteTextAsync("Hello, World!", new WriteFileSettings
{
    Key = "messages/hello.txt",
    ContentType = "text/plain"
});
```

### Download a File

```csharp
using var stream = await _cloudFilesService.OpenReadAsync("uploads/document.pdf");
using var fileStream = File.Create("local-copy.pdf");
await stream.CopyToAsync(fileStream);
```

### List Files

```csharp
var files = await _cloudFilesService.ListAsync("uploads/");
foreach (var file in files)
    Console.WriteLine($"{file.Key}  {file.Size} bytes");
```

### Keys

A key names one object inside the configured bucket or container. The S3, Azure, Google, Oracle and
local-test providers refuse, with an `ArgumentException`, a key that is empty or has a segment that
is `.` or `..` (`reports/../other/x`); a backslash counts as a separator. Such a segment is folded
away on the way to an address and would name something else, on Azure a blob in another container.
Dots inside a name (`1.2.0`, `.hidden`, `..notes`) are fine. A listing prefix follows the same rule
for every segment but its last, which may be the start of a name. The `FileSystem` provider encodes
names its own way and was already contained.

If a key is built from text someone else supplies, still validate that text yourself: this check
keeps a key inside the bucket, not inside the folder you meant.

### Generate URLs

```csharp
// Permanent public URL
var publicUrl = _cloudFilesService.GetUrl(key);

// Time-limited signed URL
var signedUrl = _cloudFilesService.GetSignedUrl(key, TimeSpan.FromHours(2));
```

### Delete a File

```csharp
bool deleted = await _cloudFilesService.DeleteAsync("uploads/document.pdf");
```

### Get File Metadata

```csharp
var metadata = await _cloudFilesService.GetMetadataAsync(key);
// Always includes: ContentType, Hash, ContentLength
```

### ASP.NET Core Controller Example

```csharp
[ApiController]
[Route("api/[controller]")]
public class FilesController : ControllerBase
{
    private readonly ICloudFilesService _cloudFilesService;

    public FilesController(ICloudFilesService cloudFilesService)
    {
        _cloudFilesService = cloudFilesService;
    }

    [HttpPost("upload")]
    public async Task<IActionResult> UploadFile([FromForm] IFormFile file)
    {
        if (file == null || file.Length == 0)
            return BadRequest("No file uploaded");

        var result = await _cloudFilesService.WriteAsync(file.OpenReadStream(), new WriteFileSettings
        {
            Key = $"uploads/{Guid.NewGuid()}/{file.FileName}",
            ContentType = file.ContentType,
            Public = true,
            CloseInputStream = false
        });

        return Ok(new { url = result.Location, size = result.Size, fileName = result.Name });
    }

    [HttpGet("download/{*filePath}")]
    public async Task<IActionResult> DownloadFile(string filePath)
    {
        try
        {
            var stream = await _cloudFilesService.OpenReadAsync(filePath);
            var metadata = await _cloudFilesService.GetMetadataAsync(filePath);
            return File(stream, metadata["ContentType"], Path.GetFileName(filePath));
        }
        catch
        {
            return NotFound();
        }
    }

    [HttpDelete("{*filePath}")]
    public async Task<IActionResult> DeleteFile(string filePath)
    {
        var success = await _cloudFilesService.DeleteAsync(filePath);
        return success ? Ok() : NotFound();
    }
}
```

## Automatic Lifecycle Management

Every provider creates **delete lifecycle rules** for temp-prefix objects on startup — Azure once it can reach the storage account's policy (see below). This is useful for objects that are only needed temporarily.

| Prefix | Expiry |
|--------|--------|
| `temp1/`   | 1 day   |
| `temp7/`   | 7 days  |
| `temp30/`  | 30 days |
| `temp365/` | 365 days |

Rules are only added if they don't already exist (a disabled temp rule is switched back on). Every other rule on the bucket is kept as it is. Before 10.0.1 the S3 provider wrote only the missing temp rules, which replaced the bucket's whole configuration and deleted any other rules on it.

### Reading the rules back

Each provider also registers `ICloudFilesLifecycle` (from `SimplyWorks.PrimitiveTypes`), which reports the bucket's deletion rules as the storage service has them — prefix, days and whether each is enabled — so an app can say how long a file under a given key is kept:

```csharp
var lifecycle = await serviceProvider.GetRequiredService<ICloudFilesLifecycle>().GetLifecycleAsync();
var rule = lifecycle.RuleFor("temp30/invoices/123.pdf");   // null when nothing deletes it
```

Only rules that delete by age are reported; rules that move objects to another tier, delete on a date, or only reach tagged objects are left out. `Unavailable` explains when the rules can't be known without more configuration (Azure without its policy settings).

### Disabling Lifecycle Management

Set `DisableAutoLifecycle = true` in any provider's options to skip the automatic rule setup:

```csharp
services.AddS3CloudFiles(o => {
    // ... other config
    o.DisableAutoLifecycle = true;
});

services.AddGoogleCloudFiles(o => {
    // ... other config
    o.DisableAutoLifecycle = true;
});

services.AddOracleCloudFiles(o => {
    // ... other config
    o.DisableAutoLifecycle = true;
});

services.AddAsCloudFiles(o => {
    // ... other config
    o.DisableAutoLifecycle = true;
});
```

### Provider Support

| Provider | Lifecycle support | Notes |
|----------|------------------|-------|
| S3 | ✅ Automatic | Rules applied via S3 Lifecycle Configuration API |
| Google Cloud | ✅ Automatic | Rules applied via GCS Bucket Lifecycle API; bucket is created if it doesn't exist |
| Oracle Cloud | ✅ Automatic | Rules applied via OCI Object Lifecycle Policy API |
| Filesystem | ✅ Automatic | No store to keep rules: the provider deletes expired files itself, at startup and every `SweepInterval` (an hour). Opt out with `DisableAutoLifecycle`. |
| Azure Blob | ✅ Automatic, once configured | The rules live in the storage account's [lifecycle management policy](https://learn.microsoft.com/en-us/azure/storage/blobs/lifecycle-management-overview), on the Azure Resource Manager plane. Set `SubscriptionId` and `ResourceGroupName` (and `StorageAccountName` when the service URL is a custom domain or private link). The managed identity, or a service principal in `AZURE_TENANT_ID` / `AZURE_CLIENT_ID` / `AZURE_CLIENT_SECRET`, needs `Microsoft.Storage/storageAccounts/managementPolicies/read` and `write` — Storage Account Contributor has them; Storage Blob Data Contributor doesn't. Rules are named `{container}-temp30` and filtered to `{container}/temp30/`, so other containers' rules are untouched. Changes can take up to 24 hours to apply. Without the two settings nothing is created and nothing deletes temp files. |

## Signed URLs

All four providers support `GetSignedUrl(key, expiry)`:

| Provider | Mechanism |
|----------|-----------|
| S3 | Pre-signed URL (AWS Signature V4) |
| Google Cloud | Signed URL (V4 signing via service account credentials) |
| Azure (shared key) | Blob SAS token |
| Azure (managed identity) | User Delegation SAS token |
| Oracle Cloud | Pre-Authenticated Request (PAR) — creates a server-side resource on Oracle |

> **Note:** Oracle PARs are server-side objects. Each call to `GetSignedUrl` creates a new PAR on Oracle Cloud.

## Provider-Specific Notes

### S3-Compatible Storage
- Works with AWS S3, DigitalOcean Spaces, MinIO, and any S3-compatible service.
- Bucket is created automatically if it does not exist.
- The underlying `AmazonS3Client` is built once and reused for the life of the process (`ICloudFilesService` is registered as a singleton) rather than per call.
- `TimeoutSeconds` (default `15`) and `MaxErrorRetry` (default `2`) on `S3CloudFilesOptions` bound the client's per-request timeout and automatic retry count, so a genuine outage on the storage endpoint fails fast instead of hanging on the AWS SDK's much longer defaults:
  ```csharp
  services.AddS3CloudFiles(o => {
      o.TimeoutSeconds = 20;
      o.MaxErrorRetry = 1;
  });
  ```

### Azure Blob Storage

- **Container access**: with an account key, a container that doesn't exist is created **private**. Files are reached with `GetSignedUrl`; `GetUrl` gives a blob's address, which then needs a signature to open. Set `PublicRead = true` to create the container so that anyone can read a blob by its address (never list them). Azure sets this per container, not per file, so `Public = true` on a write doesn't change it. A container that already exists keeps the access it has: until 10.0.6 this provider created containers open to anonymous reading and listing, so check any it created and switch them to private in Azure unless you rely on it.
- Container is created automatically if it does not exist.
- **Managed Identity**: Set `Managed = true`. Optionally set `ManagedIdentityClientId` for a user-assigned identity; omit it to use the system-assigned identity or ambient `DefaultAzureCredential`.
- **Public URL override**: If you connect via private link (`ServiceUrl`) but need public-facing URLs, set `PublicServiceUrl` to the standard public endpoint (e.g. `https://account.blob.core.windows.net`).
- The underlying `BlobContainerClient` is built once and reused for the life of the process (`ICloudFilesService` is registered as a singleton) rather than per call.

```csharp
// Managed Identity example
services.AddAsCloudFiles(o => {
    o.ServiceUrl = "https://youraccount.blob.core.windows.net";
    o.BucketName = "your-container";
    o.Managed = true;
    o.ManagedIdentityClientId = "your-client-id"; // omit for system-assigned
    o.PublicServiceUrl = "https://youraccount.blob.core.windows.net"; // optional
});
```

### Google Cloud Storage
- Requires a service account with Storage Object Admin role on the bucket.
- Bucket is created automatically if it does not exist (requires Storage Admin role on the project).
- `GetSignedUrl` uses V4 signing via the service account's private key.

### Oracle Cloud Storage
- OCI credentials (`UserId`, `TenantId`, `FingerPrint`, `RSAKey`) are written to temporary files on startup and used to authenticate via `ConfigFileAuthenticationDetailsProvider`.
- `GetSignedUrl` creates a Pre-Authenticated Request (PAR) with read-only access.
- The underlying `ObjectStorageClient` is built once and reused for the life of the process (`ICloudFilesService` is registered as a singleton) rather than per request.

### Filesystem

For a server with no object store at hand, such as an on-premises Windows server, where running MinIO
or SeaweedFS would be more than the job needs. Objects are files in a folder on a local disk or a
network share.

```json
{
  "CloudFiles": {
    "RootPath": "D:\\BitweenData",
    "BucketName": "bitween"
  }
}
```

```csharp
services.AddFileSystemCloudFiles(); // or AddFileSystemCloudFiles(o => o.RootPath = @"D:\BitweenData")
```

| Setting | Default | |
|---|---|---|
| `RootPath` | *(required)* | An absolute folder or UNC path. Relative paths are refused: a Windows service starts in `C:\Windows\System32`. Created when missing. |
| `BucketName` | *(none)* | Optional. When set, keys live in `{RootPath}\{BucketName}`, so several applications can share a root. |
| `DisableAutoLifecycle` | `false` | Stops deleting `temp1/`, `temp7/`, `temp30/` and `temp365/` files by age. |
| `SweepInterval` | `01:00:00` | How often expired files are looked for: between one minute and seven days. Write it as `hh:mm:ss`; a bare number is read as days. |

**Secure the folder before first use.** The provider creates `RootPath` with whatever permissions its
parent folder passes on, and `WriteFileSettings.Public` has no effect: the folder's permissions are the
only thing keeping the files private. Create the folder yourself and give access only to the account the
service runs as and to administrators, for example:

```powershell
New-Item -ItemType Directory D:\BitweenData
icacls D:\BitweenData /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" "NT SERVICE\Bitween:(OI)(CI)M"
```

Anyone who can write there can change the files, and Bitween runs the adapter packages it stores.

**How objects are stored.** The key `temp30/docs/42/input` is two files in `temp30\docs\42`: `input~`,
a small JSON entry with the content type, MD5 hash, length and metadata, and `input~{version}`, the
content, whose name the entry gives. The `~` lets a key and keys under it exist together (`a/b` and
`a/b/c`), as in an object store. Characters Windows forbids, `%` and `~`, a trailing dot or space, and
device names such as `CON` are escaped as `%XX`. Everything else, other scripts included, is kept, so the
folders read like the keys. Files put in the folder by hand aren't seen.

**What it guarantees.**

- A write stores its content in a new file of its own, flushed to disk, then replaces the entry. That one
  rename is when the write takes effect, so a reader sees the old object or the new one, content and
  metadata together, never part of one, even when several writes to a key run at once or one fails.
- A file being read can still be replaced or deleted, on Windows as on Linux: the reader keeps the
  version it opened.
- A file held by another program for a moment, such as an antivirus scan, is retried for about a second.
- `GetMetadataAsync` returns `Hash` (the content's MD5, like an S3 ETag), `ContentType` and
  `ContentLength`, and these win over user metadata with the same names, as on S3. A missing key throws
  `FileNotFoundException`; an entry that has been damaged throws `InvalidDataException`, and listing
  skips it.
- `DeleteAsync` returns `true` whether or not the key existed, as on S3.
- Files deduplicated by Windows Server's Data Deduplication or tiered by Azure File Sync are read and
  expired like any other. Linked folders (symbolic links, junctions) aren't followed.

**Its limits.**

- Keys differ only by case name the same file on Windows and macOS (`Docs/a` and `docs/a`).
- A segment between slashes may be at most 210 bytes once escaped.
- `GetUrl` and `GetSignedUrl` return a `file:` URL ending in the key, for callers that read the key off
  the end of a URL. It doesn't open the file: `GetContentPathAsync(key)` gives the content's path now,
  which the next write to the key changes. `OpenWrite` throws `NotImplementedException`.
- Writes, deletes and expiry of one key take turns within one process. Several servers can share a
  folder over SMB, but then two writes to one key, or a write and the expiry sweep, can still race. One
  server with a local disk is the case it's built for.
- Back up the folder with the database: nothing else holds the files.

### Local Filesystem (Testing / Local Development Only)

> ⚠️ **Do not use this provider in production.** It is designed exclusively for unit and integration tests and local development workflows. For production on a disk, use the [Filesystem](#filesystem) provider.

Files are stored on the local filesystem. The storage root is chosen using .NET's `Path.GetTempPath()` — so the correct OS temp directory is used automatically (`/tmp` on Linux/macOS, `%TEMP%` on Windows). The final path is `{GetTempPath()}/SW.CloudFiles.LocalTests/{BucketName}`.

**File cleanup** is the caller's responsibility. On Linux and macOS the OS typically clears temp files on reboot, but on Windows temp files persist indefinitely. Always call `Cleanup()` in test teardown:

```csharp
// Startup / DI registration (e.g. in TestStartup.cs)
services.AddLocalTestsCloudFiles(o => {
    o.BucketName = "my-test-bucket";
    // StoragePath is optional — you almost never need to set it
});

// MSTest example — inject the concrete type for teardown
[ClassInitialize]
public static void Init(TestContext ctx)
{
    // build _serviceProvider ...
}

[ClassCleanup]
public static void Cleanup()
{
    _serviceProvider.GetRequiredService<CloudFilesService>().Cleanup();
}
```

`GetUrl` and `GetSignedUrl` both return a `file://` URI. `GetSignedUrl` accepts the `expiry` parameter for interface compatibility but it has no effect.

`OpenWrite` throws `NotImplementedException` (same as Oracle and Azure).

**Overriding the storage path** — only needed for special scenarios such as Docker bind-mounts or CI artifact collection:

```csharp
services.AddLocalTestsCloudFiles(o => {
    o.BucketName = "my-test-bucket";
    o.StoragePath = "/mnt/ci-artifacts/cloudfiles"; // absolute path, any OS
});
```

## Interface Reference

```csharp
public interface ICloudFilesService
{
    Task<RemoteBlob> WriteAsync(Stream inputStream, WriteFileSettings settings);
    Task<RemoteBlob> WriteTextAsync(string text, WriteFileSettings settings);
    Task<Stream> OpenReadAsync(string key);
    Task<IEnumerable<CloudFileInfo>> ListAsync(string prefix);
    Task<IReadOnlyDictionary<string, string>> GetMetadataAsync(string key);
    Task<bool> DeleteAsync(string key);
    string GetUrl(string key);
    string GetSignedUrl(string key, TimeSpan expiry);
    WriteWrapper OpenWrite(WriteFileSettings settings);
}
```

## Requirements

- **.NET 10.0** or later
- Appropriate cloud provider account and credentials
- [SimplyWorks.PrimitiveTypes](https://github.com/simplify9/PrimitiveTypes)

## Contributing

Contributions are welcome! Please read our [Contributing Guidelines](.github/CONTRIBUTING.md) and [Code of Conduct](.github/CODE_OF_CONDUCT.md).

## License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.

## About Simplify9

SW.CloudFiles is developed and maintained by [Simplify9](https://github.com/simplify9).
