namespace Relay.Manager.Services;

internal sealed record ReleaseHistory(Version Version, List<string> Lines)
{
    internal static IEnumerable<ReleaseHistory> Read(string markdown)
    {
        var entries = new List<ReleaseHistory>();
        ReleaseHistory? current = null;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("# "))
            {
                current = null;
                if (line.StartsWith("# Relay ") && Version.TryParse(line[8..], out var version)
                    && version >= new Version(1, 0, 1) && version.Revision < 0)
                {
                    current = new ReleaseHistory(version, []);
                    entries.Add(current);
                }
            }
            else if (line.Length > 0)
                current?.Lines.Add(line.StartsWith("- ") ? "• " + line[2..] : line);
        }
        return entries.OrderByDescending(entry => entry.Version);
    }
}
