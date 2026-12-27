using System;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Arenas;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Online;

namespace MphRead
{
    // -snapsizetest (12-09, served CTF 8-seat drop): our static_assert for the snapshot. Fruity Prime lays its snapshot out to
    // fit one datagram (NetSession.cpp's static_assert: header + 8 player states fit); ours is a delta, so the guarantee is the
    // last step of NetMatchSession.SendSnapshot's ladder, the core (a whole with no items, shot slots, extras, handoff,
    // ragdoll poses or throws). This builds the worst core per mode (8 seats, every ability block, 2 octoliths + 8 nodes,
    // 64 crates + a turret, 32 items taken lately) and fails if it doesn't fit the relay's MaxPayload. It also prints the
    // worst whole with the ragdolls (all 8 seats dead) to show how far the steps before the core can reach.
    internal static class SnapSizeTest
    {
        private const int Seats = 8, Octoliths = 2, Nodes = 8, Crates = 64, Taken = 32;

        public static void Run()
        {
            int fails = 0, worst = 0;
            foreach (GameMode mode in Enum.GetValues<GameMode>())
            {
                if (mode is GameMode.None or GameMode.SinglePlayer or GameMode.Unknown15)
                {
                    continue;
                }
                Snapshot snap = Worst(mode);
                SnapshotDelta.Encoded cur = SnapshotDelta.Encode(snap);
                int full = PacketSize(cur);
                int ragdolls = PacketSize(NetMatchSession.EncodeWithout(snap, cur, items: true, null));
                int core = PacketSize(NetMatchSession.EncodeWithout(snap, cur, items: true, null, ragdolls: false));
                worst = Math.Max(worst, core);
                bool fits = core <= RelayWire.MaxPayload;
                fails += fits ? 0 : 1;
                Console.WriteLine($"{mode,-14} core {core,4} B (room {RelayWire.MaxPayload - core,4}), with ragdolls {ragdolls,4} B, "
                    + $"whole with everything {full,4} B{(fits ? "" : "  OVER")}");
            }
            Console.WriteLine(fails == 0 ? $"PASS snapsizetest: the worst core is {worst} B of {RelayWire.MaxPayload} (Fruity's datagram 1232)"
                : $"FAIL snapsizetest: {fails} mode(s) have a core over {RelayWire.MaxPayload} B");
        }

        // the packet SendSnapshot sends for this copy as a whole: type byte + body + pace byte
        private static int PacketSize(SnapshotDelta.Encoded e)
        {
            byte[] buffer = new byte[SnapshotDelta.MaxSize(e) + 8];
            return 1 + SnapshotDelta.Write(buffer, e, null, 0, 0, pace: 0);
        }

        private static Snapshot Worst(GameMode mode)
        {
            var seats = new PlayerNetState[Seats];
            for (int i = 0; i < Seats; i++)
            {
                seats[i] = new PlayerNetState { Flags = PlayerNetState.Active | PlayerNetState.Spawned, HasThrow = true, HasDeathPose = true, LifeId = 1, Generation = 1 };
            }
            var items = new NetItem[40];
            var taken = new (ushort, byte)[Taken];
            for (int i = 0; i < Taken; i++)
            {
                taken[i] = ((ushort)(100 + i), (byte)(i % Seats));
            }
            var shots = new (byte, NetShotEvent)[Seats * PlayerEntity.NetHostShotsPerSeat];
            for (int i = 0; i < shots.Length; i++)
            {
                shots[i] = ((byte)(i / PlayerEntity.NetHostShotsPerSeat), new NetShotEvent((ushort)(i + 1), 1, 0, 0, default, default));
            }
            return new Snapshot
            {
                Tick = 1000, Seats = seats, Points = new short[Seats], Kills = new short[Seats], Deaths = new short[Seats],
                Items = items,
                Objective = mode is GameMode.Battle ? null : new NetObjective
                {
                    SeatCount = Seats, Nodes = new NodeDefenseEntity.NetState[Nodes],
                    Octoliths = Enumerable.Range(0, Octoliths).Select(_ => new OctolithFlagEntity.NetState
                    {
                        EventKinds = new OctolithFlagEntity.NetEventKind[OctolithFlagEntity.NetEventCount],
                        EventSlots = new sbyte[OctolithFlagEntity.NetEventCount]
                    }).ToArray()
                },
                Abilities = new SeatAbilities
                {
                    Cling = new PlayerNetCling[Seats], Drone = new PlayerNetDrone[Seats], Hyper = new byte[Seats],
                    HyperTargets = new byte[Seats * 2], Paralyzed = new byte[Seats], SquadMark = new byte[Seats]
                },
                World = new NetWorld { States = new byte[Crates], Turret = new NetTurret() },
                Taken = taken, HasLives = true, MatchId = 1,
                Shots = new NetHostShotBlock(1, shots),
                Extras = null, Handoff = null
            };
        }
    }
}
