using SW.CloudFiles.FileSystem;

namespace SW.CloudFiles.FileSystem.UnitTests;

[TestClass]
public class KeyNamesTests
{
    private static readonly char[] ForbiddenOnWindows = ['<', '>', ':', '"', '\\', '|', '?', '*', '/'];

    public static IEnumerable<object[]> Segments =>
    [
        [""], ["."], [".."], ["..."], ["a."], ["a "], [" a"], ["CON"], ["con.txt"], ["Nul "], ["COM1"], ["lpt9.log"],
        ["CONSOLE"], ["a%b"], ["a~b"], ["~"], ["%41"], ["a:b?c*d"], ["x\\y"], ["<tag|pipe>"], ["quote\"d"],
        ["tab\there"], ["new\nline"], ["\u007f"], ["ünïcödé"], ["日本語"], ["emoji😀"], ["plain-name_1.json"],
        [".access-check"], ["input"]
    ];

    [TestMethod]
    [DynamicData(nameof(Segments))]
    public void Every_segment_round_trips_to_a_name_any_filesystem_accepts(string segment)
    {
        var name = KeyNames.Encode(segment);

        Assert.AreEqual(segment, KeyNames.Decode(name));
        Assert.IsFalse(name.Contains('~'), name);
        Assert.IsFalse(name.IndexOfAny(ForbiddenOnWindows) >= 0, name);
        Assert.IsFalse(name.Any(c => c < 0x20), name);
        Assert.IsFalse(name is "." or "..", name);
        Assert.IsFalse(name.EndsWith('.') || name.EndsWith(' '), name);
        Assert.IsFalse(new[] { "CON", "PRN", "AUX", "NUL", "COM1", "LPT9" }
            .Contains(name.Split('.')[0].TrimEnd(' '), StringComparer.OrdinalIgnoreCase), name);
    }

    [TestMethod]
    public void Names_read_like_the_keys()
    {
        Assert.AreEqual("input", KeyNames.Encode("input"));
        Assert.AreEqual("Bitweendocs", KeyNames.Encode("Bitweendocs"));
        Assert.AreEqual("infolink6.mapper.json", KeyNames.Encode("infolink6.mapper.json"));
        Assert.AreEqual("%", KeyNames.Encode(""));
        Assert.AreEqual("%2E", KeyNames.Encode("."));
        Assert.AreEqual(".%2E", KeyNames.Encode(".."));
        Assert.AreEqual("%43ON", KeyNames.Encode("CON"));
        Assert.AreEqual("a%7Eb", KeyNames.Encode("a~b"));
    }

    [TestMethod]
    [DataRow("a.")]       // a trailing dot Encode would have escaped
    [DataRow("a~")]       // a content file's name, not a segment
    [DataRow("%2e")]      // lowercase: not what Encode writes
    [DataRow("%G1")]
    [DataRow("%4")]
    [DataRow("%C3%A9")]   // only ASCII is ever escaped
    [DataRow("a%41")]     // 'A' is never escaped
    [DataRow("CON")]      // a device name left as it is
    public void Names_it_did_not_write_decode_to_nothing(string name) =>
        Assert.IsNull(KeyNames.Decode(name));

    [TestMethod]
    public void A_segment_too_long_for_a_file_name_is_refused() =>
        Assert.ThrowsException<ArgumentException>(() => KeyNames.Encode(new string('x', KeyNames.MaxSegmentBytes + 1)));

    [TestMethod]
    public void Invalid_text_is_refused() =>
        Assert.ThrowsException<ArgumentException>(() => KeyNames.Encode("broken\ud800"));
}
