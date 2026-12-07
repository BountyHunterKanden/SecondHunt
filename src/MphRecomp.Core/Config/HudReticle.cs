using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;

// The custom reticle (owner 2026-11-15, wave 2; the HUD editor's P2): the player's own crosshair, built from layers drawn
// on top of each other at the aim point, like the crosshair editors of the popular shooters (Valorant / CS). A layer is
// one of our own simple shapes (a dot, a circle, a cross...) or any hunter's own reticle from the player's ROM, with its
// colour, size, opacity and, for shapes, line thickness, centre gap and a dark outline. No layers = the game's reticle.
// RecompSettings.HudReticles keeps one per profile ("all" for now). Display only: nothing in the game reads it.
namespace MphRecomp.Config
{
    public sealed class ReticleLayer
    {
        // our shapes, then the hunters' own reticles ("hunter:" + the hunter's name), then their Imperialist scopes ("scope:" +
        // the name: the game's zoom reticle, for the IMPERIALIST RETICLE part, owner 2026-11-29 "the imp reticle needs to be
        // specifically editable ... in the hud editor"; a layer like the hunters' own, so a dot can go over the scope)
        public static readonly string[] Shapes = { "dot", "circle", "cross", "t", "x", "square", "chevron" };
        public static readonly string[] HunterNames = { "Samus", "Kanden", "Trace", "Sylux", "Noxus", "Spire", "Weavel" };
        public static readonly string[] Kinds = BuildKinds();
        // the colour swatches (RRGGBB); a hunter's reticle starts on "" = its own colours
        public static readonly string[] Swatches = { "FFFFFF", "FF3B3B", "3BFF5A", "FFE23B", "3BE8FF", "FF3BF0", "FF9A2E", "4D7CFF" };

        public const float MinSize = 0.25f, MaxSize = 4f;
        public const float MinThickness = 0.5f, MaxThickness = 4f;
        public const float MaxGap = 8f;

        public string Kind { get; set; } = "dot";
        // RRGGBB; "" = the art's own colours (a hunter's reticle), white for a shape
        public string Color { get; set; } = "FFFFFF";
        // shapes: size in DS pixels at the reticle's scale / 4 (1 = a 4-pixel dot or 4-pixel arms); hunter: x its own size
        public float Size { get; set; } = 1;
        // shapes' line width in DS pixels (circle, cross, t, x, square, chevron)
        public float Thickness { get; set; } = 1;
        // the cross / t / x arms' distance from the centre in DS pixels
        public float Gap { get; set; } = 2;
        public float Opacity { get; set; } = 1;
        // a dark edge round a shape, so it reads on any background
        public bool Outline { get; set; }
        // the colour while the aim is on an enemy (owner 2026-11-23: per layer, optional); "" = off, keeps Color
        public string EnemyColor { get; set; } = "";

        [JsonIgnore]
        public bool IsHunter => Kind.StartsWith("hunter:", StringComparison.Ordinal) || IsScope;

        // a hunter's Imperialist scope (the game's sniper reticle art), not its own reticle
        [JsonIgnore]
        public bool IsScope => Kind.StartsWith("scope:", StringComparison.Ordinal);

        [JsonIgnore]
        public int HunterIndex => IsHunter ? Array.IndexOf(HunterNames, Kind.Substring(Kind.IndexOf(':') + 1)) : -1;

        [JsonIgnore]
        public bool HasThickness => !IsHunter && Kind != "dot";

        [JsonIgnore]
        public bool HasGap => Kind is "cross" or "t" or "x";

        public bool Same(ReticleLayer o) => o != null && Kind == o.Kind && string.Equals(Color, o.Color, StringComparison.OrdinalIgnoreCase)
            && MathF.Abs(Size - o.Size) < 0.001f && MathF.Abs(Thickness - o.Thickness) < 0.001f && MathF.Abs(Gap - o.Gap) < 0.001f
            && MathF.Abs(Opacity - o.Opacity) < 0.001f && Outline == o.Outline
            && string.Equals(EnemyColor ?? "", o.EnemyColor ?? "", StringComparison.OrdinalIgnoreCase);

        public ReticleLayer Copy() => new()
        {
            Kind = Kind, Color = Color, Size = Size, Thickness = Thickness, Gap = Gap, Opacity = Opacity, Outline = Outline,
            EnemyColor = EnemyColor
        };

        public static string KindName(string kind) => kind switch
        {
            "dot" => "DOT",
            "circle" => "CIRCLE",
            "cross" => "CROSS",
            "t" => "T",
            "x" => "X",
            "square" => "SQUARE",
            "chevron" => "CHEVRON",
            _ when kind.StartsWith("hunter:", StringComparison.Ordinal) => kind.Substring(7).ToUpperInvariant(),
            _ when kind.StartsWith("scope:", StringComparison.Ordinal) => kind.Substring(6).ToUpperInvariant() + " SCOPE",
            _ => kind.ToUpperInvariant()
        };

        // RRGGBB to 0-1 channels (white for "" or a bad value)
        public static (float r, float g, float b) Rgb(string? hex)
        {
            if (hex is { Length: 6 } && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            {
                return (((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
            }
            return (1, 1, 1);
        }

        public void Clamp()
        {
            if (Array.IndexOf(Kinds, Kind) < 0) Kind = "dot";
            Size = Math.Clamp(Size, MinSize, MaxSize);
            Thickness = Math.Clamp(Thickness, MinThickness, MaxThickness);
            Gap = Math.Clamp(Gap, 0, MaxGap);
            Opacity = Math.Clamp(Opacity, 0.1f, 1);
            Color ??= "FFFFFF";
            EnemyColor ??= "";
        }

        // the ON ENEMY row's choices: off first, then red and the other swatches
        public static readonly string[] EnemySwatches = { "", "FF3B3B", "FF9A2E", "FFE23B", "FF3BF0", "FFFFFF", "3BE8FF" };

        static string[] BuildKinds()
        {
            var kinds = new List<string>(Shapes);
            foreach (string name in HunterNames) kinds.Add("hunter:" + name);
            foreach (string name in HunterNames) kinds.Add("scope:" + name);
            return kinds.ToArray();
        }
    }

    public sealed class HudReticle
    {
        public const int MaxLayers = 4;

        // bottom first: each layer draws over the ones before it
        public List<ReticleLayer> Layers { get; set; } = new();

        [JsonIgnore]
        public bool IsGame => Layers.Count == 0;

        // the preset this reticle is exactly (-1: a custom one; the editor's PRESET row shows CUSTOM)
        public int PresetIndex()
        {
            for (int i = 0; i < PresetNames.Length; i++)
            {
                HudReticle p = Preset(i);
                if (p.Layers.Count != Layers.Count) continue;
                bool same = true;
                for (int k = 0; k < Layers.Count && same; k++) same = Layers[k].Same(p.Layers[k]);
                if (same) return i;
            }
            return -1;
        }

        public HudReticle Copy()
        {
            var copy = new HudReticle();
            foreach (ReticleLayer layer in Layers) copy.Layers.Add(layer.Copy());
            return copy;
        }

        public void Clamp()
        {
            Layers.RemoveAll(l => l == null);
            if (Layers.Count > MaxLayers) Layers.RemoveRange(MaxLayers, Layers.Count - MaxLayers);
            foreach (ReticleLayer layer in Layers) layer.Clamp();
        }

        // ready-made starting points (the editor's PRESET row): the game's own, then a few common crosshairs
        public static readonly string[] PresetNames = { "GAME", "DOT", "CROSS", "CROSS + DOT", "CIRCLE + DOT", "T", "SAMUS + DOT" };

        public static HudReticle Preset(int index)
        {
            var r = new HudReticle();
            switch (index)
            {
                case 1:
                    r.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.75f, Outline = true });
                    break;
                case 2:
                    r.Layers.Add(new ReticleLayer { Kind = "cross", Size = 1.25f, Thickness = 1, Gap = 2, Color = "3BFF5A", Outline = true });
                    break;
                case 3:
                    r.Layers.Add(new ReticleLayer { Kind = "cross", Size = 1.25f, Thickness = 1, Gap = 3, Color = "3BE8FF", Outline = true });
                    r.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.5f, Color = "3BE8FF", Outline = true });
                    break;
                case 4:
                    r.Layers.Add(new ReticleLayer { Kind = "circle", Size = 2.5f, Thickness = 1, Opacity = 0.8f });
                    r.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.5f, Color = "FF3B3B" });
                    break;
                case 5:
                    r.Layers.Add(new ReticleLayer { Kind = "t", Size = 1.25f, Thickness = 1, Gap = 2, Color = "FFE23B", Outline = true });
                    break;
                case 6:
                    r.Layers.Add(new ReticleLayer { Kind = "hunter:Samus", Color = "" });
                    r.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.5f, Color = "FF3B3B" });
                    break;
            }
            return r;
        }
    }
}
