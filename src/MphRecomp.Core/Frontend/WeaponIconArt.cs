using System;
using System.Collections.Generic;
using System.Linq;

namespace MphRecomp.Frontend
{
    // A weapon's bare HUD symbol as RGBA pixels: hud_weaponicon's frame for the beam (from Sylux's file), no tile, in the
    // beam's colours, 4x, the symbol centred in the frame. Moved out of the Hunter Hub (OnlineMenus.Hub.cs HubWeaponIcon,
    // owner's pick there) so the HUD editor's weapon COMPACT style draws the same icon (owner 2026-11-29: "compact should
    // just be the bare beam icon thats used in the hunter hub for the beam"). Throws when the ROM's HUD can't be read.
    public static class WeaponIconArt
    {
        // beam: the BeamType's index (Power Beam 0 .. Omega Cannon 8, or the Hyper Beam's 12: its own visor); blaster: the Pirate Blaster's own icon instead;
        // file: a hunter's hud_weaponicon, for the Power Beam's colour (the HUD's weapon COMPACT, owner 2026-11-29 "can the
        // compact power beam icon get the recolor it normally would per hunter?"), null = Sylux's (the Hunter Hub's).
        // The shape is always Sylux's: only Sylux's and Trace's files hold the bare symbols; the other hunters' frames are
        // the symbol cut out of a filled tile, the MPH icon (Tools -hudviewtest weaponicons). Every file keeps the Power
        // Beam's colours at palette 2-4 (the bare symbol is drawn in 3) and the other beams' at the same shared indices, so
        // the hunter's palette on Sylux's frame is that hunter's Power Beam (owner 2026-11-29: "i want every hunter to get
        // it like trace has but with their pallet for the power beam")
        // the ROM files read once (recomp: each Build read and parsed them again, ~1 MB of garbage an icon,
        // part of the first spawn's 36 ms HUD frame with COMPACT parts, Odin 2026-12-20)
        static readonly Dictionary<string, MphRead.Hud.HudObject> s_objects = new();

        static MphRead.Hud.HudObject Obj(string file)
        {
            string key = MphRead.Paths.FileSystem + "|" + file;
            lock (s_objects)
            {
                if (!s_objects.TryGetValue(key, out MphRead.Hud.HudObject? obj))
                {
                    s_objects[key] = obj = MphRead.Hud.HudInfo.GetHudObject(file);
                }
                return obj;
            }
        }

        public static (int W, int H, byte[] Px) Build(int beam, bool blaster, string? file = null)
        {
            MphRead.Hud.HudObject obj = Obj("_archives/localSylux/hud_weaponicon.bin");
            int w = obj.Width, h = obj.Height;
            IReadOnlyList<byte> tiled;
            IReadOnlyList<MphRead.ColorRgba> palette = obj.PaletteData;
            if (file != null && beam == 0 && !blaster)
            {
                IReadOnlyList<MphRead.ColorRgba> own = Obj(file).PaletteData;
                if (own.Count > 4) palette = own;
            }
            if (blaster) (tiled, palette) = MphRead.Entities.PlayerEntity.PirateBlasterWeaponIcon(obj);
            else if (beam == (int)MphRead.BeamType.HyperBeam) (tiled, palette) = MphRead.Entities.PlayerEntity.HyperBeamWeaponIcon(obj);
            else
            {
                int image = beam < obj.AnimParams.Count ? obj.AnimParams[beam].ImageIndex : 0;
                tiled = obj.CharacterData.Skip(image * w * h).Take(w * h).ToArray();
            }
            byte[] idx = HudPortraits.Linear(tiled, w, h);
            const int s = 4;
            // the ROM frame holds the symbol off to one side: shift its drawn pixels to the frame's centre so every
            // picture square shows it centred (same size)
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    byte i = idx[y * w + x];
                    if (i == 0 || i >= palette.Count) continue;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }
            }
            int dx = x1 < 0 ? 0 : (w - x0 - x1 - 1) * s / 2, dy = y1 < 0 ? 0 : (h - y0 - y1 - 1) * s / 2;
            var px = new byte[w * s * h * s * 4];
            for (int y = 0; y < h * s; y++)
            {
                for (int x = 0; x < w * s; x++)
                {
                    int sx = x - dx, sy = y - dy;
                    if (sx < 0 || sy < 0 || sx >= w * s || sy >= h * s) continue;
                    byte i = idx[sy / s * w + sx / s];
                    if (i == 0 || i >= palette.Count) continue;
                    int o = (y * w * s + x) * 4;
                    px[o] = palette[i].Red; px[o + 1] = palette[i].Green; px[o + 2] = palette[i].Blue; px[o + 3] = 255;
                }
            }
            return (w * s, h * s, px);
        }
    }
}
