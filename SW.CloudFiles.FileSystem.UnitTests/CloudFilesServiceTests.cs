using System.Security.Cryptography;
using System.Text;
using SW.CloudFiles.FileSystem;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.FileSystem.UnitTests;

[TestClass]
public class CloudFilesServiceTests
{
    private string _root = null!;
    private CloudFilesService _files = null!;

    [TestInitialize]
    public void Initialize()
    {
        _root = Path.Combine(Path.GetTempPath(), "sw-cloudfiles-fs-tests", Guid.NewGuid().ToString("N"));
        _files = new CloudFilesService(new FileSystemCloudFilesOptions { RootPath = _root });
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private Task<RemoteBlob> Write(string key, string text, IDictionary<string, string>? metadata = null,
        string? contentType = null) =>
        _files.WriteTextAsync(text, new WriteFileSettings
        {
            Key = key,
            ContentType = contentType,
            Metadata = metadata ?? new Dictionary<string, string>()
        });

    private async Task<string> Read(string key)
    {
        await using var stream = await _files.OpenReadAsync(key);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private static string Md5(string text) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    [TestMethod]
    public async Task A_stream_is_stored_and_read_back()
    {
        var bytes = Enumerable.Range(0, 300_000).Select(i => (byte)i).ToArray();

        var blob = await _files.WriteAsync(new MemoryStream(bytes),
            new WriteFileSettings { Key = "packages/a.zip", ContentType = "application/zip" });

        Assert.AreEqual("packages/a.zip", blob.Name);
        Assert.AreEqual("application/zip", blob.MimeType);
        Assert.AreEqual(bytes.Length, blob.Size);
        await using var stream = await _files.OpenReadAsync("packages/a.zip");
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        CollectionAssert.AreEqual(bytes, copy.ToArray());
    }

    [TestMethod]
    public async Task Text_is_UTF8_without_a_byte_order_mark()
    {
        await Write("t", "héllo");

        Assert.AreEqual("héllo", await Read("t"));
        Assert.AreEqual(6, new FileInfo(_files.GetLocalPath("t")).Length);
    }

    [TestMethod]
    public async Task Metadata_carries_the_hash_content_type_length_and_user_values()
    {
        await Write("adapters/x", "package", new Dictionary<string, string> { ["EntryAssembly"] = "X.dll" });

        var metadata = await _files.GetMetadataAsync("adapters/x");

        Assert.AreEqual(Md5("package"), metadata["Hash"]);
        Assert.AreEqual("text/plain", metadata["ContentType"]);
        Assert.AreEqual("7", metadata["ContentLength"]);
        Assert.AreEqual("X.dll", metadata["entryassembly"]);
    }

    [TestMethod]
    public async Task Stored_values_win_over_user_metadata_of_the_same_name_as_on_S3()
    {
        await Write("k", "body", new Dictionary<string, string> { ["Hash"] = "mine", ["ContentLength"] = "1" });

        var metadata = await _files.GetMetadataAsync("k");

        Assert.AreEqual(Md5("body"), metadata["Hash"]);
        Assert.AreEqual("4", metadata["ContentLength"]);
    }

    [TestMethod]
    public async Task Writing_again_replaces_content_and_metadata()
    {
        await Write("k", "first", new Dictionary<string, string> { ["old"] = "1" }, "application/json");
        await Write("k", "second");

        var metadata = await _files.GetMetadataAsync("k");
        Assert.AreEqual("second", await Read("k"));
        Assert.IsFalse(metadata.ContainsKey("old"));
        Assert.AreEqual("text/plain", metadata["ContentType"]);
        Assert.AreEqual(Md5("second"), metadata["Hash"]);
    }

    [TestMethod]
    public async Task A_key_and_keys_under_it_exist_side_by_side()
    {
        await Write("adapters/x", "package");
        await Write("adapters/x/1.0.0", "version");

        Assert.AreEqual("package", await Read("adapters/x"));
        Assert.AreEqual("version", await Read("adapters/x/1.0.0"));
        CollectionAssert.AreEqual(new[] { "adapters/x", "adapters/x/1.0.0" },
            (await _files.ListAsync("adapters/")).Select(f => f.Key).ToArray());
    }

    [TestMethod]
    [DataRow("dir:1/CON/file?.txt")]
    [DataRow("a/./b/../c")]
    [DataRow("../../outside")]
    [DataRow("%41~/~%")]
    [DataRow(".access-check")]
    [DataRow("trailing./space /x")]
    [DataRow("folder/")]
    [DataRow("a//b")]
    [DataRow("日本/émoji😀")]
    public async Task Any_key_is_stored_inside_the_root_and_listed_as_written(string key)
    {
        await Write(key, "v");

        Assert.IsTrue(Path.GetFullPath(_files.GetLocalPath(key)).StartsWith(_root + Path.DirectorySeparatorChar));
        Assert.AreEqual("v", await Read(key));
        CollectionAssert.AreEqual(new[] { key }, (await _files.ListAsync("")).Select(f => f.Key).ToArray());
    }

    [TestMethod]
    public async Task Listing_matches_a_prefix_that_ends_inside_a_name()
    {
        await Write("adapters/infolink6.mapper.a", "1");
        await Write("adapters/infolink6.mapper.b/1.0", "2");
        await Write("adapters/infolink6.handler.c", "3");
        await Write("adapters-versions/x/1", "4");

        CollectionAssert.AreEqual(new[] { "adapters/infolink6.mapper.a", "adapters/infolink6.mapper.b/1.0" },
            (await _files.ListAsync("adapters/infolink6.mapper")).Select(f => f.Key).ToArray());
        CollectionAssert.AreEqual(
            new[] { "adapters-versions/x/1", "adapters/infolink6.handler.c", "adapters/infolink6.mapper.a", "adapters/infolink6.mapper.b/1.0" },
            (await _files.ListAsync("adapters")).Select(f => f.Key).ToArray());
        Assert.AreEqual(0, (await _files.ListAsync("nothing/here/")).Count());
    }

    [TestMethod]
    public async Task Listing_gives_sizes_and_a_signature_that_changes_with_each_write()
    {
        await Write("k", "four");
        var before = (await _files.ListAsync("k")).Single();
        await Task.Delay(20);
        await Write("k", "four");
        var after = (await _files.ListAsync("k")).Single();

        Assert.AreEqual(4, before.Size);
        Assert.IsNotNull(before.Signature);
        Assert.AreNotEqual(before.Signature, after.Signature);
    }

    [TestMethod]
    public async Task Files_it_did_not_write_are_not_listed()
    {
        await Write("docs/a", "1");
        File.WriteAllText(Path.Combine(_root, "docs", "dropped by hand.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "docs", "a~0123.tmp"), "half");

        CollectionAssert.AreEqual(new[] { "docs/a" }, (await _files.ListAsync("")).Select(f => f.Key).ToArray());
    }

    [TestMethod]
    public async Task A_missing_key_is_a_FileNotFoundException()
    {
        await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => _files.OpenReadAsync("no/such/key"));
        await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => _files.OpenReadAsync("nofolder"));
        await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => _files.GetMetadataAsync("no/such/key"));
    }

    [TestMethod]
    public async Task Delete_removes_the_object_and_its_metadata()
    {
        await Write("a/b", "x", new Dictionary<string, string> { ["m"] = "1" });

        Assert.IsTrue(await _files.DeleteAsync("a/b"));
        Assert.IsTrue(await _files.DeleteAsync("a/b"));
        Assert.IsTrue(await _files.DeleteAsync("never/written"));
        Assert.AreEqual(0, (await _files.ListAsync("")).Count());
        Assert.AreEqual(0, Directory.GetFiles(Path.Combine(_root, "a")).Length);
    }

    [TestMethod]
    public async Task A_file_being_read_can_be_replaced_and_deleted()
    {
        await Write("busy", "old");
        await using var reading = await _files.OpenReadAsync("busy");

        await Write("busy", "new");
        Assert.AreEqual("new", await Read("busy"));
        await _files.DeleteAsync("busy");

        using var reader = new StreamReader(reading);
        Assert.AreEqual("old", await reader.ReadToEndAsync());
    }

    [TestMethod]
    public async Task Concurrent_writers_leave_one_whole_object_whose_metadata_matches_it()
    {
        var bodies = Enumerable.Range(0, 24).Select(i => new string((char)('a' + i % 26), 10_000 + i)).ToArray();

        await Task.WhenAll(bodies.Select(b => Task.Run(() => Write("contested", b))));

        var content = await Read("contested");
        CollectionAssert.Contains(bodies, content);
        Assert.AreEqual(Md5(content), (await _files.GetMetadataAsync("contested"))["Hash"]);
        Assert.AreEqual(2, Directory.GetFiles(_root).Length, "a content and a metadata file, no leftovers");
    }

    [TestMethod]
    public async Task Metadata_that_no_longer_describes_the_content_is_not_trusted_for_the_hash()
    {
        await Write("k", "body");
        File.SetLastWriteTimeUtc(_files.GetLocalPath("k"), DateTime.UtcNow.AddMinutes(-5));

        Assert.AreEqual(Md5("body"), (await _files.GetMetadataAsync("k"))["Hash"]);
    }

    [TestMethod]
    public void Urls_end_in_the_key_as_the_object_stores_do()
    {
        var url = _files.GetUrl("temp30/docs/a b/input");

        StringAssert.StartsWith(url, "file://");
        StringAssert.EndsWith(url, "/temp30/docs/a%20b/input");
        Assert.AreEqual(url, _files.GetSignedUrl("temp30/docs/a b/input", TimeSpan.FromMinutes(5)));
    }

    [TestMethod]
    public void Streamed_uploads_are_not_supported() =>
        Assert.ThrowsException<NotImplementedException>(() => _files.OpenWrite(new WriteFileSettings { Key = "k" }));

    [TestMethod]
    public async Task Empty_keys_are_refused()
    {
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => Write("", "x"));
        await Assert.ThrowsExceptionAsync<ArgumentNullException>(() => _files.OpenReadAsync(null!));
    }
}
