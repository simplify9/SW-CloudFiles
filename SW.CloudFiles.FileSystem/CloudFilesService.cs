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
/// is allowed. An object is two files in the folder its key names: its entry (<c>input~</c>), a small JSON
/// file with its content type, MD5 hash, length and metadata, and its content (<c>input~{version}</c>),
/// which the entry names. See <see cref="KeyNames"/> for how keys become names.
/// </para>
/// <para>
/// A write puts its content in a new file of its own, then replaces the entry: that one rename is the
/// moment the write takes effect, so readers see the whole old object or the whole new one, content and
/// metadata together. No file anyone may be reading is ever replaced, so a write never waits for a
/// reader, on Windows either. The replaced content is deleted; a reader that has it open keeps reading it.
/// </para>
/// <para>
/// Files under <c>temp1/</c>, <c>temp7/</c>, <c>temp30/</c> and <c>temp365/</c> are deleted by
/// <see cref="DeleteExpiredAsync"/> once they are that many days old.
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
        // Nothing skipped by attribute. Not Hidden: .NET counts a name starting with '.' as hidden on
        // Linux and macOS, which would hide keys such as ".access-check". Not ReparsePoint: Windows
        // Server's Data Deduplication and Azure File Sync mark ordinary files that way. Linked folders
        // are skipped by their link target instead (see IsLink).
        AttributesToSkip = FileAttributes.None
    };

    private readonly string _root;
    private readonly string _rootUrl;
    private readonly CloudFilesLifecycle _lifecycle;

    /// <summary>
    /// Writes, deletes and expiry of one key take turns, so the sweep can check a file's age and delete
    /// it with no write landing in between. Striped: two keys may share a lock, which only costs a wait.
    /// </summary>
    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>Checks the settings and creates the root folder when it is missing.</summary>
    /// <exception cref="InvalidOperationException">The settings are incomplete or wrong.</exception>
    public CloudFilesService(FileSystemCloudFilesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _root = Path.TrimEndingDirectorySeparator(options.ResolvedRoot);
        Directory.CreateDirectory(_root);
        _rootUrl = new Uri(Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar).AbsoluteUri;
        _lifecycle = FileSystemLifecycleRules.For(options);
    }

    /// <summary>The folder every key is stored under.</summary>
    public string Root => _root;

    /// <summary>
    /// Where the content of <paramref name="key"/> is stored right now: for an operator looking for a
    /// file, or a tool reading it straight off the disk. The next write to the key stores its content in
    /// another file and deletes this one.
    /// </summary>
    /// <exception cref="FileNotFoundException">Nothing is stored under <paramref name="key"/>.</exception>
    public async Task<string> GetContentPathAsync(string key)
    {
        var (folder, name) = Locate(key);
        var info = await ReadEntryAsync(EntryPath(folder, name)) ?? throw NotFound(key, null);
        return ContentPath(folder, name, info.Version);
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
        var (folder, name) = Locate(key);
        for (var attempt = 1; ; attempt++)
        {
            var info = await ReadEntryAsync(EntryPath(folder, name)) ?? throw NotFound(key, null);
            try
            {
                return await FileRetry.RunAsync<Stream>(() => new FileStream(ContentPath(folder, name, info.Version),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A write replaced the object between reading its entry and opening its content, and
                // deleted the content: read the entry again. Three times running means it is gone.
                if (attempt == 3) throw NotFound(key, ex);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Sorted by key. <see cref="CloudFileInfo.Signature"/> is the object's version, which every write
    /// changes. Files and folders this provider didn't write are left out.
    /// </remarks>
    public Task<IEnumerable<CloudFileInfo>> ListAsync(string prefix)
    {
        prefix ??= string.Empty;
        return Task.Run<IEnumerable<CloudFileInfo>>(async () =>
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

            var found = new List<CloudFileInfo>();
            foreach (var (key, entry) in Objects(folder, folderKey,
                         k => k.StartsWith(prefix, StringComparison.Ordinal) || prefix.StartsWith(k, StringComparison.Ordinal)))
            {
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                ObjectInfo? info;
                try
                {
                    info = await ReadEntryAsync(entry);
                }
                catch (InvalidDataException)
                {
                    continue; // damaged: reading it says so, but one bad file mustn't stop every listing
                }

                // Deleted since the folder was read: not there any more.
                if (info == null) continue;
                found.Add(new CloudFileInfo { Key = key, Size = info.Length, Signature = info.Version });
            }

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
        var info = await ReadEntryAsync(EntryPath(folder, name)) ?? throw NotFound(key, null);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (field, value) in info.Metadata) result[field] = value!;
        result["Hash"] = info.Hash!;
        result["ContentType"] = info.ContentType ?? "application/octet-stream";
        result["ContentLength"] = info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return result;
    }

    /// <inheritdoc/>
    /// <remarks>Returns <c>true</c> whether or not the key existed, as the S3 provider does.</remarks>
    public async Task<bool> DeleteAsync(string key)
    {
        var (folder, name) = Locate(key);
        var entryPath = EntryPath(folder, name);
        var turn = LockFor(entryPath);
        await turn.WaitAsync();
        try
        {
            var info = await ReadEntryAsync(entryPath);
            // The entry first: once it is gone, so is the object.
            await FileRetry.RunAsync(() => DeleteIfThere(entryPath));
            // A reader may have the content open; it keeps reading. A file that won't go now is
            // removed by the sweep, as content no entry names.
            if (info != null) TryDelete(ContentPath(folder, name, info.Version));
        }
        finally
        {
            turn.Release();
        }

        return true;
    }

    /// <summary>
    /// A <c>file:</c> URL ending in the key, URL-escaped: <c>file:///D:/BitweenData/temp30/docs/1/input</c>.
    /// </summary>
    /// <remarks>
    /// An address in the same shape the object stores give, for callers that read the key back off its
    /// end. It doesn't open the file, whose name on disk carries a version. Use
    /// <see cref="GetContentPathAsync"/> for that.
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
    /// when it was last written. Also removes, once they are an hour old, what interrupted writes left
    /// behind, content no entry names any more, and empty folders. Run every
    /// <see cref="FileSystemCloudFilesOptions.SweepInterval"/> by the service <c>AddFileSystemCloudFiles</c> registers.
    /// </summary>
    /// <remarks>
    /// Each object's age is checked again, with writes to it held off, just before it is deleted, so an
    /// object written while the sweep runs is kept. That holds within one process; servers sharing a
    /// folder can still race in the instant between the check and the delete.
    /// </remarks>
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

            // Only files this provider writes, grouped by the name they belong to: an entry, its
            // content files, and files being written.
            var objects = new Dictionary<string, (FileInfo? Entry, List<(string Version, FileInfo File)> Contents)>(StringComparer.Ordinal);
            foreach (var item in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is DirectoryInfo sub)
                {
                    if (!IsLink(sub) && KeyNames.Decode(sub.Name) is { } segment)
                        Visit(sub, folderKey + segment + "/", isRoot: false);
                    continue;
                }

                var file = (FileInfo)item;
                var marker = file.Name.IndexOf('~');
                if (marker < 0) continue;
                var name = file.Name[..marker];
                if (KeyNames.Decode(name) is null) continue;
                var suffix = file.Name.AsSpan(marker + 1);

                if (suffix.EndsWith(KeyNames.TempSuffix) && KeyNames.IsVersion(suffix[..^KeyNames.TempSuffix.Length]))
                {
                    if (now - file.LastWriteTimeUtc >= LeftoverAge) TryDelete(file.FullName);
                    continue;
                }

                if (suffix.Length != 0 && !KeyNames.IsVersion(suffix)) continue;
                objects.TryGetValue(name, out var found);
                found.Contents ??= [];
                if (suffix.Length == 0) found.Entry = file;
                else found.Contents.Add((suffix.ToString(), file));
                objects[name] = found;
            }

            foreach (var (name, (entry, contents)) in objects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rule = entry == null ? null : _lifecycle.RuleFor(folderKey + KeyNames.Decode(name));
                if (rule != null && now - entry!.LastWriteTimeUtc >= TimeSpan.FromDays(rule.Days) &&
                    Expire(folder.FullName, name, TimeSpan.FromDays(rule.Days), now))
                {
                    expired++;
                    continue;
                }

                RemoveUnnamedContent(folder.FullName, name, entry != null, contents, now);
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something was written into it after all.
            }
        }
    }

    /// <summary>
    /// Deletes an object if it is still at least <paramref name="age"/> old, checked with writes to it
    /// held off: one written since the folder was read is kept.
    /// </summary>
    internal bool Expire(string folder, string name, TimeSpan age, DateTime now)
    {
        var entryPath = EntryPath(folder, name);
        var turn = LockFor(entryPath);
        turn.Wait();
        try
        {
            var entry = new FileInfo(entryPath);
            if (!entry.Exists || now - entry.LastWriteTimeUtc < age) return false;

            var info = ReadEntryAsync(entryPath).GetAwaiter().GetResult();
            if (!TryDelete(entryPath)) return false;
            if (info != null) TryDelete(ContentPath(folder, name, info.Version));
            return true;
        }
        finally
        {
            turn.Release();
        }
    }

    /// <summary>
    /// Content files an hour old that no entry names: left by a write that stopped before taking effect,
    /// or a replaced version that couldn't be deleted at the time. The entry is read only when there is
    /// something to decide: no entry, or more than one content file.
    /// </summary>
    private static void RemoveUnnamedContent(string folder, string name, bool hasEntry,
        List<(string Version, FileInfo File)> contents, DateTime now)
    {
        var old = contents.Where(c => now - c.File.LastWriteTimeUtc >= LeftoverAge).ToList();
        if (old.Count == 0 || (hasEntry && contents.Count == 1)) return;

        string? current = null;
        if (hasEntry)
        {
            try
            {
                current = ReadEntryAsync(EntryPath(folder, name)).GetAwaiter().GetResult()?.Version;
            }
            catch (InvalidDataException)
            {
                return; // an entry that can't be read: leave its content for someone to look at
            }
        }

        foreach (var (version, file) in old)
            if (version != current) TryDelete(file.FullName);
    }

    private async Task<RemoteBlob> WriteCoreAsync(WriteFileSettings settings, string contentType, Stream source)
    {
        var (folder, name) = Locate(settings.Key);
        var version = KeyNames.NewVersion();
        var contentPath = ContentPath(folder, name, version);
        var entryPath = EntryPath(folder, name);
        var tempEntry = Path.Combine(folder, $"{name}~{KeyNames.NewVersion()}{KeyNames.TempSuffix}");
        var committed = false;

        try
        {
            // The content goes straight into its own file: nothing names it until the entry does.
            string hash;
            long length;
            await using (var file = await OpenNewAsync(contentPath))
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
                length = file.Length;
            }

            var info = new ObjectInfo
            {
                Version = version,
                ContentType = contentType,
                Hash = hash,
                Length = length,
                Metadata = settings.Metadata == null
                    ? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string?>(settings.Metadata!, StringComparer.OrdinalIgnoreCase)
            };

            await using (var file = await OpenNewAsync(tempEntry))
            {
                await JsonSerializer.SerializeAsync(file, info, Json);
                await file.FlushAsync();
                file.Flush(flushToDisk: true);
            }

            var turn = LockFor(entryPath);
            await turn.WaitAsync();
            try
            {
                ObjectInfo? previous;
                try
                {
                    previous = await ReadEntryAsync(entryPath);
                }
                catch (InvalidDataException)
                {
                    previous = null; // replaced below; its content goes with the sweep
                }

                // The moment the write takes effect. The entry is only ever open for the instant it
                // takes to read it, so on Windows this waits a moment at most, never on a reader.
                await FileRetry.RunAsync(() => File.Move(tempEntry, entryPath, overwrite: true));
                committed = true;

                if (previous != null && previous.Version != version)
                    TryDelete(ContentPath(folder, name, previous.Version));
            }
            finally
            {
                turn.Release();
            }

            return new RemoteBlob
            {
                Location = GetUrl(settings.Key),
                Name = settings.Key,
                MimeType = contentType,
                Size = (int)Math.Min(length, int.MaxValue)
            };
        }
        finally
        {
            if (!committed) TryDelete(contentPath);
            TryDelete(tempEntry);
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

    private static string EntryPath(string folder, string name) => Path.Combine(folder, name + KeyNames.EntrySuffix);

    private static string ContentPath(string folder, string name, string version)
    {
        // The version comes from a file on disk: never let it be anything but the hex this provider writes.
        if (!KeyNames.IsVersion(version))
            throw new InvalidDataException($"The entry for '{name}' in {folder} names an invalid content file.");
        return Path.Combine(folder, $"{name}~{version}");
    }

    private SemaphoreSlim LockFor(string entryPath) =>
        _locks[(StringComparer.OrdinalIgnoreCase.GetHashCode(entryPath) & int.MaxValue) % _locks.Length];

    /// <summary>A folder that is a symbolic link, junction or mount point: not walked, so a loop can't trap a walk.</summary>
    private static bool IsLink(DirectoryInfo folder) =>
        folder.Attributes.HasFlag(FileAttributes.ReparsePoint) && folder.LinkTarget != null;

    /// <summary>
    /// Every object entry under <paramref name="folder"/>, whose key starts <paramref name="folderKey"/>,
    /// going into the sub-folders <paramref name="enter"/> accepts (given the folder's key, ending in '/').
    /// </summary>
    private static IEnumerable<(string Key, string Entry)> Objects(string folder, string folderKey, Func<string, bool> enter)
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

            foreach (var item in entries)
            {
                if (item is DirectoryInfo sub)
                {
                    if (!IsLink(sub) && KeyNames.Decode(sub.Name) is { } segment && enter(key + segment + "/"))
                        pending.Push((sub, key + segment + "/"));
                }
                else if (item.Name.EndsWith(KeyNames.EntrySuffix, StringComparison.Ordinal) &&
                         KeyNames.Decode(item.Name[..^KeyNames.EntrySuffix.Length]) is { } segment)
                {
                    yield return (key + segment, item.FullName);
                }
            }
        }
    }

    /// <summary>The entry at <paramref name="path"/>, or <c>null</c> when there is none.</summary>
    /// <exception cref="InvalidDataException">The entry exists but can't be read.</exception>
    private static async Task<ObjectInfo?> ReadEntryAsync(string path)
    {
        byte[] bytes;
        try
        {
            bytes = await FileRetry.RunAsync(() =>
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None);
                using var copy = new MemoryStream();
                file.CopyTo(copy);
                return copy.ToArray();
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            var info = JsonSerializer.Deserialize<ObjectInfo>(bytes, Json);
            if (info != null && KeyNames.IsVersion(info.Version)) return info;
        }
        catch (JsonException)
        {
        }

        throw new InvalidDataException($"The object entry {path} can't be read: it isn't one this provider wrote.");
    }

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

    private static void DeleteIfThere(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was ever stored in that folder.
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            DeleteIfThere(path);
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
