using System;

namespace SW.CloudFiles;

/// <summary>
/// The one check every provider makes on a key before it reaches the store. Shared source, compiled
/// into each provider.
/// </summary>
/// <remarks>
/// A key is a name inside one bucket or container, and often has a caller's text in it. A segment
/// that is "." or ".." is not a name: an HTTP client folds it away before the request is sent, so
/// "reports/../../other/x" addresses something else - on Azure another container of the same
/// account, which a signed URL for the key would then open; on a file system, a file outside the
/// root. No store needs such a key, so none is let through. A backslash is read as a separator too,
/// since HTTP clients read it as one.
/// </remarks>
internal static class CloudFileKeys
{
    /// <summary>
    /// <paramref name="key"/>, when it names one object: not empty, and no segment "." or "..".
    /// </summary>
    /// <exception cref="ArgumentException">Otherwise. The key is not in the message: it is the caller's text.</exception>
    public static string Checked(string key, string parameter = "key")
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("A key is needed.", parameter);
        if (HasDotSegment(key, key.Length))
            throw new ArgumentException("A key can't have a segment that is '.' or '..'.", parameter);
        return key;
    }

    /// <summary>
    /// <paramref name="prefix"/> for a listing: may be empty, and its last segment may be the start
    /// of a name ("reports/20"), so only the segments before the last separator are held to the rule.
    /// </summary>
    public static string CheckedPrefix(string prefix, string parameter = "prefix")
    {
        if (string.IsNullOrEmpty(prefix)) return prefix;
        var folders = prefix.LastIndexOfAny(Separators);
        if (folders > 0 && HasDotSegment(prefix, folders))
            throw new ArgumentException("A prefix can't have a segment that is '.' or '..'.", parameter);
        return prefix;
    }

    static readonly char[] Separators = { '/', '\\' };

    static bool HasDotSegment(string text, int length)
    {
        var start = 0;
        for (var i = 0; i <= length; i++)
        {
            if (i < length && text[i] != '/' && text[i] != '\\') continue;
            var size = i - start;
            if ((size == 1 && text[start] == '.') || (size == 2 && text[start] == '.' && text[start + 1] == '.'))
                return true;
            start = i + 1;
        }
        return false;
    }
}
