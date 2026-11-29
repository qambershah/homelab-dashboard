using System.Text;

namespace HomelabDashboard.Core;

public static class Slug
{
    /// <summary>"Ubuntu Pi-hole" becomes "ubuntu-pi-hole".</summary>
    public static string From(string text)
    {
        var builder = new StringBuilder(text.Length);
        var lastWasDash = true;
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
                lastWasDash = false;
            }
            else if (!lastWasDash)
            {
                builder.Append('-');
                lastWasDash = true;
            }
        }

        return builder.ToString().TrimEnd('-');
    }
}
