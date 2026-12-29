using Azure.Storage.Blobs.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SW.CloudFiles.AS;

namespace SW.CloudFiles.AS.UnitTest;

/// <summary>
/// A container the provider creates is private. Azure sets anonymous access per container, so an
/// open one exposes every file in it; reading by address is something an application asks for, and
/// listing is never open.
/// </summary>
[TestClass]
public class NewContainerAccessTests
{
    [TestMethod]
    public void A_new_container_is_private_unless_asked()
    {
        Assert.AreEqual(PublicAccessType.None, new AzureCloudFilesOptions().AccessOfNewContainer());
    }

    [TestMethod]
    public void Asked_for_public_read_it_opens_blobs_by_address_and_never_the_listing()
    {
        Assert.AreEqual(PublicAccessType.Blob, new AzureCloudFilesOptions { PublicRead = true }.AccessOfNewContainer());
    }
}
