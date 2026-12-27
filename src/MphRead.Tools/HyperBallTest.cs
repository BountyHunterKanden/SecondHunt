using System;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -hyperballtest: Dark Samus's morph ball (MphRead PlayerHyperBall.cs, docs/DARK_SAMUS_HYPER.md H1).
    //   hop: the jump button lifts the ball at once, as high as a bomb jump (vanilla Samus's own bomb jump measured too), in
    //   replays from format 32-43 only (Settings.NoBallJump = false); from format 44 the jump button does nothing in the ball
    //   hyper: the bomb button held spends 15 UA then 3 every 2 frames, places no bomb, hurts an enemy in reach, never a
    //          teammate, and stops when UA runs out; by Corruption's rules (Settings.HyperBallCorruption, the default) 2 a
    //          zap every 2 frames (60 in 60 frames), by the starting ones (replays before format 34) 12 per 15 frames (48)
    //   reach: by Corruption's rules a target is in reach when its box comes within 7.5 (Corruption units) of the ball's
    //          centre: a target whose centre is just past that but whose body isn't is hurt; one wholly past it isn't
    //   puppet: another player's ball on a client (NetApplyHyperBall each frame, no button) still picks its arcs and zaps
    //          by Corruption's rules for the look, but hurts no one and isn't kicked
    //   kick: by Corruption's rules the arcs to the floor kick the ball about (it moves, and the same way on every run);
    //          by the starting ones it stays put
    //   old: with Settings.HyperBall = false (replays before format 32) she bombs like Samus and the jump button does nothing
    //   public: a public build's match (HyperBall unset) has the Hyper Ball too (since 0.7.0), no bombs, and its replay says so
    //   ammo: the HUD's ammo part is drawn in the ball and counts the UA it uses, whatever weapon is in hand (owner 2026-12-23);
    //         not with the Hyper Ball off; steady / last: see there
    internal static class HyperBallTest
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            if (Array.IndexOf(args, "story") >= 0)
            {
                Console.WriteLine(Story() ? "PASS hyperballtest story" : "FAIL hyperballtest story");
                return;
            }
            if (Array.IndexOf(args, "latch") >= 0)
            {
                Console.WriteLine(Latch() ? "PASS hyperballtest latch" : "FAIL hyperballtest latch");
                return;
            }
            bool pass = Hop() & Hyper(teams: false, corruption: true) & Hyper(teams: true, corruption: true)
                & Hyper(teams: false, corruption: false) & Hyper(teams: true, corruption: false) & Kick() & Reach() & Puppet()
                & Old() & Public() & Net() & Solo() & Ammo() & Steady() & Last()
                & Story() & Latch(); // (last: they move the game's random numbers on, and the match checks above spawn by them)
            if (Array.IndexOf(args, "bots") >= 0)
            {
                Bots();
            }
            Console.WriteLine(pass ? "PASS hyperballtest" : "FAIL hyperballtest");
        }

        private static CampaignHost Start(bool? hyper, bool teams, out PlayerEntity me, out PlayerEntity other, bool? corruption = null, bool? noJump = null)
        {
            var settings = new MatchSettings { Mode = teams ? GameMode.BattleTeams : GameMode.Battle,
                Arena = MatchArenas.Find("Combat Hall")!.Name, HyperBall = hyper, HyperBallCorruption = corruption, NoBallJump = noJump };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Character = "darksamus", Nickname = "Player1", Team = 0 });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Bot = true, Team = teams ? 0 : 1 });
            if (teams)
            {
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Spire, Nickname = "Player3", Team = 1 });
            }
            CampaignHost host = CampaignHost.StartMatch(settings);
            me = PlayerEntity.Players[0];
            other = PlayerEntity.Players[1];
            for (int f = 0; f < 900; f++)
            {
                // spawned, past the spawn invulnerability (a team match waits for a press to spawn)
                host.Step(new CampaignInput { Buttons = teams && me.Health == 0 && f % 30 == 0 ? CampaignButtons.Shoot : CampaignButtons.None });
            }
            me.HyperBallUa = 599; // (a full UA pool)
            return host;
        }

        private static bool Ammo()
        {
            bool ok = true;
            Scene.HostHudElementsOn = true; // (the drawn parts are recorded)
            foreach (bool hyper in new[] { true, false })
            {
                foreach (BeamType weapon in new[] { BeamType.PowerBeam, BeamType.Missile })
                {
                    using CampaignHost host = Start(hyper, teams: false, out PlayerEntity me, out PlayerEntity other);
                    Scene.CollectDrawItems = true; // (as an app: the HUD is recorded)
                    for (int f = 0; f < 60; f++) host.Step(new CampaignInput { SelectWeapon = f < 2 ? weapon : BeamType.None });
                    BeamType held = me.CurrentWeapon;
                    (bool Drawn, PlayerEntity.HostHudState State) Look()
                    {
                        bool drawn = false;
                        for (int i = 0; i < host.Scene.HudElementRangeCount; i++)
                        {
                            Scene.HostHudElementRange range = host.Scene.GetHudElementRange(i);
                            drawn |= range.Id == "ammo" && range.End > range.Start;
                        }
                        var state = new PlayerEntity.HostHudState();
                        me.HostHudRead(ref state);
                        return (drawn, state);
                    }
                    bool onFoot = Look().Drawn; // (the control: missiles draw the part on foot, the Power Beam uses no ammo)
                    // (not Morph(): a default input holds the Power Beam's key, which would take the missiles out of her hands)
                    var idle = new CampaignInput { SelectWeapon = BeamType.None };
                    host.Step(new CampaignInput { SelectWeapon = BeamType.None, Buttons = CampaignButtons.Morph });
                    for (int f = 0; f < 150; f++) host.Step(idle);
                    BeamType inBall = me.CurrentWeapon;
                    (bool drawn, PlayerEntity.HostHudState a) = Look();
                    int uaBefore = me.HyperBallUa;
                    for (int f = 0; f < 60; f++) host.Step(new CampaignInput { SelectWeapon = BeamType.None, Buttons = CampaignButtons.AltAttack });
                    (_, PlayerEntity.HostHudState b) = Look();
                    Console.WriteLine($"[ammo] Hyper Ball {hyper}, {held} in hand ({inBall} in the ball): ammo part drawn on foot {onFoot}, in the ball {drawn}, shown {a.AmmoShown}, {a.Weapon} {a.Ammo}/{a.AmmoMax} -> {b.Ammo} after 60 frames held (UA {uaBefore} -> {me.HyperBallUa})");
                    bool good = held == weapon && inBall == weapon && me.IsAltForm && onFoot == (weapon == BeamType.Missile) && drawn == hyper && a.AmmoShown == hyper
                        && (!hyper || a.Ammo == uaBefore / 4 && b.Ammo == me.HyperBallUa / 4 && b.Ammo < a.Ammo && !a.MissilesInHand);
                    if (!good) Console.WriteLine("[ammo] FAIL: the ammo part should show the ball's UA with the Hyper Ball on, and nothing with it off");
                    ok &= good;
                }
            }
            Scene.HostHudElementsOn = false;
            return ok;
        }

        // steady: the ammo number is the same on foot and in the ball, whichever UA beam is in hand (owner 2026-12-23)
        private static bool Steady()
        {
            bool ok = true;
            foreach (ItemType item in new[] { ItemType.AffinityWeapon, ItemType.VoltDriver, ItemType.Imperialist })
            {
                using CampaignHost host = Start(hyper: true, teams: false, out PlayerEntity me, out _);
                var idle = new CampaignInput { SelectWeapon = BeamType.None };
                me.HostPickUpWeapon(item);
                me.HyperBallUa = 400;
                for (int f = 0; f < 60; f++) host.Step(idle);
                var foot = new PlayerEntity.HostHudState();
                me.HostHudRead(ref foot);
                BeamType held = me.CurrentWeapon;
                host.Step(new CampaignInput { SelectWeapon = BeamType.None, Buttons = CampaignButtons.Morph });
                for (int f = 0; f < 150; f++) host.Step(idle);
                var ball = new PlayerEntity.HostHudState();
                me.HostHudRead(ref ball);
                Console.WriteLine($"[steady] {held}: {foot.Ammo}/{foot.AmmoMax} on foot, {ball.Ammo}/{ball.AmmoMax} in the ball");
                if (!me.IsAltForm || held == BeamType.PowerBeam || !foot.AmmoShown || !ball.AmmoShown || foot.Ammo != ball.Ammo || foot.AmmoMax != ball.AmmoMax || foot.Ammo == 0)
                {
                    Console.WriteLine("[steady] FAIL: the ammo number changed on morphing");
                    ok = false;
                }
            }
            return ok;
        }

        // last: the ball starts on any UA and burns it to 0 (owner 2026-12-23: it left 24 behind)
        private static bool Last()
        {
            bool ok = true;
            foreach ((int ua, int frames) in new[] { (599, 390), (40, 18), (24, 11), (15, 11), (10, 8), (1, 2), (0, 0) })
            {
                using CampaignHost host = Start(hyper: true, teams: false, out PlayerEntity me, out _);
                Morph(host, me);
                me.HyperBallUa = ua;
                int on = 0;
                for (int f = 0; f < 450; f++)
                {
                    host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
                    if (me.HyperBallActive) on++;
                }
                Console.WriteLine($"[last] from {ua} UA: on for {on} frames, {me.HyperBallUa} left");
                if (on != frames || me.HyperBallUa != 0)
                {
                    Console.WriteLine($"[last] FAIL: expected {frames} frames and 0 left");
                    ok = false;
                }
            }
            return ok;
        }

        private static void Morph(CampaignHost host, PlayerEntity me)
        {
            host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
            for (int f = 0; f < 90 && !(me.IsAltForm && !me.IsMorphing); f++)
            {
                host.Step(default);
            }
            for (int f = 0; f < 60; f++)
            {
                host.Step(default); // (settled on the floor)
            }
        }

        // the highest the ball gets over where it started, and the frames until it rises
        private static (float Peak, int Start) Rise(CampaignHost host, PlayerEntity me, CampaignButtons press, int frames)
        {
            float y0 = me.Position.Y;
            float peak = 0;
            int start = -1;
            for (int f = 0; f < frames; f++)
            {
                host.Step(new CampaignInput { Buttons = f == 0 ? press : CampaignButtons.None });
                float dy = me.Position.Y - y0;
                if (start < 0 && dy > 0.01f)
                {
                    start = f;
                }
                peak = Math.Max(peak, dy);
            }
            return (peak, start);
        }

        // the campaign (owner 2026-12-27, PlayerHyperBallStory.cs): in every story room with enemies she holds the Hyper Ball
        // beside each one a bomb could hurt: it loses health, no bomb is spent, UA is. Samus still lays bombs. Dark
        // Samus's ball doors open on approach
        private static bool Story()
        {
            var rooms = new[] { "UNIT1_C0", "UNIT1_RM1", "UNIT1_RM5", "UNIT2_C4", "UNIT2_RM3", "UNIT3_RM1", "UNIT3_C2", "UNIT4_RM1", "UNIT4_C0" };
            var kinds = new System.Collections.Generic.SortedDictionary<string, (int Hurt, int Not)>();
            bool ok = true;
            foreach (string room in rooms)
            {
                using CampaignHost host = CampaignHost.Start(room, hunter: Hunter.Samus, arriving: false, character: "darksamus");
                PlayerEntity me = PlayerEntity.Players[0];
                for (int f = 0; f < 200; f++) StoryStep(host, f, default);
                ok &= me.HyperBallStory && me.HostPlainMissiles;
                Morph(host, me);
                if (!me.IsAltForm)
                {
                    Console.WriteLine($"[story] {room}: can't morph at the start, skipped");
                    continue;
                }
                int bombs = me.HyperBallBombAmmo;
                var tried = new System.Collections.Generic.HashSet<EnemyInstanceEntity>();
                for (int n = 0; n < 40; n++)
                {
                    EnemyInstanceEntity? enemy = null;
                    foreach (EnemyInstanceEntity e in host.Scene.GetEnemyInstanceEntities())
                    {
                        if (e.Health > 0 && e.EnemyType != EnemyType.HitZone && e.Flags.TestFlag(EnemyFlags.CollideBeam) && !e.Flags.TestAny(EnemyFlags.Invincible | EnemyFlags.NoBombDamage) && !tried.Contains(e))
                        {
                            enemy = e;
                            break;
                        }
                    }
                    if (enemy == null) break;
                    tried.Add(enemy);
                    int health = enemy.Health;
                    me.HyperBallUa = 400;
                    int zaps = 0;
                    for (int f = 0; f < 40 && enemy.Health == health; f++)
                    {
                        host.PlacePlayer(enemy.HurtVolume.GetCenter() + new Vector3(1.1f, 0.9f, 0.3f), Vector3.UnitZ);
                        StoryStep(host, f, new CampaignInput { Buttons = CampaignButtons.AltAttack });
                        zaps += me.HyperBallZappedEnemy != null ? 1 : 0;
                    }
                    bool hurt = enemy.Health < health && me.HyperBallUa < 400;
                    string kind = enemy.EnemyType.ToString();
                    kinds.TryGetValue(kind, out (int Hurt, int Not) k);
                    kinds[kind] = hurt ? (k.Hurt + 1, k.Not) : (k.Hurt, k.Not + 1);
                    if (!hurt) Console.WriteLine($"[story] {room} {kind} #{enemy.Id}: not hurt, health {health}->{enemy.Health}, zaps {zaps}, UA {me.HyperBallUa}, alt {me.IsAltForm}, my health {me.Health}, flags {enemy.Flags}, me at {me.Position}, it at {enemy.Position}, away {Vector3.Distance(me.Volume.SpherePosition, enemy.HurtVolume.GetCenter()):0.00}, hurt volume {enemy.HurtVolume.Type}, ball on {me.HyperBallActive}, scene {host.Scene.RoomId}");
                    for (int f = 0; f < 15; f++) StoryStep(host, f, default);
                    if (me.Health == 0) break;
                    if (!me.IsAltForm) Morph(host, me);
                }
                if (me.HyperBallBombAmmo != bombs)
                {
                    Console.WriteLine($"[story] {room} FAIL: bombs {bombs}->{me.HyperBallBombAmmo}");
                    ok = false;
                }
            }
            int hurtAll = 0, notAll = 0;
            foreach ((string kind, (int hurt, int not)) in kinds)
            {
                Console.WriteLine($"[story] {kind}: hurt {hurt}, not {not}");
                hurtAll += hurt;
                notAll += not;
            }
            using (CampaignHost host = CampaignHost.Start("UNIT1_C0", hunter: Hunter.Samus, arriving: false))
            {
                PlayerEntity me = PlayerEntity.Players[0];
                for (int f = 0; f < 200; f++) StoryStep(host, f, default);
                Morph(host, me);
                int bombs = me.HyperBallBombAmmo;
                host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
                host.Step(default);
                Console.WriteLine($"[story] Samus: hyper ball {me.HostHyperBall}, alt {me.IsAltForm}, bombs {bombs}->{me.HyperBallBombAmmo}");
                ok &= !me.HostHyperBall && me.HyperBallBombAmmo == bombs - 1;
            }
            Console.WriteLine($"[story] hurt {hurtAll}, not {notAll}");
            return ok && hurtAll > 0 && notAll == 0;
        }

        // an enemy latched on to her (Temroid, Quadtroid) lets go under the Hyper Ball, with no UA at all
        private static bool Latch()
        {
            bool ok = true;
            foreach (EnemyType type in new[] { EnemyType.Temroid, EnemyType.Quadtroid })
            {
                string found = "never latched on";
                bool done = false;
                foreach (RoomMetadata meta in Metadata.RoomList)
                {
                    if (done) break;
                    if (meta.EntityPath == null || meta.Multiplayer || meta.FirstHunt || !meta.Name.StartsWith("UNIT", StringComparison.Ordinal)) continue;
                    bool has = false;
                    try
                    {
                        foreach (Entity e in Read.GetEntities(meta.EntityPath, -1, meta.FirstHunt))
                        {
                            has |= e is Entity<EnemySpawnEntityData> spawn && spawn.Data.EnemyType == type;
                        }
                    }
                    catch (System.IO.IOException)
                    {
                        continue;
                    }
                    if (!has) continue;
                    using CampaignHost host = CampaignHost.Start(meta.Name, hunter: Hunter.Samus, arriving: false, character: "darksamus");
                    PlayerEntity me = PlayerEntity.Players[0];
                    for (int f = 0; f < 200; f++) StoryStep(host, f, default);
                    // on to each spawner, then stand by the enemy until it latches on
                    var spots = new System.Collections.Generic.List<Vector3>();
                    foreach (EntityBase e in host.Scene.Entities)
                    {
                        if (e is EnemySpawnEntity spawner && spawner.Data.EnemyType == type) spots.Add(e.Position);
                    }
                    Console.WriteLine($"[latch] {type}: {meta.Name}, {spots.Count} spawners on this layer");
                    foreach (Vector3 spot in spots)
                    {
                        if (done) break;
                        host.PlacePlayer(spot + new Vector3(1, 0.5f, 0), -Vector3.UnitX);
                        for (int f = 0; f < 900 && me.AttachedEnemy == null && me.Health > 0; f++)
                        {
                            StoryStep(host, f, default);
                            foreach (EnemyInstanceEntity e in host.Scene.GetEnemyInstanceEntities())
                            {
                                if (f % 60 == 59 && e.EnemyType == type && me.AttachedEnemy == null)
                                {
                                    host.PlacePlayer(e.Position + new Vector3(1.5f, 0.3f, 0.2f), -Vector3.UnitX);
                                    break;
                                }
                            }
                        }
                        if (me.AttachedEnemy?.EnemyType != type) continue;
                        Morph(host, me);
                        bool still = me.AttachedEnemy != null;
                        me.HyperBallUa = 0;
                        int frames = 0;
                        for (; frames < 120 && me.AttachedEnemy != null; frames++)
                        {
                            StoryStep(host, frames, new CampaignInput { Buttons = CampaignButtons.AltAttack });
                        }
                        done = true;
                        bool off = still && me.AttachedEnemy == null;
                        ok &= off;
                        found = $"latched on in {meta.Name}, still on in the ball {still}, let go {me.AttachedEnemy == null} after {frames} frames, UA {me.HyperBallUa}, ball {me.IsAltForm}";
                    }
                }
                ok &= done || type == EnemyType.Temroid; // (no story room spawns one: said, not failed)
                Console.WriteLine($"[latch] {type}: {found}");
            }
            return ok;
        }

        private static void StoryStep(CampaignHost host, int f, CampaignInput input)
        {
            input.SelectWeapon = BeamType.None;
            input.DialogButton = !host.DialogPaused || f % 10 != 0 ? HostDialogButton.None
                : host.Dialog == DialogType.YesNo ? HostDialogButton.No : HostDialogButton.Advance;
            host.Step(input);
        }

        private static bool Hop()
        {
            // vanilla Samus's bomb jump first (her seat with the Hyper Ball off)
            float bombPeak;
            using (CampaignHost host = Start(hyper: false, teams: false, out PlayerEntity samus, out _))
            {
                Morph(host, samus);
                (bombPeak, int bombStart) = Rise(host, samus, CampaignButtons.AltAttack, 150);
                Console.WriteLine($"[hop] bomb jump: peak {bombPeak:0.000} after {bombStart} frames");
            }
            bool ok;
            // a replay from before the hop was removed (format 32-43)
            using (CampaignHost host = Start(hyper: null, teams: false, out PlayerEntity me, out _, noJump: false))
            {
                Morph(host, me);
                (float peak, int start) = Rise(host, me, CampaignButtons.Jump, 150);
                Console.WriteLine($"[hop] old ball hop: peak {peak:0.000} after {start} frames, hops {me.BallJumps}");
                ok = me.BallJumps == 1 && start >= 0 && start <= 1 && bombPeak > 0.3f
                    && Math.Abs(peak - bombPeak) <= bombPeak * 0.15f;
                if (!ok)
                {
                    Console.WriteLine("[hop] FAIL: expected one hop rising at once to about the bomb jump's peak");
                }
            }
            // now (owner 2026-10-18): no hop
            using (CampaignHost host = Start(hyper: null, teams: false, out PlayerEntity me, out _))
            {
                Morph(host, me);
                (float peak, _) = Rise(host, me, CampaignButtons.Jump, 60);
                Console.WriteLine($"[hop] now: jump button rise {peak:0.000}, hops {me.BallJumps}");
                if (peak >= 0.05f || me.BallJumps != 0)
                {
                    Console.WriteLine("[hop] FAIL: expected no hop");
                    ok = false;
                }
            }
            return ok;
        }

        private static bool Hyper(bool teams, bool corruption)
        {
            string label = (teams ? "teammate" : "enemy") + (corruption ? "" : ", starting rules");
            using CampaignHost host = Start(hyper: null, teams, out PlayerEntity me, out PlayerEntity other, corruption);
            Morph(host, me);
            Vector3 offset = Clear(host, me); // (somewhere open in reach)
            other.Position = me.Position + offset;
            host.Step(default);
            int ua = me.HyperBallUa;
            int hp = other.Health;
            int bombs = me.HyperBallBombAmmo;
            const int held = 60;
            for (int f = 0; f < held; f++)
            {
                other.Position = me.Position + offset; // (it stays in reach)
                host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
            }
            bool active = me.HyperBallActive;
            int spent = ua - me.HyperBallUa;
            int dealt = me.HyperBallDealt;
            int lost = hp - other.Health;
            Console.WriteLine($"[{label}] held {held} frames: active {active}, UA {ua}->{me.HyperBallUa} (spent {spent}),"
                + $" dealt {dealt}, target hp {hp}->{other.Health}, bombs {bombs}->{me.HyperBallBombAmmo}");
            int expectSpent = 15 + ((held - 1) * 3 + 1) / 2; // (2, 1, 2, 1...)
            int expectDealt = corruption ? 60 : 48;
            bool ok = active && (spent == expectSpent || spent == expectSpent - 1 || spent == expectSpent - 2) && me.HyperBallBombAmmo == bombs
                && (teams ? dealt == 0 && lost == 0 : Math.Abs(dealt - expectDealt) <= 2 && lost == dealt);
            // let go: off (the release lands the next step); then hold until the UA runs out
            host.Step(default);
            host.Step(default);
            bool offOnRelease = !me.HyperBallActive;
            for (int f = 0; f < 15; f++)
            {
                host.Step(default); // (the release wait)
            }
            int frames = 0;
            while (frames < 900)
            {
                host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
                frames++;
                if (!me.HyperBallActive && frames > 2)
                {
                    break;
                }
            }
            Console.WriteLine($"[{label}] off on release {offOnRelease}; held to empty: stopped after {frames} frames with UA {me.HyperBallUa}");
            ok &= offOnRelease && me.HyperBallUa < 1 && frames < 900;
            if (!ok)
            {
                Console.WriteLine($"[{label}] FAIL: expected UA {expectSpent} spent, no bomb, "
                    + (teams ? "no hurt on a teammate" : $"{expectDealt} dealt") + ", off on release and when UA runs out");
            }
            return ok;
        }

        // held 120 frames on the floor with no one about: how far the ball ends up from where it was (twice by Corruption's
        // rules: it moves, the same both times; once by the starting rules: it stays)
        private static bool Kick()
        {
            bool hurt = false;
            Vector3 Drift(bool corruption)
            {
                using CampaignHost host = Start(hyper: null, teams: false, out PlayerEntity me, out PlayerEntity other, corruption);
                other.IsBot = false; // (it stands idle: one of the bot's missiles shoved the ball in one run and not the other)
                Morph(host, me);
                other.Position = me.Position + new Vector3(0, 40, 0); // (out of reach)
                Vector3 at = me.Position;
                int hp = me.Health;
                for (int f = 0; f < 120; f++)
                {
                    other.Position = at + new Vector3(0, 40, 0);
                    host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
                }
                if (me.Health != hp) Console.WriteLine($"[kick] something hurt her ({hp} -> {me.Health}): the drift below isn't the arcs' alone");
                hurt |= me.Health != hp;
                Console.WriteLine($"[kick] from {at}");
                return me.Position - at;
            }
            Vector3 a = Drift(true), b = Drift(true), c = Drift(false);
            float flat(Vector3 v) => v.Xz.Length;
            Console.WriteLine($"[kick] 120 frames held: Corruption's rules moved it {flat(a):0.000} then {flat(b):0.000}, the starting rules {flat(c):0.000}");
            bool ok = !hurt && flat(a) > 0.02f && a == b && flat(c) < 0.005f;
            if (!ok)
            {
                Console.WriteLine("[kick] FAIL: expected the arcs to move the ball (the same on both runs) and no move without them");
            }
            return ok;
        }

        // a target held with its centre `past` beyond the reach (its radius times `past`), the button held 30 frames: hurt?
        private static bool Reach()
        {
            int Hurt(float past, out float centre)
            {
                using CampaignHost host = Start(hyper: null, teams: false, out PlayerEntity me, out PlayerEntity other, corruption: true);
                Morph(host, me);
                Vector3 dir = Clear(host, me).Normalized();
                const float reach = 7.5f * 1.7f / 3f;
                Vector3 lift = other.Volume.SpherePosition - other.Position;
                float at = reach + other.Volume.SphereRadius * past;
                int hp = other.Health;
                for (int f = 0; f < 30; f++)
                {
                    other.Position = me.Volume.SpherePosition + dir * at - lift;
                    host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
                }
                centre = (other.Volume.SpherePosition - me.Volume.SpherePosition).Length;
                return hp - other.Health;
            }
            int inside = Hurt(0.6f, out float c1), outside = Hurt(1.8f, out float c2);
            const float reachU = 7.5f * 1.7f / 3f;
            Console.WriteLine($"[reach] reach {reachU:0.00}: centre {c1:0.00} away (body inside) lost {inside}, centre {c2:0.00} (body past) lost {outside}");
            bool ok = inside > 0 && outside == 0;
            if (!ok)
            {
                Console.WriteLine("[reach] FAIL: expected a hurt when the body comes into reach, none when it is all past it");
            }
            return ok;
        }

        // another player's ball as a client sees it: the host's word (on) each frame, no button here
        private static bool Puppet()
        {
            using CampaignHost host = Start(hyper: null, teams: false, out PlayerEntity me, out PlayerEntity other, corruption: true);
            Morph(host, me);
            Vector3 offset = Clear(host, me);
            host.Step(default);
            Vector3 at = me.Position;
            int hp = other.Health, ua = me.HyperBallUa, zaps = 0, arcs = 0;
            for (int f = 0; f < 60; f++)
            {
                other.Position = me.Position + offset;
                me.NetApplyHyperBall(1, 0, pose: true);
                host.Step(default);
                zaps += me.HyperBallZapped == other ? 1 : 0;
                arcs += me.HyperBallNewArcs;
            }
            float moved = (me.Position - at).Xz.Length;
            Console.WriteLine($"[puppet] 60 frames on by the host's word: {zaps} zaps and {arcs} arcs drawn, target hp {hp}->{other.Health}, UA {ua}->{me.HyperBallUa}, moved {moved:0.000}");
            bool ok = me.HyperBallActive && zaps >= 25 && arcs > 0 && other.Health == hp && me.HyperBallUa == ua && moved < 0.005f;
            if (!ok)
            {
                Console.WriteLine("[puppet] FAIL: expected about 30 zaps and some arcs for the look, no hurt, no UA spent, no kick");
            }
            return ok;
        }

        // the dev solo run (MatchSettings.Solo, SoloArena.cs): she spawns with full UA, the Hyper Ball drains it, and it's
        // full again 1.5 s after she lets go
        private static bool Solo()
        {
            var settings = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name, Solo = true,
                TimeLimitSeconds = -1 };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Character = "darksamus", Nickname = "Player1" });
            using CampaignHost host = CampaignHost.StartMatch(settings);
            PlayerEntity me = PlayerEntity.Players[0];
            for (int f = 0; f < 900; f++)
            {
                host.Step(default);
            }
            int spawned = me.HyperBallUa;
            Morph(host, me);
            for (int f = 0; f < 60; f++)
            {
                host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
            }
            int held = me.HyperBallUa;
            bool active = me.HyperBallActive;
            for (int f = 0; f < 60; f++)
            {
                host.Step(default);
            }
            int soon = me.HyperBallUa;
            for (int f = 0; f < 60; f++)
            {
                host.Step(default);
            }
            int later = me.HyperBallUa;
            Console.WriteLine($"[solo] UA at spawn {spawned}, after 60 held frames {held} (active {active}), 1 s after {soon}, 2 s after {later}");
            bool ok = spawned == 599 && active && held < spawned && soon <= held && soon >= held - 4 && later == 599; // (the release lands a step late: one more frame paid)
            if (!ok)
            {
                Console.WriteLine("[solo] FAIL: expected full UA at spawn, drained while held, full again 1.5 s after release");
            }
            return ok;
        }

        // 2.5 units from the ball, the first of four directions with nothing solid in between
        private static Vector3 Clear(CampaignHost host, PlayerEntity me)
        {
            Vector3 a = me.Volume.SpherePosition;
            foreach (Vector3 d in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            {
                Vector3 offset = d * 2.5f + new Vector3(0, 0.3f, 0);
                Formats.CollisionResult res = default;
                if (!Formats.CollisionDetection.CheckBetweenPoints(a, a + offset * 1.3f, Formats.TestFlags.Beams, host.Scene, ref res))
                {
                    return offset;
                }
            }
            return new Vector3(0, 2.5f, 0);
        }

        // -hyperballtest bots: three Dark Samus bots (and an idle local seat) with full UA for two minutes (what they do with it; no pass rule)
        private static void Bots()
        {
            var settings = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player1" }); // (seat 0 is local: stands)
            for (int i = 1; i < 4; i++)
            {
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Character = "darksamus", Bot = true, BotLevel = 2 });
            }
            using CampaignHost host = CampaignHost.StartMatch(settings);
            int alt = 0;
            for (int f = 0; f < 7200; f++)
            {
                if (f % 600 == 0)
                {
                    for (int i = 0; i < 4; i++) PlayerEntity.Players[i].HyperBallUa = 599;
                }
                host.Step(default);
                for (int i = 0; i < 4; i++) if (PlayerEntity.Players[i].IsAltForm) alt++;
            }
            for (int i = 0; i < 4; i++)
            {
                PlayerEntity p = PlayerEntity.Players[i];
                Console.WriteLine($"[bots] seat {i}: hops {p.BallJumps}, hyper dealt {p.HyperBallDealt}, bombs {p.HyperBallBombAmmo}");
            }
            Console.WriteLine($"[bots] ball frames (all seats) {alt}");
        }

        // the snapshot's abilities block carries each seat's Hyper Ball (on + targets) both ways
        private static bool Net()
        {
            var a = new MphRecomp.Multiplayer.Net.SeatAbilities
            {
                Cling = new PlayerNetCling[3], Drone = new PlayerNetDrone[3],
                Hyper = new byte[] { 1, 0, 1 }, HyperTargets = new byte[] { 0x32, 0, 0x01 }
            };
            var buffer = new byte[a.Size];
            int written = a.Write(buffer);
            var b = MphRecomp.Multiplayer.Net.SeatAbilities.Read(buffer, out int read);
            bool ok = written == a.Size && read == written;
            for (int i = 0; i < 3; i++)
            {
                ok &= b.Hyper[i] == a.Hyper[i] && b.HyperTargets[i] == a.HyperTargets[i];
            }
            Console.WriteLine($"[net] abilities block {written} bytes, read {read}: hyper round trip {(ok ? "same" : "DIFFERENT")}");
            return ok;
        }

        private static bool Old()
        {
            using CampaignHost host = Start(hyper: false, teams: false, out PlayerEntity me, out _);
            Morph(host, me);
            int bombs = me.HyperBallBombAmmo;
            host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
            host.Step(default);
            int afterBomb = me.HyperBallBombAmmo;
            for (int f = 0; f < 120; f++)
            {
                host.Step(default);
            }
            (float peak, _) = Rise(host, me, CampaignButtons.Jump, 60);
            Console.WriteLine($"[old] bombs {bombs}->{afterBomb}, hyper {me.HyperBallActive}, jump button rise {peak:0.000}");
            bool ok = afterBomb == bombs - 1 && !me.HyperBallActive && peak < 0.05f && me.BallJumps == 0;
            if (!ok)
            {
                Console.WriteLine("[old] FAIL: expected a bomb, no hop and no Hyper Ball (vanilla Samus)");
            }
            return ok;
        }

        private static bool Public()
        {
            bool saved = MphRecomp.Config.RecompSettings.PublicBuild;
            try
            {
                MphRecomp.Config.RecompSettings.PublicBuild = true;
                using CampaignHost host = Start(hyper: null, teams: false, out PlayerEntity me, out _);
                Morph(host, me);
                int bombs = me.HyperBallBombAmmo;
                host.Step(new CampaignInput { Buttons = CampaignButtons.AltAttack });
                host.Step(default);
                var file = new MphRecomp.Replay.ReplayFile { Settings = new MatchSettings() };
                using var ms = new System.IO.MemoryStream();
                file.Write(ms);
                ms.Position = 0;
                bool? recorded = MphRecomp.Replay.ReplayFile.Read(ms).Settings.HyperBall;
                Console.WriteLine($"[public] hyper ball {me.HostHyperBall}, bombs {bombs}->{me.HyperBallBombAmmo}, replay records {recorded}");
                bool ok = me.HostHyperBall && me.HyperBallBombAmmo == bombs && recorded == true;
                if (!ok)
                {
                    Console.WriteLine("[public] FAIL: expected the Hyper Ball, no bomb, and a replay that records it on");
                }
                return ok;
            }
            finally
            {
                MphRecomp.Config.RecompSettings.PublicBuild = saved;
            }
        }
    }
}
