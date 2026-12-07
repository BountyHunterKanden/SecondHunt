using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Reflection;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRead
{
    // -replaybots <file> <fromSec> <toSec> [every frames=10]: plays a replay and prints each bot's position, speed, held
    // move buttons, target, node and AI state path through a stretch of the match (match review 11-04: bots standing
    // still or hopping in place)
    internal static partial class ReplayTest
    {
        public static void BotTrace(string[] args)
        {
            if (args.Length < 4)
            {
                Console.WriteLine("usage: -replaybots <file> <fromSec> <toSec> [every frames]");
                return;
            }
            float from = Single.Parse(args[2]);
            float to = Single.Parse(args[3]);
            int every = args.Length > 4 ? Int32.Parse(args[4]) : 10;
            if (!Setup())
            {
                return;
            }
            ReplayFile file = ReplayFile.Load(args[1]);
            Console.WriteLine($"{file.Settings.Mode} in {file.Settings.Arena}, {file.Steps.Count} steps, local seat {file.Settings.LocalSeat}");
            bool header = false;
            _beforeStep = host =>
            {
                if (!header)
                {
                    header = true;
                    for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                    {
                        PlayerEntity p = PlayerEntity.Players[i];
                        if (p.LoadFlags.TestFlag(LoadFlags.Active))
                        {
                            string? ch = i < file.Settings.Players.Count ? file.Settings.Players[i].Character : null;
                            Console.WriteLine($"seat {i}: {ch ?? p.Hunter.ToString()}{(ch != null ? $" (on {p.Hunter})" : "")}{(p.IsBot ? $" bot level {p.BotLevel}" : "")}");
                        }
                    }
                }
                foreach (EntityBase e in host.Scene.Entities)
                {
                    if (host.Frame == 1 && e is MphRecomp.Arenas.EchoesBreakableEntity br && br.Grate)
                    {
                        Console.WriteLine($"f1 grate {br.Index} box {br.Min} .. {br.Max}");
                    }
                    if (host.Frame == 1 && e is ItemInstanceEntity ie)
                    {
                        Console.WriteLine($"f1 item {ie.ItemType} at {ie.Position}");
                    }
                    if (e is MphRecomp.Arenas.MiningPlazaGateEntity g && (host.Frame == 1 || g.OpenTime is > 0 and < 0.02f))
                    {
                        float[] tr = g.Spot.Tris;
                        Vector3 lo = new(Single.MaxValue), hi = new(Single.MinValue);
                        for (int k = 0; k + 2 < tr.Length; k += 3)
                        {
                            var v = new Vector3(tr[k], tr[k + 1], tr[k + 2]);
                            lo = Vector3.ComponentMin(lo, v);
                            hi = Vector3.ComponentMax(hi, v);
                        }
                        Console.WriteLine($"f{host.Frame} gate {(g.Opened ? "open" : "shut")} tris {tr.Length / 9} box {lo} .. {hi}");
                    }
                }
                float t = host.Frame / 60f;
                if (t < from || t > to || host.Frame % every != 0)
                {
                    return;
                }
                PrintBots(host);
            };
            try
            {
                Run r = Replay(file, View.NoDraw, types: false, reference: null, stopOnFail: false);
                Console.WriteLine(r.Verdict());
            }
            finally
            {
                _beforeStep = null;
            }
        }

        private static void PrintBots(CampaignHost host)
        {
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity p = PlayerEntity.Players[i];
                if (!p.IsBot || !p.LoadFlags.TestFlag(LoadFlags.Active))
                {
                    continue;
                }
                Console.WriteLine(PlayerEntity.HostBotTraceLine(p, (int)host.Frame));
            }
        }

        // -replaybotskf <file> <sidecar> <fromSec> <toSec> [every frames=10]: as -replaybots, but from a device's own keyframes
        // (pulled from <data>/replays/keyframes): the PC's float math can part from the device's (11-06: the Odin's Mining Plaza
        // match parted at step 1086 on the PC), so the trace starts from the device's exact state at the keyframe before
        // fromSec and reloads the next one whenever a step's check fails. The sidecar is read here, past its build check, so run
        // it against the device build's MphRead / MphRecomp.Core dlls (a copy of this folder with those two swapped in): its
        // types and statics must match the writer's; the step checks after a load say whether it read right
        // -replaymatchtest <file> [sidecar]: the match test (BotProbeMatchTest.cs) on a recorded match, from the PC's own
        // play of it (exact as far as the verdict says), or with a device's keyframe sidecar as -replaybotskf plays it
        // (12-06 [bot-match-test])
        public static void MatchTest(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("usage: -replaymatchtest <file> [sidecar]");
                return;
            }
            string label = Path.GetFileNameWithoutExtension(args[1]);
            BotProbe.MtRecovLines = true;
            if (args.Length > 2)
            {
                KfBeforeStep = BotProbe.MatchTestStep;
                KfDone = _ => BotProbe.MatchTestReport(label);
                BotTraceKeyframes(new[] { "-replaybotskf", args[1], args[2], "0", "99999", "0" });
                BotProbe.MatchTestTotal();
                return;
            }
            if (!Setup())
            {
                return;
            }
            ReplayFile file = ReplayFile.Load(args[1]);
            Console.WriteLine($"{file.Settings.Mode} in {file.Settings.Arena}, {file.Steps.Count} steps");
            _beforeStep = BotProbe.MatchTestStep;
            try
            {
                Run r = Replay(file, View.NoDraw, types: false, reference: null, stopOnFail: false);
                Console.WriteLine(r.Verdict());
            }
            finally
            {
                _beforeStep = null;
            }
            BotProbe.MatchTestReport(label);
            BotProbe.MatchTestTotal();
        }

        // 12-06 [bot-match-test]: the match test's hooks on a keyframe-fed replay (BotProbeMatchTest.cs)
        internal static Action<CampaignHost>? KfBeforeStep, KfDone;
        // 12-06 -replaysteptime: play past a changed arena file (the keyframes put the device's state back each second)
        internal static bool KfForce;

        public static void BotTraceKeyframes(string[] args)
        {
            if (args.Length < 5)
            {
                Console.WriteLine("usage: -replaybotskf <file> <sidecar> <fromSec> <toSec> [every frames]");
                return;
            }
            int from = (int)(Single.Parse(args[3]) * 60);
            int to = (int)(Single.Parse(args[4]) * 60);
            int every = args.Length > 5 ? Int32.Parse(args[5]) : 10;
            if (!Setup())
            {
                return;
            }
            ReplayFile file = ReplayFile.Load(args[1]);
            var records = new SortedList<int, (int Anchor, int Raw, byte[] Data)>();
            SimSnapshot.KeyframeIdentity? identity = null;
            using (var r = new BinaryReader(File.OpenRead(args[2]), Encoding.UTF8))
            {
                r.ReadBytes(8); // MPHKFS1
                int version = r.ReadInt32();
                string build = r.ReadString();
                int objects = r.ReadInt32(), leaves = r.ReadInt32();
                ulong signature = r.ReadUInt64();
                int ev = r.ReadInt32(), whole = r.ReadInt32();
                Console.WriteLine($"sidecar v{version} build {build} objects {objects} leaves {leaves} signature {signature} every {ev}/{whole}"
                    + $" (this build {ReplayPrep.BuildId})");
                // 12-06 [bot-match-test]: sidecar v4 (ReplayPrep.cs KeyframeSidecar): the step-0 walk's identity after the
                // header, a prefix hash per record, end marks; only this file's keyframes are taken
                if (version >= 3) identity = SimSnapshot.KeyframeIdentity.Read(r);
                ulong[] prefixes = ReplayPrep.PrefixHashes(file);
                while (r.BaseStream.Position + (version >= 4 ? 24 : 16) <= r.BaseStream.Length)
                {
                    int step = r.ReadInt32(), anchor = r.ReadInt32(), raw = r.ReadInt32(), length = r.ReadInt32();
                    if (version >= 4)
                    {
                        ulong prefix = r.ReadUInt64();
                        if (step < 0) continue; // (an end mark: 24 bytes)
                        if (length < 0 || r.BaseStream.Position + length > r.BaseStream.Length) break;
                        byte[] data = r.ReadBytes(length);
                        int k = step / ReplayPrep.Every;
                        if (k < prefixes.Length && prefixes[k] == prefix) records[step] = (anchor, raw, data);
                        continue;
                    }
                    if (step < 0 || r.BaseStream.Position + length > r.BaseStream.Length) break;
                    records[step] = (anchor, raw, r.ReadBytes(length));
                }
            }
            Console.WriteLine($"{records.Count} keyframes, last {records.Keys[^1]}");
            // (12-06: as ReplayTest.Replay starts one: the arena list is built before the match starts)
            if (ReplayPlayer.CheckBeforeStart(file) is string before)
            {
                Console.WriteLine((KfForce ? "played anyway (keyframes reload the device's state each second): " : "refused: ") + before);
                if (!KfForce) return;
            }
            var player = new ReplayPlayer(file);
            CampaignHost host = player.Start(collectDrawItems: false, viewWidth: 1280, viewHeight: 720);
            try
            {
                if (player.CheckAfterStart() is string after)
                {
                    Console.WriteLine((KfForce ? "played anyway: " : "refused: ") + after);
                    if (!KfForce) return;
                }
                SimSnapshot.KeyframeBase kbase = ReplayCheckpoints.KeyframeBase(host);
                Console.WriteLine($"this walk: objects {kbase.ObjectCount} leaves {kbase.LeafCount} signature {kbase.Signature}");
                // 12-06 [bot-match-test]: a walk that differs from the device's is matched by name, as the app's viewer
                // does (ReplayPrep.cs Sidecar(), SimSnapshot.KeyframeMap)
                SimSnapshot.KeyframeMap? map = null;
                if (identity != null && (identity.ObjectCount != kbase.ObjectCount || identity.LeafCount != kbase.LeafCount))
                {
                    (map, string? whyNot) = SimSnapshot.KeyframeMap.Build(identity, kbase);
                    Console.WriteLine(map != null ? $"walk differs, matched by name: {map.Summary}" : $"walk differs, no match by name: {whyNot}");
                }
                var loader = new SimSnapshot.KeyframeLoader(kbase, map);
                // (the device's step-0 walk hashes differently from the PC's with the same object / leaf counts: its own
                // signature, at byte 24 of each keyframe, is swapped for this walk's so the loader takes it)
                byte[] Unpack(int step)
                {
                    byte[] d = ReplayPrep.Decompress(records[step].Data, records[step].Raw);
                    if (map == null) BitConverter.TryWriteBytes(d.AsSpan(24), kbase.Signature);
                    return d;
                }
                bool Seek(int target)
                {
                    int at = -1;
                    foreach (int k in records.Keys)
                    {
                        if (k > target) break;
                        if (records[k].Anchor < 0 || records.ContainsKey(records[k].Anchor)) at = k;
                    }
                    if (at < 0)
                    {
                        Console.WriteLine($"no keyframe at or before {target}");
                        return false;
                    }
                    int anchor = records[at].Anchor;
                    string? why = anchor >= 0 ? loader.Load(Unpack(anchor)) : null;
                    why ??= loader.Load(Unpack(at));
                    if (why != null)
                    {
                        Console.WriteLine($"keyframe {at} refused: {why}");
                        return false;
                    }
                    foreach (PlayerEntity p in PlayerEntity.Players) p.HostAfterRestore();
                    player.Rewind(at);
                    Console.WriteLine($"-- keyframe {at}");
                    return true;
                }
                if (args.Length > 6 && args[6] == "types")
                {
                    foreach (int k in new[] { 0, records.Keys[0] })
                    {
                        if (!records.ContainsKey(k)) continue;
                        var tr = new BinaryReader(new MemoryStream(ReplayPrep.Decompress(records[k].Data, records[k].Raw)));
                        tr.ReadBytes(32);
                        int n = tr.Read7BitEncodedInt();
                        Console.WriteLine($"keyframe {k}: {n} types");
                        for (int t = 0; t < n; t++) Console.WriteLine("  " + tr.ReadString());
                    }
                    return;
                }
                // (12-06: from before the first keyframe = played from the match's start, keyframes only where a step parts)
                if (records.Count > 0 && from >= records.Keys[0] && !Seek(from)) return;
                bool exact = true;
                int fails = 0, off = 0;
                // (12-06 [bot-match-test]: steps on past a step that differs, to the next keyframe; TryNext stopped there)
                while (player.Position < to && !host.Ended && player.Position < file.Steps.Count)
                {
                    CampaignInput input = file.Steps[player.Position].Input;
                    player.BeforeStep();
                    if (every > 0 && host.Frame >= from && host.Frame % every == 0) PrintBots(host);
                    KfBeforeStep?.Invoke(host);
                    host.Step(input);
                    bool ok = player.Check(host.Scene);
                    if (!ok) off++;
                    if (exact && !ok)
                    {
                        exact = false;
                        fails++;
                        Console.WriteLine($"-- differs at step {player.FailedAt}");
                    }
                    if (!exact && records.ContainsKey(player.Position))
                    {
                        if (!Seek(player.Position)) return;
                        exact = true;
                    }
                }
                Console.WriteLine($"done at step {player.Position}, {fails} stretches parted from the device, {off} steps off the device's state");
                KfDone?.Invoke(host);
            }
            finally
            {
                host.Dispose();
            }
        }
    }
}
