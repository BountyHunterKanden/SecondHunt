using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead;
using MphRecomp.Config;
using MphRecomp.Multiplayer;

// The file select's colour box (Discord suggestion 2026-11-30, "Being able to pick your colours when you start a new
// game", owner-approved 12-03): after "create a new game in this slot?" (and the hunter box, once unlocked) the new file
// picks its colour in the lobby's own colour pop-up (MultiplayerMenu.CharacterPicker.cs AskColourPop / DrawColourPop):
// the file's look standing in the colour between two arrows, the colour's name in the side strip. The colours are the
// lobby's 0-7 (0 = default, 1-3 = MPH's own palettes 2-4, 4-7 = Second Hunt's 5th-8th: HunterColours / SuitColours);
// the campaign wears it (CampaignSaveFile.Colour, launch arg colour: CampaignRenderer / MatchSkins).
namespace MphRecomp.Frontend
{
    public sealed partial class MultiplayerMenu
    {
        // the look a campaign file is drawn in: its hunter, the Trooper's / Sylux's type and Samus's suit as SECOND HUNT
        // SETTINGS has them now (the campaign wears those, CampaignLaunch / CampaignRenderer), only where imported
        public MatchPlayer CampaignLook(Hunter hunter, string? character, string? skin)
        {
            var p = new MatchPlayer { Hunter = hunter, Character = character };
            string? hd = PickerHdRoot;
            RecompSettings? settings = null;
            if (_profileDir != null)
            {
                try { settings = RecompSettings.Load(Path.Combine(_profileDir, "recomp_settings.json")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            bool Imported(string? id) => id != null && hd != null && !Characters.IsOriginal(id) && Characters.Imported(hd, id);
            if (character != null && character.Equals(Characters.Trooper.Id, StringComparison.OrdinalIgnoreCase))
            {
                p.Skin = Imported(settings?.TrooperSkin) ? settings!.TrooperSkin : skin;
            }
            else if (character != null && character.Equals(Characters.DarkSamus.Id, StringComparison.OrdinalIgnoreCase))
            {
                p.Skin = Characters.CampaignDarkSamusSkin(settings?.DarkSamusSkin ?? skin, hd);
            }
            else if (character == null && hunter == Hunter.Sylux)
            {
                p.Skin = Imported(settings?.SyluxSkin) ? settings!.SyluxSkin : null;
            }
            else if (character == null && hunter == Hunter.Samus && settings?.SamusSuit is string suit && Characters.IsSamusSuit(suit))
            {
                p.Skin = Imported(suit) ? suit : null;
            }
            return p;
        }

        // that look in each file colour, as the campaign draws it (CampaignRenderer.WornSuit): the Fusion Suit's disc palettes,
        // picked as suits of their own, are colours of the Fusion Suit (SuitColours.FileLook)
        internal static (MatchPlayer Look, int Colour)[] CampaignLooks(MatchPlayer look, string? hdRoot)
        {
            bool palette = SuitColours.IsPalette(look.Skin) && hdRoot != null && Characters.Imported(hdRoot, SuitColours.BaseOf(look.Skin!));
            var looks = new (MatchPlayer, int)[LookAlikes.Colours];
            for (int c = 0; c < looks.Length; c++)
            {
                if (!palette)
                {
                    looks[c] = (look, c);
                    continue;
                }
                var (suit, colour) = SuitColours.FileLook(look.Skin!, c);
                looks[c] = (new MatchPlayer { Hunter = look.Hunter, Character = look.Character, Skin = suit }, colour);
            }
            return looks;
        }

        // the colour box for a new campaign file: picked(colour) on the check, picked(null) on the X
        public void AskCampaignColour(MenuEngine menu, Hunter hunter, string? character, string? skin, Action<int?> picked)
            => AskCampaignColour(menu, hunter, character, skin, 0, "choose the colour\nfor this file.", picked);

        // ... from a colour, with its question (the campaign pause's HUNTER COLOUR, owner 2026-12-07 #14: "the picker like it
        // was when you started the file")
        public void AskCampaignColour(MenuEngine menu, Hunter hunter, string? character, string? skin, int start, string question,
            Action<int?> picked)
        {
            if (Popup is not MenuPopup popup)
            {
                picked(start);
                return;
            }
            MatchPlayer look = CampaignLook(hunter, character, skin);
            var players = new List<MatchPlayer> { look };
            // every colour queued now, so they're drawn by the time the arrows reach them
            var looks = CampaignLooks(look, PickerHdRoot);
            foreach (var (l, c) in looks) CharacterPictures.ForColour(PickerHdRoot, PickerPicturesDir, l, c);
            int colour = Math.Clamp(start, 0, LookAlikes.Colours - 1);
            void Step(int d) => colour = Wrap(colour, d, LookAlikes.Colours);
            var body = new MenuPopup.Body
            {
                Width = PopW,
                Height = PopH,
                Draw = (tris, _, bx, by, strip) => DrawCampaignColour(menu, tris, looks[colour], ColourName(colour), bx, by, strip),
                Touch = (x, _) =>
                {
                    if (x < PopW / 3f) Step(-1);
                    else if (x >= PopW * 2 / 3f) Step(1);
                    else return;
                    popup.Sound?.Invoke((int)SfxId.TOUCH_NEUTRAL, "file select colour tap");
                },
                Step = Step,
            };
            popup.Ask(question, body, yes => picked(yes ? colour : null));
            Log?.Invoke($"file select: colour box for {look.Character ?? look.Hunter.ToString()}{(look.Skin == null ? "" : $" ({look.Skin})")}");
        }

        // DrawColourPop's body for one look and colour, every colour free
        private void DrawCampaignColour(MenuEngine menu, List<WidgetTri> tris, (MatchPlayer Look, int Colour) shown, string name, int bx, int by,
            (int X0, int Y0, int X1, int Y1) strip)
        {
            var (look, colour) = shown;
            float x0 = bx, x1 = bx + PopW, top = -by, bottom = -(by + PopH), mid = (top + bottom) / 2; // menu space
            float px0 = x0 + PopArrow + 2, px1 = x1 - PopArrow - 2;
            if (CharacterPictures.ForColour(PickerHdRoot, PickerPicturesDir, look, colour) is { } pics
                && BodyTextureAt(menu, pics.Full, look.Skin ?? look.Hunter.ToString()) is { } tex)
            {
                float bw = (tex.U1 - tex.U0) * CharacterPictures.FullW, bh = (tex.V1 - tex.V0) * CharacterPictures.FullH;
                float scale = MathF.Min((px1 - px0) / bw, (top - bottom - 4) / bh);
                float w = bw * scale, h = bh * scale, qx = (px0 + px1) / 2 - w / 2, qy = bottom + 2;
                Quad(tris, -1, tex.Id, qx, qy + h, qx + w, qy, 1, 1, 1, 1, tex.U0, tex.V0, tex.U1, tex.V1);
            }
            else
            {
                bool drawing = CharacterPictures.Pending(CharacterPictures.ColourKey(look, colour))
                    || look.Skin != null && CharacterPictures.Pending(look.Skin);
                Text(menu, tris, -1, drawing ? "drawing..." : "no picture", (x0 + x1) / 2, mid, 0.7f, 150, 150, 150);
            }
            Triangle(tris, -1, x0 + 2, mid, x0 + PopArrow, mid + 9, x0 + PopArrow, mid - 9, 255, 247, 156);
            Triangle(tris, -1, x1 - 2, mid, x1 - PopArrow, mid - 9, x1 - PopArrow, mid + 9, 255, 247, 156);
            float room = strip.X1 - strip.X0 - 2, wide = menu.Font.Measure(name);
            Text(menu, tris, -1, name, (strip.X0 + strip.X1) / 2f, -(strip.Y0 + strip.Y1) / 2f,
                wide > 0 ? Math.Min(0.84f, room / wide) : 0.84f, 255, 247, 156);
        }
    }
}
