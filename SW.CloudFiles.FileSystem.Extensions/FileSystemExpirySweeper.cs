using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SW.CloudFiles.FileSystem;

namespace SW.CloudFiles.Extensions;

/// <summary>
/// Deletes expired files from the filesystem store: what an object store's lifecycle rules do on their
/// own. Runs once at startup and then every <see cref="FileSystemCloudFilesOptions.SweepInterval"/>.
/// </summary>
/// <remarks>
/// Several servers sharing one folder each sweep it; deleting a file twice is harmless. With
/// <see cref="FileSystemCloudFilesOptions.DisableAutoLifecycle"/> set nothing expires, and the sweep
/// only removes what interrupted writes left behind.
/// </remarks>
public sealed class FileSystemExpirySweeper(
    CloudFilesService service,
    FileSystemCloudFilesOptions options,
    ILogger<FileSystemExpirySweeper> logger) : BackgroundService
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.SweepInterval);
        do
        {
            try
            {
                var deleted = await service.DeleteExpiredAsync(stoppingToken);
                if (deleted > 0)
                    logger.LogInformation("Deleted {Count} expired files from {Root}.", deleted, service.Root);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A share that is briefly unreachable shouldn't stop later sweeps.
                logger.LogWarning(ex, "Could not delete expired files from {Root}; trying again in {Interval}.",
                    service.Root, options.SweepInterval);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
