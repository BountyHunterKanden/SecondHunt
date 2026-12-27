using System;
using System.Collections.Generic;
using System.Diagnostics;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;

namespace MphRead
{
    // -volttest: the click rate of the Volt Driver, Missile, Judicator and Magmaul (MphRead PlayerParalyzer.cs ClickPendingShot; owner 2026-12-20 "if you mouse
    // click really fast it fires kind of slow and if you click closer to the capped rate of fire then you actually fire fast").
    // Kanden with the Volt Driver in a real Combat Hall match, fire clicked every P frames (held half of it) for 20 s; shots
    // counted from GameState.ShotsFired. The cap is one shot every 10 frames (6 a second, shotCooldown 5 DS ticks).
    //   rate:    clicking at or faster than the cap fires at the cap; slower fires every click; the cart's rule (buffer off)
    //            is printed beside it (it dropped every click inside the cooldown)
    //   charge:  holding still charges: a press then a 40-frame hold fires the press shot and one charged shot on release
    //   held:    holding without releasing fires one shot, not a stream
    //   others:  Missile, Judicator, Magmaul (owner 12-20 "Yes, all three"): mashing fires at the cap, slower clicks every
    //            click, never fewer than the cart's rule; a whole-cooldown buffer is printed beside it (not used: shots up to
    //            650 ms late). `-volttest others` runs only these
    internal static class VoltClickTest
    {
        private const int Frames = 1200;
        private static string[] args0 = Array.Empty<string>();

        public static void Run(string[] args)
        {
            Trace.Listeners.Clear(); // MphRead's Debug.Asserts would end this Debug process (as ReplayTest)
            args0 = args;
            if (!ToolPaths.UseDesktopExtraction()) return;
            var errors = new List<string>();
            bool othersOnly = Array.IndexOf(args, "others") >= 0;
            try
            {
                if (!othersOnly) Rate(errors);
                PlayerEntity.HostClickBuffer = true;
                if (!othersOnly)
                {
                    Charge(errors);
                    Held(errors);
                }
                Stamp(errors);
                if (Array.IndexOf(args, "quick") < 0) Others(errors);
            }
            finally
            {
                PlayerEntity.HostClickBuffer = true;
                PlayerEntity.HostClickBufferFrames = 9;
            }
            foreach (string e in errors) Console.WriteLine("  FAIL " + e);
            Console.WriteLine(errors.Count == 0 ? "PASS volttest" : $"FAIL volttest ({errors.Count})");
        }

        private static CampaignHost Start(out PlayerEntity me) => Start(out me, BeamType.VoltDriver);

        // buffer: the match rule (Settings.ClickBuffer, MatchStart sets PlayerEntity.HostClickBuffer from it); false = the cart's
        private static CampaignHost Start(out PlayerEntity me, BeamType beam, bool buffer = true)
        {
            var s = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name, ClickBuffer = buffer ? null : false };
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player1" });
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Bot = true, BotLevel = 0 });
            CampaignHost host = CampaignHost.StartMatch(s);
            me = PlayerEntity.Players[0];
            for (int f = 0; f < 900; f++)
            {
                host.Step(default); // (spawned, past the spawn invulnerability)
            }
            me.HostPickUpWeapon(beam switch
            {
                BeamType.Judicator => ItemType.Judicator,
                BeamType.Magmaul => ItemType.Magmaul,
                _ => ItemType.AffinityWeapon // (Kanden: the Volt Driver; Missiles he has)
            });
            for (int f = 0; f < 120 && me.CurrentWeapon != beam; f++)
            {
                me.HostEquipWeapon(beam);
                host.Step(default);
            }
            for (int f = 0; f < 120; f++)
            {
                host.Step(default); // (the switch animation)
            }
            if (me.CurrentWeapon != beam)
            {
                throw new Exception($"{beam} not equipped ({me.CurrentWeapon}, affinity {me.AffinityBeam}, gun {me.GunAnimation}, health {me.Health})");
            }
            return host;
        }

        // shots fired while clicking every `period` frames, held for `hold`
        private static int Click(int period, int hold, bool buffer)
        {
            using CampaignHost host = Start(out PlayerEntity me, BeamType.VoltDriver, buffer);
            if (me.CurrentWeapon != BeamType.VoltDriver) throw new Exception($"Volt Driver not equipped ({me.CurrentWeapon})");
            int before = GameState.ShotsFired[0];
            for (int f = 0; f < Frames; f++)
            {
                me.Health = 150; // (the bot shoots back)
                me.HostRefillUa();
                host.Step(new CampaignInput { Buttons = f % period < hold ? CampaignButtons.Shoot : CampaignButtons.None });
            }
            return GameState.ShotsFired[0] - before;
        }

        private static readonly System.Reflection.FieldInfo AmmoField =
            typeof(PlayerEntity).GetField("_ammo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        // shots fired with `beam` clicked every `period` frames (held half of it); ammo topped up every frame
        private static int ClickWith(BeamType beam, int period, bool buffer, int window = 9)
        {
            PlayerEntity.HostClickBufferFrames = window;
            try
            {
                using CampaignHost host = Start(out PlayerEntity me, beam, buffer);
                int before = GameState.ShotsFired[0];
                for (int f = 0; f < Frames; f++)
                {
                    me.Health = 150;
                    me.HostRefillUa();
                    ((int[])AmmoField.GetValue(me)!)[1] = 50;
                    host.Step(new CampaignInput { Buttons = f % period < Math.Max(1, period / 2) ? CampaignButtons.Shoot : CampaignButtons.None });
                }
                return GameState.ShotsFired[0] - before;
            }
            finally
            {
                PlayerEntity.HostClickBuffer = true;
                PlayerEntity.HostClickBufferFrames = 9;
            }
        }

        private static void Others(List<string> errors)
        {
            foreach (BeamType beam in new[] { BeamType.Missile, BeamType.Judicator, BeamType.Magmaul })
            {
                int cooldown;
                using (CampaignHost probe = Start(out PlayerEntity p0, beam))
                {
                    cooldown = p0.EquipInfo.Weapon.ShotCooldown * 2;
                }
                Console.WriteLine($"[{beam}] cooldown {cooldown} frames, cap {60f / cooldown:0.0} shots/s");
                foreach (int period in new[] { 4, 6, 8, 9, 10, 15, 20, cooldown * 3 / 4, cooldown - 2, cooldown, cooldown + 5 })
                {
                    int now = ClickWith(beam, period, buffer: true);
                    int cart = ClickWith(beam, period, buffer: false);
                    int whole = ClickWith(beam, period, buffer: true, window: 999);
                    int clicks = (Frames + period - 1) / period;
                    int cap = Frames / cooldown;
                    Console.WriteLine($"  click every {period,2} frames ({60f / period,4:0.0}/s): now {now * 60f / Frames,4:0.00} shots/s, "
                        + $"cart's rule {cart * 60f / Frames,4:0.00}, whole-cooldown buffer {whole * 60f / Frames,4:0.00}, cap {Math.Min(clicks, cap) * 60f / Frames:0.00}");
                    if (now < cart) errors.Add($"{beam}: clicking every {period} frames fired fewer than the cart's rule ({now} < {cart})");
                    if (period <= 9 && Math.Abs(now - cap) > 1) errors.Add($"{beam}: mashing every {period} frames fired {now}, cap {cap}");
                    if (period >= cooldown && Math.Abs(now - clicks) > 1) errors.Add($"{beam}: clicking every {period} frames fired {now}, clicks {clicks}");
                }
            }
        }

        // the replay stamp: a match with the rule on saves format 129 (crates' rule on, the move play and goal reach off, as
        // MatchStart plays them) and reads it back on; with it off (an older replay saved again) 117, read back off
        // (RuleFormat: the hitboxes and the bots' pad landing move the whole block of numbers up by 48 or 96)
        internal static int RuleFormat(int format) => format < 129 ? format : 129 + (format - 129) % 48;

        private static void Stamp(List<string> errors)
        {
            foreach (bool? rule in new bool?[] { null, false })
            {
                var file = new MphRecomp.Replay.ReplayFile { Settings = MatchSettings.Quick(GameMode.Battle, MatchArenas.Find("Combat Hall")!.Name, Hunter.Kanden, 1, 0) };
                file.Settings.CrateHealthPending = true;
                file.Settings.ClickBuffer = rule;
                file.Settings.HyperBeam = false; // (as a public build: with it on the stamp is 135, -hyperbeamtest pool)
                using var stream = new System.IO.MemoryStream();
                file.Write(stream);
                int format = RuleFormat(BitConverter.ToUInt16(stream.ToArray(), 8));
                stream.Position = 0;
                MatchSettings back = MphRecomp.Replay.ReplayFile.Read(stream).Settings;
                int want = rule == false ? 117 : 129;
                Console.WriteLine($"[stamp] click buffer {(rule ?? true ? "on" : "off")}: format {format}, read back {((back.ClickBuffer ?? true) ? "on" : "off")}");
                if (format != want || (back.ClickBuffer ?? true) != (rule ?? true))
                {
                    errors.Add($"stamp: click buffer {rule}: format {format} (want {want}), read back {back.ClickBuffer}");
                }
            }
        }

        private static void Rate(List<string> errors)
        {
            foreach (int period in Array.IndexOf(args0, "quick") >= 0 ? new[] { 8 } : new[] { 2, 4, 6, 7, 8, 9, 10, 11, 12, 15, 20 })
            {
                int hold = Math.Max(1, period / 2);
                int now = Click(period, hold, buffer: true);
                int cart = Click(period, hold, buffer: false);
                int clicks = (Frames + period - 1) / period;
                // the cap: one shot every 10 frames; a slower click fires every click
                int expected = period >= 10 ? clicks : Frames / 10;
                Console.WriteLine($"[rate] click every {period,2} frames ({60f / period,4:0.0}/s): now {now,3} shots "
                    + $"({now * 60f / Frames,4:0.0}/s), cart's rule {cart,3} ({cart * 60f / Frames,4:0.0}/s), expected ~{expected}");
                if (Math.Abs(now - expected) > 1) errors.Add($"rate: clicking every {period} frames fired {now}, expected {expected}");
                if (now < cart) errors.Add($"rate: clicking every {period} frames fired fewer than the cart's rule ({now} < {cart})");
            }
        }

        private static void Charge(List<string> errors)
        {
            using CampaignHost host = Start(out PlayerEntity me);
            int before = GameState.ShotsFired[0];
            bool charged = false;
            for (int f = 0; f < 120; f++)
            {
                me.Health = 150;
                me.HostRefillUa();
                if (f == 40 && me.EquipInfo.ChargeLevel >= me.EquipInfo.Weapon.MinCharge * 2) charged = true;
                host.Step(new CampaignInput { Buttons = f <= 40 ? CampaignButtons.Shoot : CampaignButtons.None });
            }
            int shots = GameState.ShotsFired[0] - before;
            Console.WriteLine($"[charge] press + 40-frame hold: {shots} shots, charged at release {charged}");
            if (shots != 2 || !charged) errors.Add($"charge: press + hold fired {shots} (charged {charged}), expected the press shot and a charged shot");
            // a click inside the cooldown, then held into a charge: the buffered shot, then the charge starts over
            before = GameState.ShotsFired[0];
            for (int f = 0; f < 120; f++)
            {
                me.Health = 150;
                me.HostRefillUa();
                host.Step(new CampaignInput { Buttons = f == 0 || f >= 5 && f <= 50 ? CampaignButtons.Shoot : CampaignButtons.None });
            }
            shots = GameState.ShotsFired[0] - before;
            Console.WriteLine($"[charge] click, then a click 5 frames later held 45 frames: {shots} shots");
            if (shots != 3) errors.Add($"charge: click + buffered click held into a charge fired {shots}, expected 3");
        }

        private static void Held(List<string> errors)
        {
            using CampaignHost host = Start(out PlayerEntity me);
            int before = GameState.ShotsFired[0];
            for (int f = 0; f < 25; f++)
            {
                me.Health = 150;
                me.HostRefillUa();
                host.Step(new CampaignInput { Buttons = CampaignButtons.Shoot });
            }
            int shots = GameState.ShotsFired[0] - before;
            Console.WriteLine($"[held] fire held 25 frames: {shots} shots");
            if (shots != 1) errors.Add($"held: holding fired {shots}, expected 1");
            for (int f = 0; f < 30; f++) host.Step(default);
        }
    }
}
