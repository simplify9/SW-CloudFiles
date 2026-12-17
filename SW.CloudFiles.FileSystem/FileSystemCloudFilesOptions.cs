using System;
using System.IO;
using System.Linq;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.FileSystem;

/// <summary>
/// Settings for the filesystem provider, bound from the <c>CloudFiles</c> configuration section.
/// </summary>
/// <remarks>
/// Only <see cref="RootPath"/> is required. The access keys and <see cref="CloudFilesOptions.ServiceUrl"/>
/// of the base class are not used.
/// </remarks>
public class FileSystemCloudFilesOptions : CloudFilesOptions
{
    /// <summary>
    /// The folder files are stored under: a local disk path (<c>D:\BitweenData</c>, <c>/var/lib/app/files</c>)
    /// or a UNC share (<c>\\server\share\files</c>). It must be absolute: a Windows service starts in
    /// <c>C:\Windows\System32</c>, so a relative path would land there. Created when missing.
    /// </summary>
    public string? RootPath { get; set; }

    /// <summary>
    /// Turns off deleting files by age. By default files under <c>temp1/</c>, <c>temp7/</c>,
    /// <c>temp30/</c> and <c>temp365/</c> are deleted that many days after they were last written,
    /// as the cloud providers' lifecycle rules do.
    /// </summary>
    public bool DisableAutoLifecycle { get; set; }

    /// <summary>How often expired files are looked for and deleted. One hour by default.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// The folder the keys live in: <see cref="RootPath"/>, or <c>{RootPath}/{BucketName}</c> when a
    /// bucket name is set, so several applications can share one root.
    /// </summary>
    public string ResolvedRoot =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(BucketName) ? RootPath! : Path.Combine(RootPath!, BucketName));

    /// <summary>Throws <see cref="InvalidOperationException"/> naming what is wrong with these settings.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RootPath))
            throw new InvalidOperationException(
                $"{ConfigurationSection}:RootPath is not set. Set it to the folder files are stored in, " +
                @"such as D:\BitweenData or \\server\share\files.");

        if (!Path.IsPathFullyQualified(RootPath))
            throw new InvalidOperationException(
                $"{ConfigurationSection}:RootPath '{RootPath}' is relative. Give a full path: a Windows service " +
                @"starts in C:\Windows\System32, so a relative path would store files there.");

        if (!string.IsNullOrWhiteSpace(BucketName) &&
            (BucketName.Trim('.').Length == 0 ||
             !BucketName.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            throw new InvalidOperationException(
                $"{ConfigurationSection}:BucketName '{BucketName}' must be letters, digits, '.', '_' and '-' only; " +
                "it is used as a folder name.");

        // The sweep's PeriodicTimer takes 1 ms to about 49.7 days; outside that it throws after startup
        // and stops the application. An interval read as days ("60" is 60 days, not 60 minutes) is the
        // likely mistake, so the message says how to write one.
        if (SweepInterval < TimeSpan.FromMinutes(1) || SweepInterval > TimeSpan.FromDays(7))
            throw new InvalidOperationException(
                $"{ConfigurationSection}:SweepInterval '{SweepInterval}' must be between one minute and seven days. " +
                "Write it as hh:mm:ss, such as 01:00:00 for an hour: a bare number is read as days.");
    }
}
