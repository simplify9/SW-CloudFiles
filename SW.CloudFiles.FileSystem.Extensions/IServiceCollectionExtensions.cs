using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SW.CloudFiles.FileSystem;
using SW.PrimitiveTypes;

namespace SW.CloudFiles.Extensions;

/// <summary>ASP.NET Core DI extension methods for registering the filesystem <see cref="ICloudFilesService"/>.</summary>
public static class FileSystemServiceCollectionExtensions
{
    /// <summary>
    /// Registers the filesystem provider as <see cref="ICloudFilesService"/> and <see cref="ICloudFilesLifecycle"/>,
    /// and a hosted service that runs <see cref="CloudFilesService.DeleteExpiredAsync"/> every
    /// <see cref="FileSystemCloudFilesOptions.SweepInterval"/>.
    /// </summary>
    /// <remarks>
    /// Settings are read from the <c>CloudFiles</c> configuration section, then
    /// <paramref name="configure"/> may change them. The settings are checked and the root folder created
    /// here, so a wrong path stops startup instead of failing the first write.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The settings are incomplete or wrong.</exception>
    public static IServiceCollection AddFileSystemCloudFiles(this IServiceCollection serviceCollection,
        Action<FileSystemCloudFilesOptions>? configure = null)
    {
        var options = new FileSystemCloudFilesOptions();
        // Not disposed: the host registers IConfiguration through a factory, so disposing this provider
        // would dispose the application's own configuration.
        serviceCollection.BuildServiceProvider().GetService<IConfiguration>()
            ?.GetSection(CloudFilesOptions.ConfigurationSection).Bind(options);
        configure?.Invoke(options);

        var service = new CloudFilesService(options);

        serviceCollection.AddSingleton(options);
        serviceCollection.AddSingleton<CloudFilesOptions>(options);
        serviceCollection.AddSingleton(service);
        serviceCollection.AddSingleton<ICloudFilesService>(service);
        serviceCollection.AddSingleton<ICloudFilesLifecycle>(service);
        serviceCollection.AddHostedService<FileSystemExpirySweeper>();

        return serviceCollection;
    }
}
