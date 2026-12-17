using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SW.CloudFiles.Extensions;
using SW.CloudFiles.FileSystem;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.FileSystem.UnitTests;

[TestClass]
public class LifecycleAndSetupTests
{
    private string _root = null!;

    [TestInitialize]
    public void Initialize() =>
        _root = Path.Combine(Path.GetTempPath(), "sw-cloudfiles-fs-tests", Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private CloudFilesService Create(bool disableLifecycle = false) =>
        new(new FileSystemCloudFilesOptions { RootPath = _root, DisableAutoLifecycle = disableLifecycle });

    private static Task Write(ICloudFilesService files, string key) =>
        files.WriteTextAsync("x", new WriteFileSettings { Key = key, Metadata = new Dictionary<string, string> { ["m"] = "1" } });

    private static async Task<string[]> Keys(ICloudFilesService files) =>
        (await files.ListAsync("")).Select(f => f.Key).ToArray();

    [TestMethod]
    public async Task The_temp_prefix_rules_are_reported()
    {
        var lifecycle = await Create().GetLifecycleAsync();

        Assert.AreEqual("FileSystem", lifecycle.Provider);
        Assert.IsNull(lifecycle.Unavailable);
        Assert.AreEqual(30, lifecycle.RuleFor("temp30/Bitweendocs/1/input")!.Days);
        Assert.AreEqual(1, lifecycle.RuleFor("temp1/x")!.Days);
        Assert.IsNull(lifecycle.RuleFor("archive/x"));
    }

    [TestMethod]
    public async Task Files_are_deleted_once_their_rule_says_so_and_others_are_kept()
    {
        var files = Create();
        await Write(files, "temp1/docs/a");
        await Write(files, "temp30/docs/b");
        await Write(files, "archive/c");

        Assert.AreEqual(0, files.Sweep(DateTime.UtcNow.AddHours(23), CancellationToken.None));
        Assert.AreEqual(1, files.Sweep(DateTime.UtcNow.AddDays(2), CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "archive/c", "temp30/docs/b" }, await Keys(files));

        Assert.AreEqual(1, files.Sweep(DateTime.UtcNow.AddDays(31), CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "archive/c" }, await Keys(files));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "temp30", "docs")), "emptied folders go too");
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "temp1")), "the content goes with its entry, then the folders");
    }

    [TestMethod]
    public async Task Leftovers_of_interrupted_writes_are_removed_after_an_hour()
    {
        var files = Create();
        await Write(files, "docs/kept");
        var folder = Path.Combine(_root, "docs");
        File.WriteAllText(Path.Combine(folder, "x~0123456789abcdef0123456789abcdef.tmp"), "half");
        File.WriteAllText(Path.Combine(folder, "gone~0123456789abcdef0123456789abcdef"), "no entry names it");
        File.WriteAllText(Path.Combine(folder, "kept~fedcba9876543210fedcba9876543210"), "replaced, not deleted");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "someone else's");

        files.Sweep(DateTime.UtcNow.AddMinutes(30), CancellationToken.None);
        Assert.AreEqual(6, Directory.GetFiles(folder).Length);

        files.Sweep(DateTime.UtcNow.AddHours(2), CancellationToken.None);
        var current = Path.GetFileName(await files.GetContentPathAsync("docs/kept"));
        CollectionAssert.AreEquivalent(new[] { "kept~", current, "notes.txt" },
            Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
    }

    [TestMethod]
    public async Task An_object_written_again_after_the_sweep_saw_it_is_kept()
    {
        var files = Create();
        await Write(files, "temp1/k");
        var folder = Path.Combine(_root, "temp1");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "k~"), DateTime.UtcNow.AddDays(-2));

        // The sweep has read the folder and seen a two-day-old object; then it is written again.
        await Write(files, "temp1/k");

        Assert.IsFalse(files.Expire(folder, "k", TimeSpan.FromDays(1), DateTime.UtcNow));
        CollectionAssert.AreEqual(new[] { "temp1/k" }, await Keys(files));
    }

    [TestMethod]
    [DataRow("60.00:00:00")]   // "60" from configuration: days, not minutes
    [DataRow("00:00:30")]
    [DataRow("00:00:00")]
    [DataRow("-01:00:00")]
    public void A_sweep_interval_the_timer_cannot_take_stops_startup(string interval) =>
        Assert.ThrowsException<InvalidOperationException>(() => new CloudFilesService(
            new FileSystemCloudFilesOptions { RootPath = _root, SweepInterval = TimeSpan.Parse(interval) }));

    [TestMethod]
    public async Task With_the_lifecycle_off_nothing_expires()
    {
        var files = Create(disableLifecycle: true);
        await Write(files, "temp1/a");

        Assert.AreEqual(0, (await files.GetLifecycleAsync()).Rules.Count);
        Assert.AreEqual(0, files.Sweep(DateTime.UtcNow.AddDays(400), CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "temp1/a" }, await Keys(files));
    }

    [TestMethod]
    public void A_missing_or_relative_root_stops_startup()
    {
        Assert.ThrowsException<InvalidOperationException>(() => new CloudFilesService(new FileSystemCloudFilesOptions()));
        Assert.ThrowsException<InvalidOperationException>(() =>
            new CloudFilesService(new FileSystemCloudFilesOptions { RootPath = "data/files" }));
        Assert.ThrowsException<InvalidOperationException>(() =>
            new CloudFilesService(new FileSystemCloudFilesOptions { RootPath = _root, BucketName = "../escape" }));
    }

    [TestMethod]
    public async Task The_bucket_is_a_folder_under_the_root()
    {
        var files = new CloudFilesService(new FileSystemCloudFilesOptions { RootPath = _root, BucketName = "bitween" });
        await Write(files, "a");

        Assert.AreEqual(Path.Combine(_root, "bitween"), files.Root);
        Assert.IsTrue(File.Exists(Path.Combine(_root, "bitween", "a~")));
    }

    [TestMethod]
    public void Registration_reads_the_CloudFiles_section_and_shares_one_instance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CloudFiles:RootPath"] = _root,
            ["CloudFiles:SweepInterval"] = "00:10:00"
        }).Build());

        services.AddFileSystemCloudFiles();
        using var provider = services.BuildServiceProvider();

        var files = provider.GetRequiredService<ICloudFilesService>();
        Assert.AreSame<object>(files, provider.GetRequiredService<ICloudFilesLifecycle>());
        Assert.AreSame<object>(files, provider.GetRequiredService<CloudFilesService>());
        Assert.AreEqual(TimeSpan.FromMinutes(10), provider.GetRequiredService<FileSystemCloudFilesOptions>().SweepInterval);
        Assert.IsInstanceOfType<FileSystemExpirySweeper>(provider.GetServices<IHostedService>().Single());
        Assert.IsTrue(Directory.Exists(_root));
    }

    [TestMethod]
    public void The_delegate_wins_over_configuration()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CloudFiles:RootPath"] = "relative/would/fail"
        }).Build());

        services.AddFileSystemCloudFiles(o => o.RootPath = _root);

        Assert.IsTrue(Directory.Exists(_root));
    }

    [TestMethod]
    public async Task The_sweeper_runs_at_startup()
    {
        var files = Create();
        var options = new FileSystemCloudFilesOptions { RootPath = _root };
        var folder = Path.Combine(_root, "docs");
        Directory.CreateDirectory(folder);
        var leftover = Path.Combine(folder, "x~0123456789abcdef0123456789abcdef.tmp");
        File.WriteAllText(leftover, "half");
        File.SetLastWriteTimeUtc(leftover, DateTime.UtcNow.AddHours(-2));

        using var sweeper = new FileSystemExpirySweeper(files, options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FileSystemExpirySweeper>.Instance);
        await sweeper.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && File.Exists(leftover); i++) await Task.Delay(20);
        await sweeper.StopAsync(CancellationToken.None);

        Assert.IsFalse(File.Exists(leftover));
    }
}
