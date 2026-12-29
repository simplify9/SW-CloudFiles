using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Identity;
using Azure.ResourceManager.Storage;
using Azure.ResourceManager.Storage.Models;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.AS;

/// <summary>Azure Blob Storage implementation of <see cref="ICloudFilesService"/> and <see cref="ICloudFilesLifecycle"/>.</summary>
public class CloudFilesService(AzureCloudFilesOptions cloudFilesOptions, BlobContainerClient blobContainerClient)
    : IDisposable, ICloudFilesService, ICloudFilesLifecycle
{
    private readonly AzureCloudFilesOptions cloudFilesOptions = cloudFilesOptions;
    private readonly BlobContainerClient blobContainerClient = blobContainerClient;
    private readonly Lazy<StorageAccountManagementPolicyResource> managementPolicy =
        new(cloudFilesOptions.ManagementPolicy);

    /// <summary>
    /// The blob <paramref name="key"/> names, which is always one in this service's container.
    /// </summary>
    /// <remarks>
    /// The key is checked before this is called. This asks the client that will make the request
    /// where it points, and refuses anything but this container: whatever a key turns into on its
    /// way to an address, a read, a delete or a signed URL never reaches a neighbouring container.
    /// </remarks>
    BlobClient Blob(string key) => InContainer(blobContainerClient, blobContainerClient.GetBlobClient(CloudFileKeys.Checked(key)));

    internal static BlobClient InContainer(BlobContainerClient container, BlobClient blob)
    {
        var root = container.Uri.AbsolutePath.TrimEnd('/') + "/";
        if (!string.Equals(blob.BlobContainerName, container.Name, StringComparison.Ordinal) ||
            !string.Equals(blob.Uri.Host, container.Uri.Host, StringComparison.OrdinalIgnoreCase) ||
            !blob.Uri.AbsolutePath.StartsWith(root, StringComparison.Ordinal))
            throw new ArgumentException("The key does not name a blob in this container.", "key");
        return blob;
    }

    /// <inheritdoc/>
    public async Task<RemoteBlob> WriteAsync(Stream inputStream, WriteFileSettings settings)
    {
        CloudFileKeys.Checked(settings?.Key, nameof(settings));
        var blobClient = Blob(settings.Key);

        await blobClient.UploadAsync(inputStream, new BlobUploadOptions
        {
            Metadata = settings.Metadata ?? new Dictionary<string, string>(),
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = settings.ContentType ??
                              "application/octet-stream"
            }
        });

        return new RemoteBlob
        {
            Location = $"{blobContainerClient.Uri}/{settings.Key}",
            Name = settings.Key,
            MimeType = settings.ContentType,
            Size = (int)inputStream.Length
        };
    }

    /// <inheritdoc/>
    public async Task<RemoteBlob> WriteTextAsync(string text, WriteFileSettings settings)
    {
        CloudFileKeys.Checked(settings?.Key, nameof(settings));
        var blobClient = Blob(settings.Key);


        var content = Encoding.UTF8.GetBytes(text);
        await using var ms = new MemoryStream(content);
        var contentType = settings.ContentType ?? "text/plain";
        await blobClient.UploadAsync(ms, new BlobHttpHeaders
        {
            ContentType = contentType
        }, settings.Metadata);

        return new RemoteBlob
        {
            Location = $"{blobContainerClient.Uri}/{settings.Key}",
            Name = settings.Key,
            MimeType = contentType
        };
    }

    /// <inheritdoc/>
    public string GetSignedUrl(string key, TimeSpan expiry)
    {
        CloudFileKeys.Checked(key);
        var expiresOn = DateTimeOffset.UtcNow.Add(expiry);

        if (cloudFilesOptions.Managed)
        {
            var credential = cloudFilesOptions.ManagedIdentityClientId is not null
                ? new DefaultAzureCredential(new DefaultAzureCredentialOptions
                {
                    ManagedIdentityClientId = cloudFilesOptions.ManagedIdentityClientId
                })
                : new DefaultAzureCredential();

            var serviceClient = new BlobServiceClient(new Uri(cloudFilesOptions.ServiceUrl), credential);
            var delegationKey = serviceClient.GetUserDelegationKey(DateTimeOffset.UtcNow, expiresOn);

            var sasBuilder = new BlobSasBuilder(BlobSasPermissions.Read, expiresOn)
            {
                BlobContainerName = cloudFilesOptions.BucketName,
                BlobName = key,
            };

            return new BlobUriBuilder(Blob(key).Uri)
            {
                Sas = sasBuilder.ToSasQueryParameters(delegationKey.Value, serviceClient.AccountName)
            }.ToString();
        }
        else
        {
            var blobClient = Blob(key);
            return blobClient.GenerateSasUri(BlobSasPermissions.Read, expiresOn).ToString();
        }
    }

    /// <inheritdoc/>
    public string GetUrl(string key)
    {
        CloudFileKeys.Checked(key);
        var baseUrl = !string.IsNullOrEmpty(cloudFilesOptions.PublicServiceUrl)
            ? $"{cloudFilesOptions.PublicServiceUrl.TrimEnd('/')}/{cloudFilesOptions.BucketName}"
            : blobContainerClient.Uri.ToString().TrimEnd('/');
        return $"{baseUrl}/{key}";
    }

    /// <inheritdoc/>
    public WriteWrapper OpenWrite(WriteFileSettings settings)
    {
        CloudFileKeys.Checked(settings?.Key, nameof(settings));
        throw new NotImplementedException();
    }

    /// <inheritdoc/>
    public async Task<Stream> OpenReadAsync(string key)
    {
        CloudFileKeys.Checked(key);
        var blob = Blob(key);

        var result = await blob.DownloadAsync();

        return result.Value.Content;
    }

    /// <inheritdoc/>
    public async Task<IEnumerable<CloudFileInfo>> ListAsync(string prefix)
    {
        CloudFileKeys.CheckedPrefix(prefix);
        var blobHierarchyItems =
            blobContainerClient.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None, null, $"{prefix}");

        var files = new List<CloudFileInfo>();

        await foreach (var blobHierarchyItem in blobHierarchyItems)
        {
            if (!blobHierarchyItem.IsPrefix)
                files.Add(new CloudFileInfo
                {
                    Key = blobHierarchyItem.Blob.Name,
                    Signature = blobHierarchyItem.Blob.Properties.ETag?.ToString(),
                    Size = blobHierarchyItem.Blob.Properties.ContentLength ?? 0
                });
        }

        return files;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> GetMetadataAsync(string key)
    {
        CloudFileKeys.Checked(key);
        var blob = Blob(key);
        var properties = await blob.GetPropertiesAsync();
        var data = new Dictionary<string, string>(properties.Value.Metadata);

        if (!data.TryGetValue("ContentType", out var _))
        {
            data.Add("ContentType", properties.Value.ContentType);
        }

        if (!data.TryGetValue("Hash", out var _))
        {
            data.Add("Hash", properties.Value.ETag.ToString().Replace("\"", ""));
        }

        if (!data.TryGetValue("ContentLength", out var _))
        {
            data.Add("ContentLength", properties.Value.ContentLength.ToString());
        }


        return data;
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(string key)
    {
        CloudFileKeys.Checked(key);
        var blob = Blob(key);
        await blob.DeleteAsync(DeleteSnapshotsOption.IncludeSnapshots);
        return true;
    }

    /// <inheritdoc/>
    public async Task<CloudFilesLifecycle> GetLifecycleAsync(CancellationToken cancellationToken = default)
    {
        var lifecycle = new CloudFilesLifecycle { Provider = "Azure", Bucket = cloudFilesOptions.BucketName };
        if (!cloudFilesOptions.CanManage())
        {
            lifecycle.Unavailable =
                "Azure deletes blobs through the storage account's lifecycle management policy, which can only be " +
                "read or created once CloudFiles:SubscriptionId and CloudFiles:ResourceGroupName are set, with a " +
                "role allowed to manage it (such as Storage Account Contributor). Until then the temp rules aren't added, " +
                "and a policy set up by hand can't be read.";
            return lifecycle;
        }

        IEnumerable<ManagementPolicyRule> rules;
        try
        {
            rules = (await managementPolicy.Value.GetAsync(cancellationToken)).Value.Data.Rules;
        }
        catch (RequestFailedException ex) when (ex.Status == 404 && ex.ErrorCode == "ManagementPolicyNotFound")
        {
            // An account that never had a policy has no rules. Any other 404 — a wrong account or
            // resource group — is a real error and is left to surface.
            rules = new List<ManagementPolicyRule>();
        }

        lifecycle.Rules = AzureLifecycleRules.ToDeletionRules(rules, cloudFilesOptions.BucketName);
        return lifecycle;
    }

    /// <inheritdoc/>
    public void Dispose()
    {

    }
}