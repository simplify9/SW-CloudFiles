using System;
using System.Collections.Generic;

namespace SW.CloudFiles.FileSystem;

/// <summary>
/// What is kept beside an object's content, in its <c>~meta.json</c> file.
/// </summary>
/// <remarks>
/// <see cref="Length"/> and <see cref="LastWriteTicks"/> are the content file's own, read before it was
/// renamed into place (a rename keeps them). A reader that finds different values on the content file
/// has caught a write between its two renames, and waits for it to finish.
/// </remarks>
internal sealed class ObjectInfo
{
    public string? ContentType { get; set; }

    /// <summary>The MD5 of the content, lowercase hex: what an S3 ETag is for a single-part upload.</summary>
    public string? Hash { get; set; }

    public long Length { get; set; }

    public long LastWriteTicks { get; set; }

    public Dictionary<string, string?> Metadata { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Describes(System.IO.FileInfo content) =>
        content.Length == Length && content.LastWriteTimeUtc.Ticks == LastWriteTicks;
}
