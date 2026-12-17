using System;
using System.Linq;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.FileSystem;

/// <summary>The deletion rules the filesystem provider applies itself: the cloud providers' temp-prefix rules.</summary>
internal static class FileSystemLifecycleRules
{
    internal static readonly (string Id, string Prefix, int Days)[] Temp =
    [
        ("temp1", "temp1/", 1),
        ("temp7", "temp7/", 7),
        ("temp30", "temp30/", 30),
        ("temp365", "temp365/", 365)
    ];

    public static CloudFilesLifecycle For(FileSystemCloudFilesOptions options) => new()
    {
        Provider = "FileSystem",
        Bucket = string.IsNullOrWhiteSpace(options.BucketName) ? options.ResolvedRoot : options.BucketName,
        Rules = options.DisableAutoLifecycle
            ? Array.Empty<CloudFilesLifecycleRule>()
            : Temp.Select(r => new CloudFilesLifecycleRule { Id = r.Id, Prefix = r.Prefix, Days = r.Days, Enabled = true })
                .ToArray()
    };
}
