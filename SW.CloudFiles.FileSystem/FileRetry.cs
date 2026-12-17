using System;
using System.IO;
using System.Threading.Tasks;

namespace SW.CloudFiles.FileSystem;

/// <summary>
/// Retries a file operation that another process or thread holds up for a moment.
/// </summary>
/// <remarks>
/// Windows refuses to replace or delete a file another handle has open without sharing delete access
/// (an antivirus scan, a backup agent, an operator's editor), and for a moment after a delete it
/// refuses to create a file of the same name. Those surface as <see cref="IOException"/> or
/// <see cref="UnauthorizedAccessException"/> and clear within milliseconds. A missing file or folder
/// is an answer, not a hold-up, and is never retried.
/// </remarks>
internal static class FileRetry
{
    private const int Attempts = 8;

    public static async Task<T> RunAsync<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt < Attempts && IsTransient(ex))
            {
                // 10, 20, 40 ... 640 ms: about 1.3 s in all before giving up.
                await Task.Delay(10 << (attempt - 1));
            }
        }
    }

    public static Task RunAsync(Action action) => RunAsync(() =>
    {
        action();
        return true;
    });

    private static bool IsTransient(Exception ex) =>
        ex is UnauthorizedAccessException ||
        (ex is IOException && ex is not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException);
}
