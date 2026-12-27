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
        // the player's own drawing (owner 2026-12-10, 0.7.0: "custom drawn reticles", a HUD editor feature of its own): a
        // DrawSize x DrawSize grid of DS pixels, the size of the game's own reticle box, in one colour (the layer's COLOUR,
        // so HUNTER, the colour picker, ON ENEMY and OUTLINE work on it as on a shape); drawn on the editor's DRAW page
        public const string DrawnKind = "drawn";
        public const int DrawSize = 32;
        // the colour swatches (RRGGBB); a hunter's reticle starts on "" = its own colours
        public static readonly string[] Swatches = { "FFFFFF", "FF3B3B", "3BFF5A", "FFE23B", "3BE8FF", "FF3BF0", "FF9A2E", "4D7CFF" };

        public const float MinSize = 0.25f, MaxSize = 4f;
        public const float MinThickness = 0.5f, MaxThickness = 4f;
        public const float MaxGap = 8f;
        // a DRAWN layer's THICKNESS: x the drawn pixel, 1 = as drawn (thinner would lose pixels)
        public const float MinDrawThickness = 1f, MaxDrawThickness = 4f;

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
        // a DRAWN layer's pixels: DrawSize x DrawSize bits, row by row from the top left, packed 8 to a byte (bit 0 first),
        // base64; "" = nothing drawn yet
        public string Pixels { get; set; } = "";
        // a DRAWN layer's THICKNESS (its lines grown outward, x the drawn pixel, so it scales with SIZE; the outline
        // follows) and GAP (its four quarters pushed out from the aim point, DS pixels; pixels on the centre line stay).
        // Their own values, not Thickness / Gap, so a layer switched from a cross (gap 2) doesn't jump (owner 2026-12-10:
        // "is it possible to get thickness and gap to be a setting for the drawn reticles", "Yes, build it")
        public float DrawThickness { get; set; } = 1;
        public float DrawGap { get; set; }
        // a DRAWN layer's fire animation (owner 2026-12-11: a "fired" reticle "like all the hunters have and animation
        // frames that lead into it", "Yes, build both"): the game's reticle has 4 frames, 0 resting (Pixels), 1 and 2 on the
        // way in, 3 fully fired, played 0 -> 3 on a shot, held 2 s after the last one, then 3 -> 0 (PlayerHud.HudOnFiredShot);
        // a drawing with FireFrames on draws FirePixels[frame - 1] on those frames, a blank one holding the frame before
        // (draw only REST and FIRED for a two-state reticle). Same pixel format as Pixels. Off = the resting drawing always.
        public const int FireFrameCount = 3;
        public bool FireFrames { get; set; }
        public List<string> FirePixels { get; set; } = new();
        // a DRAWN layer's ROTATION, degrees clockwise (0..355, 5-degree steps; owner 2026-12-12 "can we get finer control
        // than 90 degrees? ... rotate a pattern by finer increments and still have the pattern be recognizable", "Yes, build
        // both"): a setting like THICKNESS / GAP, always turned from the drawn pixels (ReticleRotate.Turn), never baked into
        // them, so turning it again and again doesn't wear the drawing away. This is REST's turn (and the layer's with FIRE off).
        public const int RotationStep = 5, MaxRotation = 355;
        public int Rotation { get; set; }
        // each fire frame's own turn (owner 2026-12-12 "each frame of the animation needs to have independent rotation"):
        // FireRotations[frame - 1], -1 = none: the frame turns as the frame it shows (a drawn frame without its own turn, as
        // REST; a blank one, as the frame it holds). Saves from before have none, so they look as they did.
        public List<int> FireRotations { get; set; } = new();

        [JsonIgnore]
        public bool IsDrawn => Kind == DrawnKind;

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
        public bool HasGap => Kind is "cross" or "t" or "x" || IsDrawn;

        // the THICKNESS / GAP rows' value and range: a drawing's own, else the shape's
        [JsonIgnore]
        public float ThickValue
        {
            get => IsDrawn ? DrawThickness : Thickness;
            set { if (IsDrawn) DrawThickness = value; else Thickness = value; }
        }

        [JsonIgnore]
        public float ThickMin => IsDrawn ? MinDrawThickness : MinThickness;

        [JsonIgnore]
        public float ThickMax => IsDrawn ? MaxDrawThickness : MaxThickness;

        [JsonIgnore]
        public float GapValue
        {
            get => IsDrawn ? DrawGap : Gap;
            set { if (IsDrawn) DrawGap = value; else Gap = value; }
        }

        // a fire frame's own drawing (1..3; "" = not drawn); 0 = the resting drawing
        public string FrameOwn(int frame) => frame <= 0 ? Pixels ?? ""
            : FirePixels != null && frame - 1 < FirePixels.Count ? FirePixels[frame - 1] ?? "" : "";

        public void SetFrameOwn(int frame, string pixels)
        {
            if (frame <= 0) { Pixels = pixels; return; }
            if (frame > FireFrameCount) return;
            FirePixels ??= new();
            while (FirePixels.Count < frame) FirePixels.Add("");
            FirePixels[frame - 1] = pixels;
            while (FirePixels.Count > 0 && string.IsNullOrEmpty(FirePixels[^1])) FirePixels.RemoveAt(FirePixels.Count - 1); // (none saved when none drawn)
        }

        // the drawing shown on the game reticle's frame (0..3): with FireFrames, that frame's own, else the nearest drawn
        // frame before it, down to the resting one
        public string PixelsFor(int frame)
        {
            if (!FireFrames || frame <= 0 || FirePixels == null) return Pixels ?? "";
            for (int f = Math.Min(frame, FireFrameCount); f >= 1; f--)
            {
                if (f - 1 < FirePixels.Count && !string.IsNullOrEmpty(FirePixels[f - 1])) return FirePixels[f - 1];
            }
            return Pixels ?? "";
        }

        // a frame's own turn (0 = REST: Rotation; a fire frame: -1 when it has none)
        public int RotationOwn(int frame) => frame <= 0 ? Rotation
            : FireRotations != null && frame - 1 < FireRotations.Count ? FireRotations[frame - 1] : -1;

        // the turn shown on the game reticle's frame (0..3), as PixelsFor: with FireFrames, that frame's own, else the frame
        // it holds (a drawn frame without its own turn: REST's)
        public int RotationFor(int frame)
        {
            if (!FireFrames || frame <= 0) return Rotation;
            for (int f = Math.Min(frame, FireFrameCount); f >= 1; f--)
            {
                int own = RotationOwn(f);
                if (own >= 0) return own;
                if (FrameOwn(f).Length > 0) return Rotation;
            }
            return Rotation;
        }

        // a frame's own turn set (-1 on a fire frame: none). REST turned: a drawn fire frame without its own turn keeps the one
        // it shows, so turning one frame never turns another
        public void SetRotationOwn(int frame, int degrees)
        {
            if (frame <= 0)
            {
                if (degrees != Rotation)
                {
                    for (int f = 1; f <= FireFrameCount; f++) if (RotationOwn(f) < 0 && FrameOwn(f).Length > 0) SetRotationOwn(f, Rotation);
                }
                Rotation = Math.Max(0, degrees);
                return;
            }
            if (frame > FireFrameCount) return;
            FireRotations ??= new();
            while (FireRotations.Count < frame) FireRotations.Add(-1);
            FireRotations[frame - 1] = degrees < 0 ? -1 : degrees;
            while (FireRotations.Count > 0 && FireRotations[^1] < 0) FireRotations.RemoveAt(FireRotations.Count - 1); // (none saved when none set)
        }

        // some fire frame is drawn
        [JsonIgnore]
        public bool HasFireDrawing => FirePixels != null && FirePixels.Exists(p => !string.IsNullOrEmpty(p));

        public bool Same(ReticleLayer o) => o != null && Kind == o.Kind && string.Equals(Color, o.Color, StringComparison.OrdinalIgnoreCase)
            && MathF.Abs(Size - o.Size) < 0.001f && MathF.Abs(Thickness - o.Thickness) < 0.001f && MathF.Abs(Gap - o.Gap) < 0.001f
            && MathF.Abs(Opacity - o.Opacity) < 0.001f && Outline == o.Outline
            && string.Equals(EnemyColor ?? "", o.EnemyColor ?? "", StringComparison.OrdinalIgnoreCase)
            && (Pixels ?? "") == (o.Pixels ?? "")
            && MathF.Abs(DrawThickness - o.DrawThickness) < 0.001f && MathF.Abs(DrawGap - o.DrawGap) < 0.001f
            && FireFrames == o.FireFrames && SameFrames(o) && Rotation == o.Rotation;

        bool SameFrames(ReticleLayer o)
        {
            for (int f = 1; f <= FireFrameCount; f++)
            {
                if (FrameOwn(f) != o.FrameOwn(f) || RotationOwn(f) != o.RotationOwn(f)) return false;
            }
            return true;
        }

        public ReticleLayer Copy() => new()
        {
            Kind = Kind, Color = Color, Size = Size, Thickness = Thickness, Gap = Gap, Opacity = Opacity, Outline = Outline,
            EnemyColor = EnemyColor, Pixels = Pixels, DrawThickness = DrawThickness, DrawGap = DrawGap,
            FireFrames = FireFrames, FirePixels = new List<string>(FirePixels ?? new()), Rotation = Rotation,
            FireRotations = new List<int>(FireRotations ?? new())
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
            DrawnKind => "DRAWN",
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

        // a turn kept to 0..355 in RotationStep steps
        static int Turned(int deg) => (int)Math.Round(((deg % 360 + 360) % 360) / (double)RotationStep) * RotationStep % 360;

        public void Clamp()
        {
            if (Array.IndexOf(Kinds, Kind) < 0) Kind = "dot";
            Size = Math.Clamp(Size, MinSize, MaxSize);
            Thickness = Math.Clamp(Thickness, MinThickness, MaxThickness);
            Gap = Math.Clamp(Gap, 0, MaxGap);
            DrawThickness = Math.Clamp(MathF.Round(DrawThickness * 2) / 2, MinDrawThickness, MaxDrawThickness); // (half steps: ReticleArt grows by quarter pixels)
            DrawGap = Math.Clamp(DrawGap, 0, MaxGap);
            Rotation = Turned(Rotation);
            FireRotations ??= new();
            if (FireRotations.Count > FireFrameCount) FireRotations.RemoveRange(FireFrameCount, FireRotations.Count - FireFrameCount);
            for (int i = 0; i < FireRotations.Count; i++) FireRotations[i] = FireRotations[i] < 0 ? -1 : Turned(FireRotations[i]);
            while (FireRotations.Count > 0 && FireRotations[^1] < 0) FireRotations.RemoveAt(FireRotations.Count - 1);
            Opacity = Math.Clamp(Opacity, 0.1f, 1);
            Color ??= "FFFFFF";
            EnemyColor ??= "";
            Pixels ??= "";
            if (Pixels.Length > 0 && Unpack(Pixels) == null) Pixels = "";
            FirePixels ??= new();
            if (FirePixels.Count > FireFrameCount) FirePixels.RemoveRange(FireFrameCount, FirePixels.Count - FireFrameCount);
            for (int i = 0; i < FirePixels.Count; i++)
            {
                FirePixels[i] ??= "";
                if (FirePixels[i].Length > 0 && Unpack(FirePixels[i]) == null) FirePixels[i] = "";
            }
            while (FirePixels.Count > 0 && FirePixels[^1].Length == 0) FirePixels.RemoveAt(FirePixels.Count - 1);
        }

        // the ON ENEMY row's choices: off first, then red and the other swatches
        public static readonly string[] EnemySwatches = { "", "FF3B3B", "FF9A2E", "FFE23B", "FF3BF0", "FFFFFF", "3BE8FF" };

        // the DRAWN pixels to DrawSize x DrawSize on/off (null: not a drawing of this size); "" = all off
        public static bool[]? Unpack(string? pixels)
        {
            var on = new bool[DrawSize * DrawSize];
            if (string.IsNullOrEmpty(pixels)) return on;
            byte[] bytes;
            try { bytes = Convert.FromBase64String(pixels); }
            catch (FormatException) { return null; }
            if (bytes.Length != on.Length / 8) return null;
            for (int i = 0; i < on.Length; i++) on[i] = (bytes[i >> 3] & (1 << (i & 7))) != 0;
            return on;
        }

        // ... and back ("" when nothing is drawn)
        public static string Pack(bool[] on)
        {
            var bytes = new byte[DrawSize * DrawSize / 8];
            bool any = false;
            for (int i = 0; i < on.Length && i < DrawSize * DrawSize; i++)
            {
                if (!on[i]) continue;
                bytes[i >> 3] |= (byte)(1 << (i & 7));
                any = true;
            }
            return any ? Convert.ToBase64String(bytes) : "";
        }

        static string[] BuildKinds()
        {
            var kinds = new List<string>(Shapes) { DrawnKind };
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

        // the same layers (a library entry or preset this reticle is)
        public bool Same(HudReticle? o)
        {
            if (o == null || o.Layers.Count != Layers.Count) return false;
            for (int k = 0; k < Layers.Count; k++)
            {
                if (!Layers[k].Same(o.Layers[k])) return false;
            }
            return true;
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

    // a reticle in the player's LIBRARY (owner 2026-12-12 "we should probably have an ability to save a reticle to a library
    // of reticles", "Yes, build both"): the whole reticle (every layer, drawing, fire frame, colour, rotation) under an
    // auto-numbered name; RecompSettings.HudReticleLibrary through HudProfiles.Library, loaded from the RETICLE page's PRESET
    // row for any hunter and on the IMPERIALIST RETICLE page. Local only (share codes ruled out, owner 2026-11-16).
    public sealed class SavedReticle
    {
        public string Name { get; set; } = "";
        public HudReticle Reticle { get; set; } = new();

        public SavedReticle Copy() => new() { Name = Name, Reticle = Reticle.Copy() };
    }

    // ROTATION's turn of a drawing (ReticleLayer.Rotation, owner 2026-12-12): Scale2x three times (8x: smooth edges, so a
    // 1-pixel diagonal stays a joined line), each 8x8 block of the result's pixels sampled from the turned 8x copy (inverse
    // nearest mapping about the aim point), then a majority vote of each block back to one pixel. A PC prototype against
    // plain nearest and coverage turns (12-12, rings / chevrons / brackets at 10, 25, 45 degrees) kept the lines joined
    // where those broke them into dots. Always from the drawn pixels: turning a turned copy wears it away (nine 10-degree
    // turns ruined a ring). Right angles are exact. What turns past the 32 x 32 box is cut (a drawing inside the circle
    // touching the box's sides never is). A drawn pixel the vote would lose entirely (a lone dot turned off a cell's middle
    // covers under half of every cell; 12-12 measured ~70% of lone dots gone at 10, 25 and 45 degrees) is kept at
    // the cell its middle turns to, when nothing in that cell or its 8 neighbours is lit (lines, already shown, are untouched).
    public static class ReticleRotate
    {
        const int K = 8; // three Scale2x passes

        // `on`: DrawSize x DrawSize; `cx`, `cy`: the turning point in pixel-edge units (16 = the box's centre line; 15.5 = the
        // middle of pixel 15, for a drawing even about that pixel: AimPoint)
        public static bool[] Turn(bool[] on, int degrees, float cx, float cy)
        {
            const int n = ReticleLayer.DrawSize;
            int deg = (degrees % 360 + 360) % 360;
            var o = new bool[n * n];
            if (deg == 0) { Array.Copy(on, o, Math.Min(on.Length, o.Length)); return o; }
            if (deg % 90 == 0)
            {
                int turns = deg / 90;
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        if (!on[y * n + x]) continue;
                        double px = x + 0.5 - cx, py = y + 0.5 - cy;
                        for (int t = 0; t < turns; t++) (px, py) = (-py, px); // (clockwise on a y-down screen)
                        int dx = (int)Math.Floor(px + cx), dy = (int)Math.Floor(py + cy);
                        if (dx >= 0 && dy >= 0 && dx < n && dy < n) o[dy * n + dx] = true;
                    }
                }
                return o;
            }
            bool[] big = Scale2x(Scale2x(Scale2x(on, n), 2 * n), 4 * n);
            int m = n * K;
            // (rounded, so the ARM and x64 builds sample the same subpixels)
            double r = -deg * Math.PI / 180, c = Math.Round(Math.Cos(r), 12), s = Math.Round(Math.Sin(r), 12);
            double ccx = cx * K, ccy = cy * K;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    int hits = 0;
                    for (int j = 0; j < K; j++)
                    {
                        double py = y * K + j + 0.5 - ccy;
                        for (int i = 0; i < K; i++)
                        {
                            double px = x * K + i + 0.5 - ccx;
                            int sx = (int)Math.Floor(c * px - s * py + ccx), sy = (int)Math.Floor(s * px + c * py + ccy);
                            if (sx >= 0 && sy >= 0 && sx < m && sy < m && big[sy * m + sx]) hits++;
                        }
                    }
                    o[y * n + x] = hits * 2 >= K * K;
                }
            }
            // (the lone pixels the vote lost: forward, the same turn the other way: c, -s)
            bool[] voted = (bool[])o.Clone();
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    if (!on[y * n + x]) continue;
                    double px = x + 0.5 - cx, py = y + 0.5 - cy;
                    int fx = (int)Math.Floor(c * px + s * py + cx), fy = (int)Math.Floor(-s * px + c * py + cy);
                    if (fx < 0 || fy < 0 || fx >= n || fy >= n) continue;
                    bool lit = false;
                    for (int j = Math.Max(0, fy - 1); j <= Math.Min(n - 1, fy + 1) && !lit; j++)
                    {
                        for (int i = Math.Max(0, fx - 1); i <= Math.Min(n - 1, fx + 1); i++) if (voted[j * n + i]) { lit = true; break; }
                    }
                    if (!lit) o[fy * n + fx] = true;
                }
            }
            return o;
        }

        // the packed form (ReticleLayer.Pixels) turned about the drawing's aim point; "" stays ""
        public static string Turn(string? pixels, int degrees)
        {
            if (string.IsNullOrEmpty(pixels) || ((degrees % 360) + 360) % 360 == 0) return pixels ?? "";
            bool[]? on = ReticleLayer.Unpack(pixels);
            if (on == null) return pixels;
            (float ax, float ay) = AimPoint(on);
            return ReticleLayer.Pack(Turn(on, degrees, ax, ay));
        }

        // where the reticle puts the aim point on a drawing, in pixel-edge units: the box's centre (16, 16), or the middle of
        // pixel 15 on an axis the drawing is even about that pixel on (a 1-pixel line or dot on the centre column / row;
        // ReticleArt's ShiftX / ShiftY)
        public static (float x, float y) AimPoint(bool[] on)
        {
            const int n = ReticleLayer.DrawSize;
            return (n / 2f - (SymmetricAboutPixel(on, n, false) ? 0.5f : 0), n / 2f - (SymmetricAboutPixel(on, n, true) ? 0.5f : 0));
        }

        // every drawn pixel has its mirror about pixel n/2-1's middle (and the drawing isn't already even about the box's
        // centre line, where it sits right as it is)
        public static bool SymmetricAboutPixel(bool[] on, int n, bool vertical)
        {
            bool aboutPixel = true, aboutLine = true, any = false;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    if (!on[y * n + x]) continue;
                    any = true;
                    int px = vertical ? x : n - 2 - x, py = vertical ? n - 2 - y : y;      // about the middle of pixel n/2-1
                    int lx = vertical ? x : n - 1 - x, ly = vertical ? n - 1 - y : y;      // about the centre line
                    if (px < 0 || py < 0 || !on[py * n + px]) aboutPixel = false;
                    if (!on[ly * n + lx]) aboutLine = false;
                }
            }
            return any && aboutPixel && !aboutLine;
        }

        // one Scale2x (EPX) pass: each pixel to 2x2, a corner taking its two neighbours' value where they agree and the
        // other two don't (outside the image = off)
        static bool[] Scale2x(bool[] g, int n)
        {
            var o = new bool[4 * n * n];
            int w = 2 * n;
            bool P(int x, int y) => x >= 0 && y >= 0 && x < n && y < n && g[y * n + x];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    bool p = P(x, y), a = P(x, y - 1), b = P(x + 1, y), c = P(x - 1, y), d = P(x, y + 1);
                    bool e0 = p, e1 = p, e2 = p, e3 = p;
                    if (c == a && c != d && a != b) e0 = a;
                    if (a == b && a != c && b != d) e1 = b;
                    if (d == c && d != b && c != a) e2 = c;
                    if (b == d && b != a && d != c) e3 = d;
                    o[2 * y * w + 2 * x] = e0;
                    o[2 * y * w + 2 * x + 1] = e1;
                    o[(2 * y + 1) * w + 2 * x] = e2;
                    o[(2 * y + 1) * w + 2 * x + 1] = e3;
                }
            }
            return o;
        }
    }

    // a hunter reticle's centre dot (owner 2026-12-10 "Yes, centre on dots"): ReticleArt centres the game-art layer
    // on it; Tools -hudviewtest reticles checks every hunter has one
    public static class ReticleDot
    {
        // a centre dot: drawn pixels in the 4x4 pixels round the box's centre, at most 4 of them, touching no drawn pixel
        // outside those 4x4 (a mark of its own, not a line through the middle); its centre minus the box's centre
        public static (float, float)? Find(bool[] on, int w, int h)
        {
            int cx = w / 2, cy = h / 2, n = 0;
            float sx = 0, sy = 0;
            for (int y = cy - 2; y < cy + 2; y++)
            {
                for (int x = cx - 2; x < cx + 2; x++)
                {
                    if (!on[y * w + x]) continue;
                    n++;
                    sx += x + 0.5f;
                    sy += y + 0.5f;
                    for (int ny = y - 1; ny <= y + 1; ny++)
                    {
                        for (int nx = x - 1; nx <= x + 1; nx++)
                        {
                            bool inside = nx >= cx - 2 && nx < cx + 2 && ny >= cy - 2 && ny < cy + 2;
                            if (!inside && nx >= 0 && ny >= 0 && nx < w && ny < h && on[ny * w + nx]) return null;
                        }
                    }
                }
            }
            if (n == 0 || n > 4) return null;
            return (sx / n - w / 2f, sy / n - h / 2f);
        }
    }

    // The DRAW page's SHAPES (owner 2026-12-12: "basic shape tools like a circle and rectangle that can be warped and then
    // applied like a brush"): a circle (an ellipse once stretched) or a rectangle, W x H pixels, turned `degrees` clockwise
    // (on a y-down screen) about its middle, filled or an outline `thick` pixels wide. Worked out afresh at every size and
    // angle (never a turned copy of a turned copy), so a circle stays round. A pixel is in when its centre is inside the
    // shape; the outline is the filled shape less itself shrunk `thick` times (a pixel stays only if its four neighbours
    // are in), worked on a canvas wider than the grid so a shape over the grid's edge has no false edge there. The cells
    // come back as offsets from the anchor cell (the box's middle cell; an even size: the one left of / above the middle).
    // A triangle (owner 12-12 "first can we add triangle as a shape"): its point at the top middle, its base the box's
    // bottom side; a row is measured at its lower edge, so the point's row has a pixel at even widths too.
    public static class ReticleShape
    {
        public const int Circle = 1, Rectangle = 2, Triangle = 3;
        public const int MaxSize = 32, MaxThick = 3;

        public static List<(int dx, int dy)> Offsets(int kind, int w, int h, int degrees, bool filled, int thick)
        {
            w = Math.Clamp(w, 1, MaxSize);
            h = Math.Clamp(h, 1, MaxSize);
            thick = Math.Clamp(thick, 1, MaxThick);
            int deg = (degrees % 360 + 360) % 360;
            const int s = 2 * MaxSize + 8, a = s / 2; // the canvas (a turned 32 x 32 box's corners reach 23 from its middle)
            int x0 = a - (w - 1) / 2, y0 = a - (h - 1) / 2;
            double cx = x0 + w / 2.0, cy = y0 + h / 2.0, hw = w / 2.0, hh = h / 2.0;
            // (rounded, so the ARM and x64 builds put the same pixels in)
            double r = deg * Math.PI / 180, c = Math.Round(Math.Cos(r), 12), sn = Math.Round(Math.Sin(r), 12);
            var on = new bool[s * s];
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    double px = x + 0.5 - cx, py = y + 0.5 - cy;
                    // into the shape's own frame: the clockwise turn undone
                    double lx = Math.Round(px * c + py * sn, 9), ly = Math.Round(-px * sn + py * c, 9);
                    on[y * s + x] = kind switch
                    {
                        Rectangle => Math.Abs(lx) <= hw && Math.Abs(ly) <= hh,
                        Triangle => Math.Abs(ly) <= hh && Math.Abs(lx) <= hw * Math.Min(1, (ly + 0.5 + hh) / (2 * hh)),
                        _ => (lx * lx) / (hw * hw) + (ly * ly) / (hh * hh) <= 1,
                    };
                }
            }
            bool[] keep = on;
            if (!filled)
            {
                bool[] core = on;
                for (int t = 0; t < thick; t++)
                {
                    var next = new bool[s * s];
                    for (int y = 1; y < s - 1; y++)
                    {
                        for (int x = 1; x < s - 1; x++)
                        {
                            int i = y * s + x;
                            next[i] = core[i] && core[i - 1] && core[i + 1] && core[i - s] && core[i + s];
                        }
                    }
                    core = next;
                }
                keep = new bool[s * s];
                for (int i = 0; i < keep.Length; i++) keep[i] = on[i] && !core[i];
            }
            var cells = new List<(int, int)>();
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    if (keep[y * s + x]) cells.Add((x - a, y - a));
                }
            }
            return cells;
        }
    }
}
