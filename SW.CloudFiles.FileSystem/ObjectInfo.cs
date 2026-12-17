using System;
using System.Collections.Generic;

namespace SW.CloudFiles.FileSystem;

/// <summary>
/// An object's entry: the small file named after its key (<c>input~</c>) that says which content file
/// holds it and what it is.
/// </summary>
/// <remarks>
/// Replacing this one file is how a write takes effect, so the content and everything said about it
/// change together. The content file it names is written in full before, and never changed after.
/// </remarks>
internal sealed class ObjectInfo
{
    /// <summary>Names the content file: <c>{segment}~{Version}</c>. 32 lowercase hex digits.</summary>
    public string Version { get; set; } = string.Empty;

    public string? ContentType { get; set; }

    /// <summary>The MD5 of the content, lowercase hex: what an S3 ETag is for a single-part upload.</summary>
    public string? Hash { get; set; }

    public long Length { get; set; }

    public Dictionary<string, string?> Metadata { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
