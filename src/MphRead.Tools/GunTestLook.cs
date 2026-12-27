using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Assets;
using MphRecomp.Campaign;
using MphRecomp.Framing;
using MphRecomp.Render;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -guntest look <gun dir> <out.png> [arena]: an imported cannon with the game's own rules, drawn with its real materials
    // where the app puts it (the placement of CampaignRenderer.PrimeGunPlace.cs) and in the lights the player stands in: at
    // rest, turned a quarter each time (the world reflection must move), and 0.1 s apart (the light strips must step).
    // GUNTEST_LOOK=old: as it was drawn before 2026-12-25; charge: the last two with the charge's light off, then on.
    internal static partial class GunTest
    {
        private static void LookSheet(string dir, string outPng, string arena)
        {
            W = 960;
            H = 540;
            HdGun gun = HdGun.Load(Path.Combine(dir, "gun.bin"));
            var vm = new GunViewmodel(gun);
            PrimeGunDriver driver = vm.Driver ?? throw new InvalidDataException($"{dir}: no game rules in this import");
            var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, arena, Hunter.Samus, 1);
            settings.Players[1].BotLevel = 0;
            using CampaignHost host = CampaignHost.StartMatch(settings, collectDrawItems: true, viewWidth: 1920, viewHeight: 1080);
            var input = new CampaignInput { SelectWeapon = BeamType.None };
            int alive = 0;
            for (int i = 0; i < 3000 && !host.Ended && alive < 60; i++)
            {
                host.Step(input);
                alive = host.Player.Health > 0 ? alive + 1 : 0;
            }
            PlayerEntity player = host.Player;
            Scene scene = host.Scene;
            Vector3 restMuzzle = vm.RestMuzzle();
            driver.PoseClips(gun.Prime!.Clips["base"][0], 0, null, 0);
            Matrix4 view = scene.ViewMatrix;
            Vector3 mphMuzzle = Vector3.TransformPosition(new Vector3(0, 0, Fixed.ToFloat(player.Values.MuzzleOffset)), player.GunDrawTransform * view);
            float depth = -mphMuzzle.Z / driver.RestMuzzleAhead(restMuzzle);
            Matrix4 proj = ViewFraming.VanillaProjection(scene.PerspectiveMatrix, driver.FovY, W / (float)H);
            LightInfo l = player.HostLights;
            Console.WriteLine($"  {arena}: lights {l.Light1Color} along {l.Light1Vector}, {l.Light2Color} along {l.Light2Vector}");
            Console.WriteLine($"  gun: V turned {gun.RetroV}; layers: " + String.Join("; ", GxJson.Read(Path.Combine(dir, "gun.gx.json"))
                .Select((m, i) => $"m{i} world {GunPrograms.WorldMask(m)} strip {m.Layers.Count(x => x?.Strip != null)}")));
            using var gx = new PcGx(gun, dir, W, H) { Lights = l };
            using var sheet = new Image<Rgba32>(W * 2, H * 3);
            using var row = new Image<Rgba32>(W, H);
            for (int i = 0; i < 6; i++)
            {
                Matrix4 v = Matrix4.CreateRotationY(i < 4 ? i * MathF.PI / 2 : 0) * view;
                double t = i < 4 ? 0 : (i - 3) * 0.1;
                if (Environment.GetEnvironmentVariable("GUNTEST_LOOK") == "charge" && i >= 4)
                {
                    t = 0;
                    if (i == 5 && PrimeGunEffects.Load(dir) is PrimeGunEffects fx)
                    {
                        for (int k = 0; k < 120; k++) fx.Advance(charging: true, shot: false);
                        bool lit = fx.Light(out Vector3 colour, out float atMetre);
                        gx.ChargeLight = new Vector4(driver.FxMatrix(vm.MuzzleBone, v, depth).Row3.Xyz, lit ? atMetre * depth * depth : 0);
                        gx.ChargeColour = colour;
                        Console.WriteLine($"  charge light: {lit}, colour {colour}, {atMetre} at a metre, charge {fx.ChargeFactor}");
                    }
                }
                gx.Render(vm, driver.ModelMatrix(v, depth), v, proj, new Vector3(1, 1, 1), t, row, 0, spec: true);
                for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) sheet[(i % 2) * W + x, (i / 2) * H + y] = row[x, y];
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPng))!);
            sheet.SaveAsPng(outPng);
            Console.WriteLine($"  {gx.OwnPrograms} of {gx.DrawnMaterials} materials on their own programs; wrote {outPng}");
        }

        // -guntest lookmove <gun dir> <out.png> [arena]: what the world reflection does in motion. Runs straight ahead on the
        // spot's own view and prints how far the shine map slides (texture widths a second, next to Prime's at its own top
        // speed), then draws 4 frames of the run 0.1 s apart (left) and 4 of a slow turn, 5 degrees apart (right).
        private static void LookMove(string dir, string outPng, string arena)
        {
            W = 640;
            H = 360;
            HdGun gun = HdGun.Load(Path.Combine(dir, "gun.bin"));
            var vm = new GunViewmodel(gun);
            PrimeGunDriver driver = vm.Driver ?? throw new InvalidDataException($"{dir}: no game rules in this import");
            var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, arena, Hunter.Samus, 1);
            settings.Players[1].BotLevel = 0;
            using CampaignHost host = CampaignHost.StartMatch(settings, collectDrawItems: true, viewWidth: 1920, viewHeight: 1080);
            var input = new CampaignInput { SelectWeapon = BeamType.None };
            int alive = 0;
            for (int i = 0; i < 3000 && !host.Ended && alive < 60; i++)
            {
                host.Step(input);
                alive = host.Player.Health > 0 ? alive + 1 : 0;
            }
            Scene scene = host.Scene;
            Vector3 restMuzzle = vm.RestMuzzle();
            driver.PoseClips(gun.Prime!.Clips["base"][0], 0, null, 0);
            using var gx = new PcGx(gun, dir, W, H);
            using var sheet = new Image<Rgba32>(W * 2, H * 4);
            using var row = new Image<Rgba32>(W, H);
            void Frame(Matrix4 view, int col, int line)
            {
                Vector3 mph = Vector3.TransformPosition(new Vector3(0, 0, Fixed.ToFloat(host.Player.Values.MuzzleOffset)), host.Player.GunDrawTransform * scene.ViewMatrix);
                float depth = -mph.Z / driver.RestMuzzleAhead(restMuzzle);
                Matrix4 proj = ViewFraming.VanillaProjection(scene.PerspectiveMatrix, driver.FovY, W / (float)H);
                gx.Lights = host.Player.HostLights;
                gx.Render(vm, driver.ModelMatrix(view, depth), view, proj, new Vector3(1, 1, 1), 0, row, 0, spec: true);
                for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) sheet[col * W + x, line * H + y] = row[x, y];
            }
            for (int i = 0; i < 4; i++) Frame(Matrix4.CreateRotationY(MathHelper.DegreesToRadians(5 * i)) * scene.ViewMatrix, 1, i);
            Vector3 last = host.Player.Position;
            float top = 0, sum = 0;
            int moving = 0, drawn = 0;
            for (int i = 0; i < 60 && !host.Ended; i++)
            {
                host.Step(new CampaignInput { SelectWeapon = BeamType.None, Move = new System.Numerics.Vector2(0, 1) });
                float v = (host.Player.Position - last).Length * 60 / GunPrograms.UnitsPerMetre;
                last = host.Player.Position;
                if (v > 1) { sum += v; moving++; }
                top = MathF.Max(top, v);
                if (i >= 12 && (i - 12) % 6 == 0 && drawn < 4) Frame(scene.ViewMatrix, 0, drawn++);
            }
            float mean = moving > 0 ? sum / moving : 0;
            Console.WriteLine($"  {arena}: run {mean:0.0} m/s on average, {top:0.0} at most (Prime's top speed 16.5); the shine slides {mean * 0.05f:0.00} / {top * 0.05f:0.00} widths a second (Prime {16.5f * 0.05f:0.00})");
            sheet.SaveAsPng(outPng);
        }

        // -guntest roomlight: the light every MPH room gives the player (its two lights' luma, summed) and what
        // GunRoomLight makes of it for a cannon, next to what Prime's own rooms give its cannon (GunRoomLight's constants)
        private static void RoomLightNumbers()
        {
            foreach (string game in new[] { "mp1", "mp2", "mp3" })
            {
                Console.WriteLine($" {game}, exposure in an MPH room {GunRoomLight.Exposure(null, game):0.00}");
                RoomLightNumbers(game);
            }
        }

        private static void RoomLightNumbers(string game)
        {
            static float Luma(Vector3 c) => c.X * 0.299f + c.Y * 0.587f + c.Z * 0.114f;
            static float At(List<float> v, float q) => v[(int)((v.Count - 1) * q)];
            var room = new List<float>();
            var amb = new List<float>();
            var lit = new List<float>();
            var gun = new GunRoomLight { Game = game };
            foreach (RoomMetadata m in Metadata.RoomList)
            {
                if (m.FirstHunt || m.Hybrid) continue;
                Vector3 a = m.Light1Color.AsVector3() * (255 / 31f), b = m.Light2Color.AsVector3() * (255 / 31f);
                gun.Set(new LightInfo(m.Light1Vector, a, m.Light2Vector, b), Matrix4.Identity);
                room.Add(Luma(a) + Luma(b));
                amb.Add(Luma(gun.Ambient));
                lit.Add(Luma(new Vector3(gun.Col[0], gun.Col[1], gun.Col[2])) + Luma(new Vector3(gun.Col[3], gun.Col[4], gun.Col[5])));
            }
            room.Sort(); amb.Sort(); lit.Sort();
            foreach (float q in new[] { 0.1f, 0.25f, 0.5f, 0.75f, 0.9f })
            {
                Console.WriteLine($"  {q:0.00}: room's lights {At(room, q):0.000}; the cannon's ambient {At(amb, q):0.000}, lights {At(lit, q):0.000}");
            }
            Console.WriteLine($"  {room.Count} rooms");
        }
    }
}
