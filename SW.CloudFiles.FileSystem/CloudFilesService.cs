using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.FileSystem;

/// <summary>
/// <see cref="ICloudFilesService"/> on a folder: a local disk or a network share. For one server, or a
/// few sharing a folder, where running an object store would be more than the job needs.
/// </summary>
/// <remarks>
/// <para>
/// Keys behave as in an object store: <c>a/b</c> and <c>a/b/c</c> can both exist, and any character
/// is allowed. An object is two files in the folder its key names: the content (<c>input~</c>) and a
/// small JSON file beside it (<c>input~meta.json</c>) holding its content type, MD5 hash and metadata.
/// See <see cref="KeyNames"/> for how keys become names.
/// </para>
/// <para>
/// A write goes to a temporary file in the same folder, is flushed to disk, and is renamed into place,
/// so a reader sees the old object or the new one, never part of one. Readers share delete access, so
/// a file being read can still be replaced or deleted. Files under <c>temp1/</c>, <c>temp7/</c>,
/// <c>temp30/</c> and <c>temp365/</c> are deleted by <see cref="DeleteExpiredAsync"/> once they are
/// that many days old.
/// </para>
/// <para>
/// Keys are case-sensitive in object stores but Windows and macOS folders are not: <c>Docs/a</c> and
/// <c>docs/a</c> are the same object here.
/// </para>
/// </remarks>
public class CloudFilesService : ICloudFilesService, ICloudFilesLifecycle
{
    private const int BufferSize = 81920;

    /// <summary>How old a leftover of an interrupted write must be before it is removed.</summary>
    internal static readonly TimeSpan LeftoverAge = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly EnumerationOptions Entries = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        // Not the default Hidden | System: .NET counts a name starting with '.' as hidden on Linux and
        // macOS, which would hide keys such as ".access-check". Links are skipped so a loop can't trap a walk.
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private readonly string _root;
    private readonly string _rootUrl;
    private readonly CloudFilesLifecycle _lifecycle;

    /// <summary>Checks the settings and creates the root folder when it is missing.</summary>
    /// <exception cref="InvalidOperationException">The settings are incomplete or wrong.</exception>
    public CloudFilesService(FileSystemCloudFilesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _root = Path.TrimEndingDirectorySeparator(options.ResolvedRoot);
        Directory.CreateDirectory(_root);
        _rootUrl = new Uri(_root + Path.DirectorySeparatorChar).AbsoluteUri;
        _lifecycle = FileSystemLifecycleRules.For(options);
    }

    /// <summary>The folder every key is stored under.</summary>
    public string Root => _root;

    /// <summary>
    /// Where the content of <paramref name="key"/> is, or would be, stored: for an operator looking for
    /// a file, or a tool reading it straight off the disk. Read it while it may be replaced only with
    /// <see cref="FileShare.Delete"/> shared, or the write waits for the reader.
    /// </summary>
    public string GetLocalPath(string key)
    {
        var (folder, name) = Locate(key);
        return Path.Combine(folder, name + KeyNames.ContentSuffix);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The stream is read to its end and left open. <see cref="WriteFileSettings.Public"/> is ignored:
    /// files are as readable as the folder lets them be.
    /// </remarks>
    public Task<RemoteBlob> WriteAsync(Stream inputStream, WriteFileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(inputStream);
        ArgumentNullException.ThrowIfNull(settings);
        return WriteCoreAsync(settings, settings.ContentType ?? "application/octet-stream", inputStream);
    }

    /// <inheritdoc/>
    /// <remarks>Written as UTF-8 without a byte order mark.</remarks>
    public async Task<RemoteBlob> WriteTextAsync(string text, WriteFileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var content = new MemoryStream(Utf8.GetBytes(text ?? string.Empty), writable: false);
        return await WriteCoreAsync(settings, settings.ContentType ?? "text/plain", content);
    }

    /// <inheritdoc/>
    /// <exception cref="FileNotFoundException">Nothing is stored under <paramref name="key"/>.</exception>
    public async Task<Stream> OpenReadAsync(string key)
    {
        var path = GetLocalPath(key);
        try
        {
            return await FileRetry.RunAsync<Stream>(() => new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw NotFound(key, ex);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Sorted by key. <see cref="CloudFileInfo.Signature"/> changes whenever the object is written again.
    /// Files and folders this provider didn't write are left out.
    /// </remarks>
    public Task<IEnumerable<CloudFileInfo>> ListAsync(string prefix)
    {
        prefix ??= string.Empty;
        return Task.Run<IEnumerable<CloudFileInfo>>(() =>
        {
            // Start in the deepest folder the prefix names in full; the rest of it is matched by name.
            var slash = prefix.LastIndexOf('/');
            var folder = _root;
            var folderKey = string.Empty;
            if (slash >= 0)
            {
                try
                {
                    foreach (var segment in prefix[..slash].Split('/'))
                        folder = Path.Combine(folder, KeyNames.Encode(segment));
                }
                catch (ArgumentException)
                {
                    return []; // no key can have a segment that can't be stored
                }

                folderKey = prefix[..(slash + 1)];
            }

            var found = Objects(folder, folderKey,
                    key => key.StartsWith(prefix, StringComparison.Ordinal) || prefix.StartsWith(key, StringComparison.Ordinal))
                .Where(o => o.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(o => new CloudFileInfo { Key = o.Key, Size = o.File.Length, Signature = Signature(o.File) })
                .ToList();
            found.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return found;
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The user metadata written with the object, plus <c>Hash</c> (the content's MD5, as an S3 ETag),
    /// <c>ContentType</c> and <c>ContentLength</c>, which win over user metadata of the same name, as on S3.
    /// </remarks>
    /// <exception cref="FileNotFoundException">Nothing is stored under <paramref name="key"/>.</exception>
    public async Task<IReadOnlyDictionary<string, string>> GetMetadataAsync(string key)
    {
        var (folder, name) = Locate(key);
        var contentPath = Path.Combine(folder, name + KeyNames.ContentSuffix);
        var infoPath = Path.Combine(folder, name + KeyNames.MetadataSuffix);

        for (var attempt = 1; ; attempt++)
        {
            var content = new FileInfo(contentPath);
            if (!content.Exists) throw NotFound(key, null);

            var info = await ReadInfoAsync(infoPath);
            if (info != null && info.Describes(content)) return Describe(info, content.Length);

            // A write is between its two renames: its metadata file is in place, its content not yet.
            if (attempt < 10)
            {
                await Task.Delay(20);
                continue;
            }

            // Still no match: a write stopped between the renames, or the file was put there by hand.
            // The hash is worked out from what is actually there.
            return Describe(new ObjectInfo
            {
                ContentType = info?.ContentType ?? "application/octet-stream",
                Hash = await HashOfAsync(contentPath),
                Metadata = info?.Metadata ?? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            }, content.Length);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Returns <c>true</c> whether or not the key existed, as the S3 provider does.</remarks>
    public async Task<bool> DeleteAsync(string key)
    {
        var (folder, name) = Locate(key);
        // Content first: once it is gone the object is gone, whatever happens to its metadata file.
        await DeleteFileAsync(Path.Combine(folder, name + KeyNames.ContentSuffix));
        await DeleteFileAsync(Path.Combine(folder, name + KeyNames.MetadataSuffix));
        return true;
    }

    /// <summary>
    /// A <c>file:</c> URL ending in the key, URL-escaped: <c>file:///D:/BitweenData/temp30/docs/1/input</c>.
    /// </summary>
    /// <remarks>
    /// An address in the same shape the object stores give, for callers that read the key back off its
    /// end. It doesn't open the file: the file's name on disk ends in <c>~</c>. Use
    /// <see cref="GetLocalPath"/> for that.
    /// </remarks>
    public string GetUrl(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return _rootUrl + string.Join('/', key.Split('/').Select(Uri.EscapeDataString));
    }

    /// <summary>The same as <see cref="GetUrl"/>: nothing here can check a signature.</summary>
    public string GetSignedUrl(string key, TimeSpan expiry) => GetUrl(key);

    /// <summary>Not supported: streamed uploads are S3 only. Use <see cref="WriteAsync"/>.</summary>
    /// <exception cref="NotImplementedException">Always.</exception>
    public WriteWrapper OpenWrite(WriteFileSettings settings) =>
        throw new NotImplementedException("OpenWrite is not supported by the filesystem provider; use WriteAsync.");

    /// <summary>
    /// The temp-prefix rules <see cref="DeleteExpiredAsync"/> applies, or none when
    /// <see cref="FileSystemCloudFilesOptions.DisableAutoLifecycle"/> is set.
    /// </summary>
    public Task<CloudFilesLifecycle> GetLifecycleAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_lifecycle);

    /// <summary>
    /// Deletes every object a rule from <see cref="GetLifecycleAsync"/> says has expired, counting from
    /// when it was last written. Also removes what interrupted writes left behind and folders left empty,
    /// once they are an hour old. Run every <see cref="FileSystemCloudFilesOptions.SweepInterval"/> by the
    /// service <c>AddFileSystemCloudFiles</c> registers.
    /// </summary>
    /// <returns>How many expired objects were deleted.</returns>
    public Task<int> DeleteExpiredAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Sweep(DateTime.UtcNow, cancellationToken), cancellationToken);

    internal int Sweep(DateTime now, CancellationToken cancellationToken)
    {
        var expired = 0;
        Visit(new DirectoryInfo(_root), string.Empty, isRoot: true);
        return expired;

        void Visit(DirectoryInfo folder, string folderKey, bool isRoot)
        {
            List<FileSystemInfo> entries;
            try
            {
                entries = folder.EnumerateFileSystemInfos("*", Entries).ToList();
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = entry.Name;
                var marker = name.IndexOf('~');

                if (entry is DirectoryInfo sub)
                {
                    if (KeyNames.Decode(name) is { } segment) Visit(sub, folderKey + segment + "/", isRoot: false);
                    continue;
                }

                // Only files this provider writes: a name it encoded, then one of its suffixes.
                if (marker < 0 || KeyNames.Decode(name[..marker]) is not { } baseName) continue;
                var age = now - entry.LastWriteTimeUtc;
                var suffix = name[marker..];

                if (suffix == KeyNames.ContentSuffix)
                {
                    var rule = _lifecycle.RuleFor(folderKey + baseName);
                    if (rule == null || age < TimeSpan.FromDays(rule.Days)) continue;
                    if (!TryDelete(entry.FullName)) continue;
                    TryDelete(Path.Combine(folder.FullName, name[..marker] + KeyNames.MetadataSuffix));
                    expired++;
                }
                else if (age >= LeftoverAge &&
                         (suffix.EndsWith(KeyNames.TempSuffix, StringComparison.Ordinal) ||
                          (suffix == KeyNames.MetadataSuffix &&
                           !File.Exists(Path.Combine(folder.FullName, name[..marker] + KeyNames.ContentSuffix)))))
                {
                    TryDelete(entry.FullName);
                }
            }

            // A folder's write time moves when something in it is removed, so one emptied by this sweep
            // goes in the next, an hour on: never under a write that has just created it.
            if (isRoot) return;
            folder.Refresh();
            if (now - folder.LastWriteTimeUtc < LeftoverAge) return;
            try
            {
                if (!folder.EnumerateFileSystemInfos("*", Entries).Any()) folder.Delete(recursive: false);
            }
            catch (IOException)
            {
                // Something was written into it after all.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task<RemoteBlob> WriteCoreAsync(WriteFileSettings settings, string contentType, Stream source)
    {
        var (folder, name) = Locate(settings.Key);
        var contentPath = Path.Combine(folder, name + KeyNames.ContentSuffix);
        var infoPath = Path.Combine(folder, name + KeyNames.MetadataSuffix);
        var tempContent = TempPath(folder, name);
        var tempInfo = TempPath(folder, name);

        try
        {
            string hash;
            await using (var file = await OpenNewAsync(tempContent))
            {
                using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    int read;
                    while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize))) > 0)
                    {
                        md5.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read));
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                await file.FlushAsync();
                file.Flush(flushToDisk: true);
                hash = Convert.ToHexStringLower(md5.GetHashAndReset());
            }

            // Read once the file is closed; the renames below keep both values.
            var written = new FileInfo(tempContent);
            var info = new ObjectInfo
            {
                ContentType = contentType,
                Hash = hash,
                Length = written.Length,
                LastWriteTicks = written.LastWriteTimeUtc.Ticks,
                Metadata = settings.Metadata == null
                    ? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string?>(settings.Metadata!, StringComparer.OrdinalIgnoreCase)
            };

            await using (var file = await OpenNewAsync(tempInfo))
            {
                await JsonSerializer.SerializeAsync(file, info, Json);
                await file.FlushAsync();
                file.Flush(flushToDisk: true);
            }

            // Metadata first, so that when the new content appears its metadata is already there. A
            // reader between the two finds them disagreeing and waits (GetMetadataAsync).
            await FileRetry.RunAsync(() => File.Move(tempInfo, infoPath, overwrite: true));
            await FileRetry.RunAsync(() => File.Move(tempContent, contentPath, overwrite: true));

            return new RemoteBlob
            {
                Location = GetUrl(settings.Key),
                Name = settings.Key,
                MimeType = contentType,
                Size = (int)Math.Min(info.Length, int.MaxValue)
            };
        }
        finally
        {
            TryDelete(tempContent);
            TryDelete(tempInfo);
        }
    }

    /// <summary>The folder a key's files are in, and the escaped name of its last segment.</summary>
    private (string Folder, string Name) Locate(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var segments = key.Split('/');
        var folder = _root;
        for (var i = 0; i < segments.Length - 1; i++)
            folder = Path.Combine(folder, KeyNames.Encode(segments[i]));
        return (folder, KeyNames.Encode(segments[^1]));
    }

    /// <summary>
    /// Every object under <paramref name="folder"/>, whose key starts <paramref name="folderKey"/>, going
    /// into the sub-folders <paramref name="enter"/> accepts (given the folder's key, ending in '/').
    /// </summary>
    private static IEnumerable<(string Key, FileInfo File)> Objects(string folder, string folderKey, Func<string, bool> enter)
    {
        var pending = new Stack<(DirectoryInfo Folder, string Key)>();
        pending.Push((new DirectoryInfo(folder), folderKey));
        while (pending.Count > 0)
        {
            var (current, key) = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = current.EnumerateFileSystemInfos("*", Entries).ToList();
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo sub)
                {
                    if (KeyNames.Decode(sub.Name) is { } segment && enter(key + segment + "/"))
                        pending.Push((sub, key + segment + "/"));
                }
                else if (entry.Name.EndsWith(KeyNames.ContentSuffix, StringComparison.Ordinal) &&
                         KeyNames.Decode(entry.Name[..^KeyNames.ContentSuffix.Length]) is { } segment)
                {
                    yield return (key + segment, (FileInfo)entry);
                }
            }
        }
    }

    private static string Signature(FileInfo file) => $"{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}";

    private static IReadOnlyDictionary<string, string> Describe(ObjectInfo info, long length)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in info.Metadata) result[name] = value!;
        result["Hash"] = info.Hash!;
        result["ContentType"] = info.ContentType ?? "application/octet-stream";
        result["ContentLength"] = length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return result;
    }

    private static async Task<ObjectInfo?> ReadInfoAsync(string path)
    {
        try
        {
            await using var file = await FileRetry.RunAsync(() => new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous));
            return await JsonSerializer.DeserializeAsync<ObjectInfo>(file, Json);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    private static async Task<string> HashOfAsync(string path)
    {
        await using var file = await FileRetry.RunAsync(() => new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan));
        return Convert.ToHexStringLower(await MD5.HashDataAsync(file));
    }

    private static string TempPath(string folder, string name) =>
        Path.Combine(folder, $"{name}~{Guid.NewGuid():N}{KeyNames.TempSuffix}");

    /// <summary>
    /// Creates a file to write, and its folder. The sweep may remove a folder it found empty between the
    /// two, so a missing folder is created again.
    /// </summary>
    private static async Task<FileStream> OpenNewAsync(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                return await FileRetry.RunAsync(() => new FileStream(path, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, BufferSize, FileOptions.Asynchronous));
            }
            catch (DirectoryNotFoundException) when (attempt < 3)
            {
            }
        }
    }

    private static Task DeleteFileAsync(string path) => FileRetry.RunAsync(() =>
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was ever stored in that folder.
        }
    });

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static FileNotFoundException NotFound(string key, Exception? inner) =>
        new($"Nothing is stored under the key '{key}'.", key, inner);
}
