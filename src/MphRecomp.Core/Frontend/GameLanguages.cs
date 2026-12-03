using System;
using MphRead;
using MphRead.Entities;
using MphRead.Text;
using MphRecomp.Campaign;

namespace MphRecomp.Frontend
{
    public static class GameLanguages
    {
        internal static readonly string[] Codes = { "en", "es", "de", "fr", "it" };
        internal static string Effective(string? code)
        {
            if (!Paths.IsMphEurope) return "en";
            return code != null && Array.IndexOf(Codes, code) >= 0 ? code : "es";
        }

        internal static string Name(string code) => code switch
        {
            "es" => "Español",
            "de" => "Deutsch",
            "fr" => "Français",
            "it" => "Italiano",
            _ => "English"
        };

        public static void Apply(string? code)
        {
            var language = Effective(code) switch
            {
                "es" => Language.Spanish,
                "de" => Language.German,
                "fr" => Language.French,
                "it" => Language.Italian,
                _ => Language.English
            };
            if (Scene.Language != language)
            {
                Scene.Language = language;
                PlayerEntity.LoadWeaponNames();
            }
        }

        public static string Label(string label) => SecondHuntText.Translate(label, Scene.Language);

        public static string Format(string template, params object[] values) => string.Format(Label(template), values);

        public static string RoomName(RoomMetadata? room, string fallback)
        {
            if (Paths.IsMphEurope && room != null)
            {
                foreach (var entry in Strings.ReadStringTable(StringTables.LocationNames))
                {
                    if (entry.Value1.Equals(room.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.String2))
                        return entry.String2;
                }
            }
            return room?.InGameName ?? room?.Name ?? fallback;
        }

        public static string PlanetName(PlanetInfo planet) =>
            Paths.IsMphEurope ? Strings.GetEntry('L', (int)planet.Id + 1, StringTables.LocationNames)?.String1 ?? planet.Name : planet.Name;
    }
}
