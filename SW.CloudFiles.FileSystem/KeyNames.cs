using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SW.CloudFiles.FileSystem;

/// <summary>
/// Turns the segments of a key (split on <c>/</c>) into file and folder names that are valid on Windows,
/// Linux and macOS, and back.
/// </summary>
/// <remarks>
/// <para>
/// An object store can hold <c>a/b</c> and <c>a/b/c</c> at once; a filesystem can't have a file and a
/// folder both named <c>b</c>. So folders take the segment's name, and an object's files take the name
/// plus <c>~</c> and a suffix: its entry <c>b~</c> and its content <c>b~{version}</c>. <c>~</c> is always
/// escaped inside a segment, so no folder name and no key can produce one of these endings by accident.
/// </para>
/// <para>
/// Escaped as <c>%XX</c>: <c>%</c>, <c>~</c>, control characters, the characters Windows forbids
/// (<c>&lt; &gt; : " \ | ? *</c>), a trailing dot or space (Windows drops them), and the first letter of
/// a Windows device name (<c>CON</c>, <c>NUL</c>, <c>COM1</c>...). An empty segment, as in the folder
/// placeholder <c>a/</c>, is <c>%</c> alone. Everything else, other languages included, is kept as is, so
/// the folder tree reads like the keys.
/// </para>
/// </remarks>
internal static class KeyNames
{
    /// <summary>Ends an object's entry: <c>{segment}~</c>.</summary>
    public const string EntrySuffix = "~";

    /// <summary>Ends a file being written, before it is renamed into place: <c>{segment}~{32 hex}.tmp</c>.</summary>
    public const string TempSuffix = ".tmp";

    /// <summary>The length of the version that ends a content file's name: <c>{segment}~{version}</c>.</summary>
    public const int VersionLength = 32;

    /// <summary>A new version, unique to one write.</summary>
    public static string NewVersion() => Guid.NewGuid().ToString("N");

    /// <summary>Whether <paramref name="suffix"/>, the part of a name after its <c>~</c>, is a version.</summary>
    public static bool IsVersion(ReadOnlySpan<char> suffix) =>
        suffix.Length == VersionLength && !suffix.ContainsAnyExcept("0123456789abcdef");

    /// <summary>
    /// The longest an escaped segment may be, in UTF-8 bytes: filesystems allow 255 per name, and the
    /// longest suffix added here (<c>~{32 hex digits}.tmp</c>) is 37.
    /// </summary>
    public const int MaxSegmentBytes = 210;

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    };

    /// <summary>The file or folder name for one segment of a key.</summary>
    /// <exception cref="ArgumentException">The segment isn't valid UTF-16, or is too long for a file name.</exception>
    public static string Encode(string segment)
    {
        if (segment.Length == 0) return "%";

        var device = DeviceNames.Contains(segment.Split('.')[0].TrimEnd(' '));
        var name = new StringBuilder(segment.Length + 6);
        for (var i = 0; i < segment.Length; i++)
        {
            var c = segment[i];
            if (char.IsSurrogate(c))
            {
                if (!char.IsHighSurrogate(c) || i + 1 == segment.Length || !char.IsLowSurrogate(segment[i + 1]))
                    throw new ArgumentException($"The key segment '{segment}' isn't valid Unicode text.");
                name.Append(c).Append(segment[++i]);
                continue;
            }

            var escape = c < 0x20 || c == 0x7F ||
                         c is '%' or '~' or '<' or '>' or ':' or '"' or '\\' or '|' or '?' or '*' ||
                         (i == segment.Length - 1 && c is '.' or ' ') ||
                         (i == 0 && device);
            if (escape) name.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else name.Append(c);
        }

        var encoded = name.ToString();
        if (Encoding.UTF8.GetByteCount(encoded) > MaxSegmentBytes)
            throw new ArgumentException(
                $"The key segment '{segment}' is too long to store as a file name: segments between '/' may be " +
                $"at most {MaxSegmentBytes} bytes once escaped.");
        return encoded;
    }

    /// <summary>
    /// The segment a name stands for, or <c>null</c> when the name isn't one <see cref="Encode"/> writes,
    /// such as a file someone copied into the folder by hand.
    /// </summary>
    public static string? Decode(string name)
    {
        if (name == "%") return string.Empty;
        if (name.Length == 0 || name.Contains('~')) return null;

        var segment = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] != '%')
            {
                segment.Append(name[i]);
                continue;
            }

            if (i + 2 >= name.Length ||
                !byte.TryParse(name.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b) ||
                b >= 0x80)
                return null;
            segment.Append((char)b);
            i += 2;
        }

        // Only names Encode would write: "a." or "%2e" are someone else's, and two names must never
        // decode to the same segment.
        var decoded = segment.ToString();
        try
        {
            return Encode(decoded) == name ? decoded : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
