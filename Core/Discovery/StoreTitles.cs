using ZerkSense5.Games;

namespace ZerkSense5.Discovery;

static class StoreTitles
{
    static readonly System.Text.RegularExpressions.Regex Edition = new(@"\s*[-:–]?\s*\b(game of the year|goty|director\W?s cut|complete|definitive|deluxe|ultimate|gold|enhanced|remastered|anniversary|digital deluxe)( edition)?\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static string Simplify(string title)
    {
        string clean = title.Replace("™", "").Replace("®", "").Replace("©", "").Trim();
        for (int i = 0; i < 2; i++) clean = Edition.Replace(clean, "");
        return IdentityResolver.Normalize(clean).Replace(" ", "");
    }
}
