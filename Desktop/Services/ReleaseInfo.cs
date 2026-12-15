using System.Text.Json;

namespace Relay.Desktop.Services;

internal sealed record ReleaseInfo(Version Version, string Tag, JsonElement Assets)
{
    internal const string Repository = "hylostudio/Relay";
    public string Installer => $"Relay-Setup-{Version}.exe";
    public string Page => $"https://github.com/{Repository}/releases/tag/{Tag}";

    public static ReleaseInfo Parse(JsonElement release)
    {
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v'), out var version) || version.Build < 0 ||
            version.Revision >= 0 || (tag != $"v{version}" && tag != version.ToString()) ||
            release.GetProperty("prerelease").GetBoolean() || release.GetProperty("draft").GetBoolean())
            throw new InvalidDataException("Expected a stable Relay release.");
        return new(version, tag, release.GetProperty("assets").Clone());
    }

    public string AssetUrl(string name)
    {
        var asset = Assets.EnumerateArray().Single(a => a.GetProperty("name").GetString() == name);
        var expected = $"https://github.com/{Repository}/releases/download/{Tag}/{name}";
        if (!expected.Equals(asset.GetProperty("browser_download_url").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected release download address.");
        return expected;
    }

    public string Checksum(string manifest)
    {
        string hash = manifest.Split('\n').Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Single(parts => parts.Length == 2 && parts[1].TrimStart('*') == Installer)[0];
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid installer checksum.");
        return hash;
    }
}
