using System;
using System.Linq;

namespace MphRecomp.Online
{
    // The names on the custom-map takedown list (docs/MAP_EDITOR.md 9.2 D): SHMAP_ tokens (MapShare.Token) and map ids.
    // Here in Online/ because the server compiles these files (SecondHunt.Server HubMapBlocks.cs) and the app's
    // MapBlocklist (Arenas/Editor/MapLicence.cs) uses the same rules, so both read a list line the same way.
    public static class MapBlockNames
    {
        public const string TokenPrefix = "SHMAP_";
        public const int MaxEntries = 20000, MaxEntryLength = 64;

        // a token as SHMAP_ + upper case, a map id (or 9.3's pack hash) lower case; null for anything else (blank, a
        // "#" note only, spaces, paths, too long). A "#" starts a note
        public static string? Normal(string? entry)
        {
            string e = (entry ?? "").Trim();
            int hash = e.IndexOf('#');
            if (hash >= 0) e = e[..hash].Trim();
            if (e.Length == 0 || e.Length > MaxEntryLength || !e.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return null;
            return e.StartsWith(TokenPrefix, StringComparison.OrdinalIgnoreCase) ? TokenPrefix + e[TokenPrefix.Length..].ToUpperInvariant() : e.ToLowerInvariant();
        }

        public static bool IsToken(string? arena) => arena != null && arena.StartsWith(TokenPrefix, StringComparison.Ordinal);
    }
}
