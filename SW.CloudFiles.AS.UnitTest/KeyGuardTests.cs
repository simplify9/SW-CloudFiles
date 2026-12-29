using System;
using System.IO;
using System.Threading.Tasks;
using Azure.Storage;
using Azure.Storage.Blobs;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SW.CloudFiles;
using SW.CloudFiles.AS;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.AS.UnitTest;

/// <summary>
/// A key names one object in the service's own container. A segment that is "." or ".." is folded
/// away on the way to an address, and would name something else: none reaches the store. Offline.
/// </summary>
[TestClass]
public class KeyGuardTests
{
    [DataTestMethod]
    [DataRow("report.pdf")]
    [DataRow("temp30/2026/report.pdf")]
    [DataRow("adapters/acme.orders/1.2.0")]
    [DataRow("a/.hidden")]
    [DataRow("a/..b/c")]
    [DataRow("a/b../c")]
    [DataRow("a/.../c")]
    [DataRow("a//b")]
    [DataRow("/leading")]
    [DataRow("trailing/")]
    public void A_name_passes(string key) => Assert.AreEqual(key, CloudFileKeys.Checked(key));

    [DataTestMethod]
    [DataRow("")]
    [DataRow(null)]
    [DataRow("..")]
    [DataRow(".")]
    [DataRow("../other/x")]
    [DataRow("a/../../other/x")]
    [DataRow("a/./b")]
    [DataRow("a/..")]
    [DataRow("a\\..\\b")]
    [DataRow("a/..\\b")]
    public void A_key_with_a_dot_segment_or_nothing_in_it_is_refused(string key) =>
        Assert.ThrowsException<ArgumentException>(() => CloudFileKeys.Checked(key));

    [DataTestMethod]
    [DataRow("")]
    [DataRow(null)]
    [DataRow("reports/20")]
    [DataRow("reports/")]
    [DataRow("reports/..")]
    [DataRow("reports/.")]
    public void A_listing_prefix_may_be_empty_and_end_mid_name(string prefix) =>
        Assert.AreEqual(prefix, CloudFileKeys.CheckedPrefix(prefix));

    [DataTestMethod]
    [DataRow("../other/")]
    [DataRow("a/../b/c")]
    [DataRow("./a")]
    public void A_listing_prefix_with_a_dot_segment_before_its_last_is_refused(string prefix) =>
        Assert.ThrowsException<ArgumentException>(() => CloudFileKeys.CheckedPrefix(prefix));

    static BlobContainerClient Container(string name = "mine") => new(
        new Uri($"https://account.blob.core.windows.net/{name}"),
        new StorageSharedKeyCredential("account", Convert.ToBase64String(new byte[32])));

    static CloudFilesService Service() => new(
        new AzureCloudFilesOptions { BucketName = "mine", ServiceUrl = "https://account.blob.core.windows.net" }, Container());

    [TestMethod]
    public void A_blob_client_that_points_outside_the_container_is_refused_whatever_the_key_looked_like()
    {
        var container = Container();

        CloudFilesService.InContainer(container, container.GetBlobClient("folder/file.txt"));

        // What the SDK makes of such a name, were one ever to get past the key check.
        Assert.ThrowsException<ArgumentException>(() =>
            CloudFilesService.InContainer(container, container.GetBlobClient("../other/secret.txt")));
        Assert.ThrowsException<ArgumentException>(() =>
            CloudFilesService.InContainer(container, Container("other").GetBlobClient("secret.txt")));
        Assert.ThrowsException<ArgumentException>(() =>
            CloudFilesService.InContainer(container, Container("mine2").GetBlobClient("secret.txt")));
    }

    [TestMethod]
    public async Task No_operation_takes_a_key_that_leaves_the_container()
    {
        var service = Service();
        const string key = "../other/secret.txt";

        Assert.ThrowsException<ArgumentException>(() => service.GetSignedUrl(key, TimeSpan.FromMinutes(5)));
        Assert.ThrowsException<ArgumentException>(() => service.GetUrl(key));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => service.OpenReadAsync(key));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => service.GetMetadataAsync(key));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => service.DeleteAsync(key));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => service.ListAsync("../other/"));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
            service.WriteAsync(new MemoryStream(), new WriteFileSettings { Key = key }));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
            service.WriteTextAsync("x", new WriteFileSettings { Key = key }));
    }

    [TestMethod]
    public void A_signed_url_for_a_key_is_for_that_blob_in_this_container()
    {
        var url = new Uri(Service().GetSignedUrl("folder/file.txt", TimeSpan.FromMinutes(5)));

        Assert.AreEqual("/mine/folder/file.txt", url.AbsolutePath);
        StringAssert.Contains(url.Query, "sig=");
    }
}
