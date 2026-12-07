using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.Holiday
{
    // HOLIDAY MODE's footsteps in the snow (owner 2026-12-06: "is there a snow specific footstep sound in mph and can we have
    // it on for when a player is on snow piles if its not already"): MPH's own snow steps (Terrain.Snow's WALK_SNOW1/2, what
    // its snowy floors play, from the ROM's terrain sound table) for a hunter walking on the ground snow. The ground snow
    // (HolidayGround's cover) is drawn only where it lies at least its Thin deep, so standing on the drawn sheet is standing
    // in real snow; bare floor, or holiday mode off, keeps the floor's own step. The snow is only drawn, so this changes only
    // which step is heard (PlayerEntity.HostStepTerrain): never the floor the game stands on, its random numbers or a replay.
    // Read only: the cover as RoomEntity's overlay hooks give it to the draw (HolidayGround.Overlay and its moving ones).
    public static class HolidaySteps
    {
        const float Cell = 1f; // the lookup grid's spacing (world units)
        const float Upright = 0.5f; // a snow triangle at least this upright (normal.y): the sheet's top, not a lip hanging off an edge
        // the snow's top against the feet: up to Lift + Depth x (1 + Drift) (~0.62) over the floor the feet stand on; a little
        // under them (a slope's sheet against the feet's height). Further: another floor's snow (a ledge above, a floor below)
        const float Over = 0.9f, Under = 0.3f;

        // a cover's top triangles in the world (9 floats each: a, b, c) and, per grid cell, the triangles over it
        sealed class Sheet
        {
            public readonly List<float> Tris;
            public Sheet(int floats) => Tris = new List<float>(floats); // (sized once: no regrowing copies of a big list)
            public readonly Dictionary<long, List<int>> Cells = new();
        }

        // each cover's sheet, read on a worker the first time a step asks (none heard as snow until it's there)
        static readonly Dictionary<Model, Task<Sheet>> _sheets = new(ReferenceEqualityComparer.Instance);
        static Scene? _scene;
        static int _roomId = -1;
        static float _nearest; // the last step's nearest snow top over or under the feet (NaN: none there; the dev log)

        // CampaignRenderer.ReloadAimFromSettings, beside HolidaySnow.Apply
        public static void Apply() => PlayerEntity.HostStepTerrain = StepTerrain;

        static Terrain? StepTerrain(PlayerEntity player, Scene scene, TerrainSfx sound)
        {
            if (!HolidaySnow.Enabled || scene.Room is not RoomEntity room)
            {
                return null;
            }
            if (scene != _scene || scene.RoomId != _roomId)
            {
                _scene = scene;
                _roomId = scene.RoomId;
                _sheets.Clear();
            }
            Vector3 feet = player.Position + new Vector3(0, Fixed.ToFloat(player.Values.MinPickupHeight), 0);
            bool snow = false;
            _nearest = float.NaN;
            if (RoomEntity.HostOverlay?.Invoke(room) is ModelInstance cover)
            {
                snow = OnSheet(cover.Model, feet);
            }
            if (!snow && RoomEntity.HostMovingOverlay?.Invoke(room) is (ModelInstance platform, Matrix4 move))
            {
                snow = OnSheet(platform.Model, Vector3.TransformPosition(feet, move.Inverted()));
            }
            if (!snow && RoomEntity.HostMovingOverlays?.Invoke(room) is IReadOnlyList<(ModelInstance Overlay, Matrix4 Move)> lifts)
            {
                for (int i = 0; i < lifts.Count && !snow; i++)
                {
                    snow = OnSheet(lifts[i].Overlay.Model, Vector3.TransformPosition(feet, lifts[i].Move.Inverted()));
                }
            }
            return snow ? Terrain.Snow : null;
        }

        // the sheet has a top triangle over (feet.x, feet.z) whose height is near the feet's (the cover's own space: rest place)
        static bool OnSheet(Model model, Vector3 feet)
        {
            if (!_sheets.TryGetValue(model, out Task<Sheet>? task))
            {
                int roomId = _roomId;
                task = Task.Run(() =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Sheet sheet = Read(model);
                    Console.WriteLine($"Holiday steps: room {roomId}'s snow read for footsteps, {sheet.Tris.Count / 9} top triangles in {sw.ElapsedMilliseconds} ms (worker)");
                    return sheet;
                });
                _sheets[model] = task;
            }
            if (!task.IsCompletedSuccessfully)
            {
                return false;
            }
            Sheet sheet = task.Result;
            if (!sheet.Cells.TryGetValue(Key((int)MathF.Floor(feet.X / Cell), (int)MathF.Floor(feet.Z / Cell)), out List<int>? list))
            {
                return false;
            }
            List<float> t = sheet.Tris;
            foreach (int i in list)
            {
                int o = i * 9;
                float ax = t[o], ay = t[o + 1], az = t[o + 2], bx = t[o + 3], by = t[o + 4], bz = t[o + 5];
                float cx = t[o + 6], cy = t[o + 7], cz = t[o + 8];
                // barycentric in the ground plane
                float det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
                if (MathF.Abs(det) < 1e-9f)
                {
                    continue;
                }
                float u = ((bz - cz) * (feet.X - cx) + (cx - bx) * (feet.Z - cz)) / det;
                float v = ((cz - az) * (feet.X - cx) + (ax - cx) * (feet.Z - cz)) / det;
                float w = 1 - u - v;
                if (u < -1e-4f || v < -1e-4f || w < -1e-4f)
                {
                    continue;
                }
                float top = u * ay + v * by + w * cy;
                if (float.IsNaN(_nearest) || MathF.Abs(top - feet.Y) < MathF.Abs(_nearest))
                {
                    _nearest = top - feet.Y;
                }
                if (top <= feet.Y + Over && top >= feet.Y - Under)
                {
                    return true;
                }
            }
            return false;
        }

        // the cover's display list (HolidayGround.Shape's: triangles of absolute VTX_16 vertices in room space over the room's
        // scale), its upright triangles binned by the grid cells their bounds touch
        static Sheet Read(Model model)
        {
            int vertices = 0;
            foreach (IReadOnlyList<RenderInstruction> list in model.RenderInstructionLists)
            {
                foreach (RenderInstruction ins in list)
                {
                    if (ins.Code == InstructionCode.VTX_16) vertices++;
                }
            }
            var sheet = new Sheet(vertices * 3);
            float scale = model.Scale.X;
            Span<Vector3> tri = stackalloc Vector3[3];
            int n = 0;
            foreach (IReadOnlyList<RenderInstruction> list in model.RenderInstructionLists)
            {
                foreach (RenderInstruction ins in list)
                {
                    if (ins.Code == InstructionCode.BEGIN_VTXS)
                    {
                        n = 0;
                        continue;
                    }
                    if (ins.Code != InstructionCode.VTX_16)
                    {
                        continue;
                    }
                    uint xy = ins.Arguments[0], z = ins.Arguments[1];
                    tri[n++] = new Vector3((short)(xy & 0xFFFF), (short)(xy >> 16), (short)(z & 0xFFFF)) * (scale / 4096f);
                    if (n < 3)
                    {
                        continue;
                    }
                    n = 0;
                    Vector3 normal = Vector3.Cross(tri[1] - tri[0], tri[2] - tri[0]);
                    float len = normal.Length;
                    if (len < 1e-9f || MathF.Abs(normal.Y) / len < Upright)
                    {
                        continue;
                    }
                    int index = sheet.Tris.Count / 9;
                    foreach (Vector3 p in tri)
                    {
                        sheet.Tris.Add(p.X);
                        sheet.Tris.Add(p.Y);
                        sheet.Tris.Add(p.Z);
                    }
                    int x0 = (int)MathF.Floor(MathF.Min(tri[0].X, MathF.Min(tri[1].X, tri[2].X)) / Cell);
                    int x1 = (int)MathF.Floor(MathF.Max(tri[0].X, MathF.Max(tri[1].X, tri[2].X)) / Cell);
                    int z0 = (int)MathF.Floor(MathF.Min(tri[0].Z, MathF.Min(tri[1].Z, tri[2].Z)) / Cell);
                    int z1 = (int)MathF.Floor(MathF.Max(tri[0].Z, MathF.Max(tri[1].Z, tri[2].Z)) / Cell);
                    for (int cx = x0; cx <= x1; cx++)
                    {
                        for (int cz = z0; cz <= z1; cz++)
                        {
                            long key = Key(cx, cz);
                            if (!sheet.Cells.TryGetValue(key, out List<int>? cell))
                            {
                                sheet.Cells[key] = cell = new List<int>(4);
                            }
                            cell.Add(index);
                        }
                    }
                }
            }
            return sheet;
        }

        static long Key(int x, int z) => ((long)x << 32) | (uint)z;
    }
}
