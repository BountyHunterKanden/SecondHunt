using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MphRecomp.Replay
{
    // The replay theater's director (owner 2026-12-03: "like the old black ops replay recording system ... automate
    // cameras"; docs/REPLAY_MODE.md "Theater"). A camera path is a list of keys on the replay's timeline, as Black Ops 2's
    // dolly cam markers: a FREE key is a camera placed in the arena (where, which way, its lens), a SEAT key cuts to a
    // player's first- or third-person view. Played back (the viewer's DIRECTOR view), the camera glides from free key to
    // free key along a smooth curve (Hermite, tangents from the keys either side, timed by their steps), turns the short
    // way round, and cuts at seat keys. A free key may look at a player (Fortnite's drone follow): the camera keeps that
    // player in frame instead of its own aim. Every key also sets the playback speed from there on (a slow-motion moment),
    // times the bar's own speed. Drawing only: the steps and their checks never change (exact or refused stands).
    // Kept in a saved clip as Options "clip.cam" (a "clip." key: ReplaySession.CheckAfterStart skips it).
    public enum DirectorShot { Free, FirstPerson, ThirdPerson }

    public sealed class DirectorKey
    {
        public int Step;
        public DirectorShot Shot;
        public float X, Y, Z; // a free key's spot
        public float Yaw, Pitch; // radians: facing (sin yaw cos pitch, sin pitch, cos yaw cos pitch)
        public float Fov = ReplayDirector.DefaultFov; // vertical, degrees
        public int Seat = -1; // a seat key's player
        public int LookAt = -1; // a free key: the player it keeps in frame, or -1
        public float Speed = 1; // playback speed from this key on (times the bar's)

        public DirectorKey Copy() => (DirectorKey)MemberwiseClone();
    }

    // where the director's camera is at a moment
    public readonly record struct DirectorSample(DirectorShot Shot, float X, float Y, float Z, float Yaw, float Pitch, float Fov,
        int Seat, int LookAt, float Speed, int Key);

    public static class ReplayDirector
    {
        public const string OptionKey = "clip.cam";
        public const float DefaultFov = 78; // MPH's normal view (MatchReplay's ReplayViewFov)
        public const float MinFov = 20, MaxFov = 110;
        public static readonly float[] Speeds = { 0.25f, 0.5f, 1, 2, 4 };
        const int Version = 1;

        // the key in effect at a step: the last at or before it (the first, before any), or -1 with none
        public static int KeyAt(IReadOnlyList<DirectorKey> keys, double step)
        {
            if (keys.Count == 0) return -1;
            int i = 0;
            while (i + 1 < keys.Count && keys[i + 1].Step <= step) i++;
            return i;
        }

        // the camera at a step (fractional: between steps, for a smooth picture); null with no keys
        public static DirectorSample? Sample(IReadOnlyList<DirectorKey> keys, double step)
        {
            int i = KeyAt(keys, step);
            if (i < 0) return null;
            DirectorKey k = keys[i];
            if (k.Shot != DirectorShot.Free)
            {
                return new DirectorSample(k.Shot, 0, 0, 0, 0, 0, k.Fov, k.Seat, -1, k.Speed, i);
            }
            DirectorKey? n = i + 1 < keys.Count && keys[i + 1].Shot == DirectorShot.Free ? keys[i + 1] : null;
            if (n == null || step <= k.Step || n.Step <= k.Step)
            {
                return new DirectorSample(DirectorShot.Free, k.X, k.Y, k.Z, k.Yaw, k.Pitch, k.Fov, -1, k.LookAt, k.Speed, i);
            }
            // the free keys either side of this stretch (a seat key or the path's end: this stretch's own end)
            DirectorKey p = i > 0 && keys[i - 1].Shot == DirectorShot.Free ? keys[i - 1] : k;
            DirectorKey q = i + 2 < keys.Count && keys[i + 2].Shot == DirectorShot.Free ? keys[i + 2] : n;
            float t = (float)Math.Clamp((step - k.Step) / (n.Step - k.Step), 0, 1);
            float x = Curve(p.X, k.X, n.X, q.X, p.Step, k.Step, n.Step, q.Step, t);
            float y = Curve(p.Y, k.Y, n.Y, q.Y, p.Step, k.Step, n.Step, q.Step, t);
            float z = Curve(p.Z, k.Z, n.Z, q.Z, p.Step, k.Step, n.Step, q.Step, t);
            // turns the short way: each key's yaw taken within half a turn of the one before
            float ky = k.Yaw, ny = Near(n.Yaw, ky), py = Near(p.Yaw, ky), qy = Near(q.Yaw, ny);
            float yaw = Curve(py, ky, ny, qy, p.Step, k.Step, n.Step, q.Step, t);
            float pitch = Math.Clamp(Curve(p.Pitch, k.Pitch, n.Pitch, q.Pitch, p.Step, k.Step, n.Step, q.Step, t), -1.5f, 1.5f);
            float fov = Math.Clamp(Curve(p.Fov, k.Fov, n.Fov, q.Fov, p.Step, k.Step, n.Step, q.Step, t), MinFov, MaxFov);
            // a look-at holds while both ends look at the same player; else the key's own (it cuts at the next key)
            return new DirectorSample(DirectorShot.Free, x, y, z, yaw, pitch, fov, -1, k.LookAt, k.Speed, i);
        }

        static float Near(float a, float to)
        {
            while (a - to > MathF.PI) a -= MathF.Tau;
            while (a - to < -MathF.PI) a += MathF.Tau;
            return a;
        }

        // a cubic Hermite stretch from b (time tb) to c (tc), its tangents from the neighbours a (ta) and d (td) as a
        // non-uniform Catmull-Rom: keys far apart in time don't overshoot the way equal spacing would make them
        static float Curve(float a, float b, float c, float d, int ta, int tb, int tc, int td, float t)
        {
            float span = tc - tb;
            float m1 = tc > ta ? (c - a) / (tc - ta) * span : c - b;
            float m2 = td > tb ? (d - b) / (td - tb) * span : c - b;
            float t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * b + (t3 - 2 * t2 + t) * m1 + (-2 * t3 + 3 * t2) * c + (t3 - t2) * m2;
        }

        // keys kept in step order; a key placed on (within `near` steps of) another replaces it. Returns its index.
        public static int Put(List<DirectorKey> keys, DirectorKey key, int near = 0)
        {
            int at = keys.FindIndex(k => Math.Abs(k.Step - key.Step) <= near);
            if (at >= 0)
            {
                keys[at] = key;
            }
            else
            {
                keys.Add(key);
            }
            keys.Sort((a, b) => a.Step.CompareTo(b.Step));
            return keys.IndexOf(key);
        }

        // the next speed in Speeds after s (wrapping)
        public static float NextSpeed(float s)
        {
            int i = Array.FindIndex(Speeds, v => v >= s - 0.001f);
            return Speeds[(i + 1) % Speeds.Length];
        }

        public static string SpeedText(float s) => s switch { 0.25f => "1/4X", 0.5f => "1/2X", _ => $"{s:0}X" };

        // "1;step,shot,x,y,z,yaw,pitch,fov,seat,look,speed;..." (invariant numbers)
        public static string Write(IEnumerable<DirectorKey> keys)
        {
            var sb = new StringBuilder(Version.ToString(CultureInfo.InvariantCulture));
            foreach (DirectorKey k in keys)
            {
                sb.Append(';').Append(string.Join(",",
                    k.Step.ToString(CultureInfo.InvariantCulture), ((int)k.Shot).ToString(CultureInfo.InvariantCulture),
                    F(k.X), F(k.Y), F(k.Z), F(k.Yaw), F(k.Pitch), F(k.Fov),
                    k.Seat.ToString(CultureInfo.InvariantCulture), k.LookAt.ToString(CultureInfo.InvariantCulture), F(k.Speed)));
            }
            return sb.ToString();
        }

        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);

        // Write's text back (in step order); null when it isn't a path this build reads
        public static List<DirectorKey>? Read(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string[] parts = text.Split(';');
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v != Version) return null;
            var keys = new List<DirectorKey>();
            for (int i = 1; i < parts.Length; i++)
            {
                string[] f = parts[i].Split(',');
                if (f.Length < 11) return null;
                static float P(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
                static int I(string s) => int.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                try
                {
                    var k = new DirectorKey
                    {
                        Step = I(f[0]), Shot = (DirectorShot)Math.Clamp(I(f[1]), 0, 2), X = P(f[2]), Y = P(f[3]), Z = P(f[4]),
                        Yaw = P(f[5]), Pitch = P(f[6]), Fov = Math.Clamp(P(f[7]), MinFov, MaxFov), Seat = I(f[8]), LookAt = I(f[9]),
                        Speed = Speeds.Contains(P(f[10])) ? P(f[10]) : 1,
                    };
                    if (!float.IsFinite(k.X) || !float.IsFinite(k.Y) || !float.IsFinite(k.Z) || !float.IsFinite(k.Yaw) || !float.IsFinite(k.Pitch)) return null;
                    keys.Add(k);
                }
                catch (FormatException)
                {
                    return null;
                }
                catch (OverflowException)
                {
                    return null;
                }
            }
            keys.Sort((a, b) => a.Step.CompareTo(b.Step));
            return keys;
        }

        // a replay's saved path (a clip's), or an empty list
        public static List<DirectorKey> Of(ReplayFile file)
            => file.Options.TryGetValue(OptionKey, out string? t) ? Read(t) ?? new List<DirectorKey>() : new List<DirectorKey>();

        // the keys a clip from..to keeps: those inside it, and the one in effect at its start moved there
        public static List<DirectorKey> Within(IReadOnlyList<DirectorKey> keys, int from, int to)
        {
            var kept = new List<DirectorKey>();
            int first = KeyAt(keys, from);
            if (first >= 0 && keys[first].Step < from)
            {
                DirectorKey k = keys[first].Copy();
                // a free key glides on toward the next: keep the camera as it is at the start
                if (k.Shot == DirectorShot.Free && Sample(keys, from) is DirectorSample s)
                {
                    (k.X, k.Y, k.Z, k.Yaw, k.Pitch, k.Fov) = (s.X, s.Y, s.Z, s.Yaw, s.Pitch, s.Fov);
                }
                k.Step = from;
                kept.Add(k);
            }
            kept.AddRange(keys.Where(k => k.Step >= from && k.Step <= to).Select(k => k.Copy()));
            return kept;
        }
    }
}
