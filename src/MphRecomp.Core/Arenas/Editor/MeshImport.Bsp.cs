using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E8 Quake .bsp (docs/MAP_EDITOR.md section 4): a compiled Quake level, for the maps whose .map source isn't to be had.
    // Quake 1 (BSP29, BSP2), Half-Life (BSP30), Quake 2 (IBSP 38) and Quake 3 / Return to Castle Wolfenstein / Enemy
    // Territory (IBSP 46 / 47). The faces are the compiler's (hidden faces already gone), Quake 3's curved patches are
    // cut into triangles; clip brushes, which have no faces in a .bsp, are rebuilt from their planes as invisible walls.
    // Pieces and materials as for a .map: "world" plus one per brush entity, liquids, sky and nodraw as the .map has them,
    // trigger_* and the doors / lifts that become markers (MeshImport.QuakeThings) left out of the mesh.
    public static partial class MeshImport
    {
        static void QuakeBsp(string path, List<(string, string, List<Vector3>)> raw)
        {
            byte[] b = File.ReadAllBytes(path);
            try
            {
                QuakeBsp(b, raw, Path.GetDirectoryName(path) ?? ".");
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
                throw new InvalidDataException("Quake .bsp: the file is cut short or damaged");
            }
        }

        static void QuakeBsp(byte[] b, List<(string, string, List<Vector3>)> raw, string dir)
        {
            if (b.Length < 8) throw new InvalidDataException("Quake .bsp: the file is too short");
            int I32(int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o, 4));
            float F32(int o) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o, 4));
            int U16(int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o, 2));
            int I16(int o) => BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(o, 2));
            Vector3d V3(int o) => new Vector3d(F32(o), F32(o + 4), F32(o + 8));
            string Str(int o, int max)
            {
                int end = Array.IndexOf(b, (byte)0, o, max);
                return Encoding.ASCII.GetString(b, o, (end < 0 ? o + max : end) - o);
            }
            string magic = Encoding.ASCII.GetString(b, 0, 4);
            int version = I32(4);
            int lumps;
            string kind;
            if (magic == "IBSP" && version == 38) (lumps, kind) = (8, "q2");
            else if (magic == "IBSP" && version is 46 or 47) (lumps, kind) = (8, "q3");
            else if (magic == "BSP2") (lumps, kind) = (4, "bsp2");
            else if (I32(0) is 29 or 30) (lumps, kind) = (4, "q1");
            else if (magic == "2PSB") throw new InvalidDataException("Quake .bsp: 2PSB (the early BSP2) isn't read; recompile the map as BSP2");
            else if (magic is "RBSP" or "FBSP") throw new InvalidDataException("Quake .bsp: Jedi Academy / Soldier of Fortune 2 maps (RBSP) aren't read");
            else if (magic == "VBSP") throw new InvalidDataException("Quake .bsp: Source engine maps (VBSP) aren't read");
            else throw new InvalidDataException("Quake .bsp: not a Quake, Half-Life, Quake 2 or Quake 3 map");
            (int Ofs, int Len) Lump(int i)
            {
                int ofs = I32(lumps + i * 8), len = I32(lumps + i * 8 + 4);
                if (ofs < 0 || len < 0 || ofs + len > b.Length) throw new InvalidDataException("Quake .bsp: a lump runs off the end of the file");
                return (ofs, len);
            }

            // the entities: brush entities name their model "*n" (worldspawn is model 0)
            (int eo, int el) = Lump(0);
            List<QuakeEnt> ents = BspEntities(Encoding.ASCII.GetString(b, eo, el).TrimEnd('\0'));
            // Half-Life: the .wad files the textures kept outside the map are in (worldspawn "wad", ; separated paths)
            if (ents.FirstOrDefault(e => e.Class == "worldspawn")?.Keys.GetValueOrDefault("wad") is string wads)
                _qWadNames.AddRange(wads.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var groups = new Dictionary<(string, string, string?), List<Vector3>>();
            var kinds = new Dictionary<string, int>();
            // 9.3 T2: a face with a picture carries its corners' texture coordinates (MeshImport.Quake.cs)
            void Emit(string obj, string mat, Vector3d a, Vector3d c, Vector3d d, Vector3d off, string? image = null, Vector2 ua = default, Vector2 uc = default, Vector2 ud = default)
            {
                if (!groups.TryGetValue((obj, mat, image), out List<Vector3>? list))
                {
                    groups[(obj, mat, image)] = list = new List<Vector3>();
                    raw.Add((obj, mat, list));
                    if (image != null) Ex(list).Image = image;
                }
                list.Add(H(a + off));
                list.Add(H(c + off));
                list.Add(H(d + off));
                if (image != null)
                {
                    List<Vector2> uv = Extras[list].Uv;
                    uv.Add(ua);
                    uv.Add(uc);
                    uv.Add(ud);
                }
            }
            void EmitPoly(string obj, string mat, List<Vector3d> poly, Vector3d off, string? image = null, Func<Vector3d, Vector2>? uv = null)
            {
                for (int i = 1; i + 1 < poly.Count; i++)
                {
                    if (image != null && uv != null) Emit(obj, mat, poly[0], poly[i], poly[i + 1], off, image, uv(poly[0]), uv(poly[i]), uv(poly[i + 1]));
                    else Emit(obj, mat, poly[0], poly[i], poly[i + 1], off);
                }
            }

            // which entity each model is, its piece name, and whether its faces are kept
            int models = kind switch { "q2" => Lump(13).Len / 48, "q3" => Lump(7).Len / 40, _ => Lump(14).Len / 64 };
            var owner = new (QuakeEnt? Ent, string? Obj, bool Keep, Vector3d Off)[models];
            if (models > 0) owner[0] = (ents.FirstOrDefault(e => e.Class == "worldspawn"), "world", true, Vector3d.Zero);
            foreach (QuakeEnt e in ents)
            {
                if (!e.Keys.TryGetValue("model", out string? mk) || !mk.StartsWith('*') || !int.TryParse(mk[1..], out int mi)
                    || mi <= 0 || mi >= models) continue;
                string cls = e.Class;
                Vector3d off = Origin(e) ?? Vector3d.Zero;
                bool keep = !cls.StartsWith("trigger_") && !QuakeReplaced(cls);
                string obj = $"{cls} #{(kinds[cls] = kinds.GetValueOrDefault(cls) + 1)}";
                owner[mi] = (e, obj, keep, off);
                // the box round the model, for the entity's marker (Quake 1's boxes are a unit bigger all round)
                int mo = kind switch { "q2" => Lump(13).Ofs + mi * 48, "q3" => Lump(7).Ofs + mi * 40, _ => Lump(14).Ofs + mi * 64 };
                Vector3d pad = kind is "q1" or "bsp2" ? new Vector3d(1) : Vector3d.Zero;
                e.Add(V3(mo) + pad + off);
                e.Add(V3(mo + 12) - pad + off);
            }

            if (kind == "q3")
            {
                Q3Faces();
            }
            else
            {
                QFaces();
            }
            QuakeThings(ents, raw);

            // ---- Quake 1 / Half-Life / Quake 2: polygon faces round their edges ----
            void QFaces()
            {
                bool q2 = kind == "q2", bsp2 = kind == "bsp2";
                (int planes, _) = Lump(1);
                (int verts, int vertsLen) = Lump(q2 ? 2 : 3);
                (int texinfo, int texinfoLen) = Lump(q2 ? 5 : 6);
                (int faces, int facesLen) = Lump(q2 ? 6 : 7);
                (int edges, _) = Lump(q2 ? 11 : 12);
                (int surfedges, _) = Lump(q2 ? 12 : 13);
                (int model, _) = Lump(q2 ? 13 : 14);
                int faceSize = bsp2 ? 28 : 20, edgeSize = bsp2 ? 8 : 4, texSize = q2 ? 76 : 40, modelSize = q2 ? 48 : 64;
                int faceCount = facesLen / faceSize, vertCount = vertsLen / 12, texCount = texinfoLen / texSize;
                // the textures' names: Quake 1's in the miptex lump, Quake 2's in the texinfo itself
                var names = new string[texCount];
                var flags = new int[texCount];
                // 9.3 T2: each texinfo's picture and its s / t axes (texels: s = dot(p, S.xyz) + S.w)
                var pics = new (string? Key, int W, int H)[texCount];
                var axes = new (Vector4d S, Vector4d T)[texCount];
                var mipPics = new Dictionary<int, (string? Key, int W, int H)>();
                (int mip, int mipLen) = q2 ? (0, 0) : Lump(2);
                int mipCount = !q2 && mipLen >= 4 ? I32(mip) : 0;
                for (int t = 0; t < texCount; t++)
                {
                    int o = texinfo + t * texSize;
                    axes[t] = (new Vector4d(F32(o), F32(o + 4), F32(o + 8), F32(o + 12)), new Vector4d(F32(o + 16), F32(o + 20), F32(o + 24), F32(o + 28)));
                    if (q2)
                    {
                        flags[t] = I32(o + 32);
                        names[t] = Str(o + 40, 32);
                        if ((flags[t] & 0x84) == 0) pics[t] = QuakeTexture(dir, names[t]);   // not sky or NODRAW
                    }
                    else
                    {
                        int m = I32(o + 32);
                        int mo = m >= 0 && m < mipCount ? I32(mip + 4 + m * 4) : -1;
                        names[t] = mo >= 0 && mo + 16 <= mipLen ? Str(mip + mo, 16) : "";
                        if (mo < 0 || mo + 40 > mipLen || names[t].StartsWith("sky", StringComparison.OrdinalIgnoreCase) || QuakeMaterial(names[t]) is not string qm || qm.Contains("invisible")) continue;
                        if (!mipPics.TryGetValue(m, out var pic))
                        {
                            bool outside = I32(mip + mo + 24) == 0;   // Half-Life: kept in a .wad
                            pic = outside ? QuakeTexture(dir, names[t])
                                : (QuakeMiptex(b, mip + mo, mipLen - mo, kind == "q1" && I32(0) == 30, names[t], dir), I32(mip + mo + 16), I32(mip + mo + 20));
                            if (pic.Key == null) pic = (null, 0, 0);
                            mipPics[m] = pic;
                        }
                        pics[t] = pic;
                    }
                }
                for (int mi = 0; mi < owner.Length; mi++)
                {
                    (QuakeEnt? ent, string? obj, bool keep, Vector3d off) = owner[mi];
                    if (!keep || obj == null) continue;
                    bool noclip = ent?.Class == "func_illusionary";
                    int mo = model + mi * modelSize;
                    int first = I32(mo + (q2 ? 40 : 56)), count = I32(mo + (q2 ? 44 : 60));
                    for (int f = first; f < first + count; f++)
                    {
                        if (f < 0 || f >= faceCount) throw new InvalidDataException("Quake .bsp: a model's faces run off the face list");
                        int fo = faces + f * faceSize;
                        int plane = bsp2 ? I32(fo) : U16(fo);
                        bool back = (bsp2 ? I32(fo + 4) : I16(fo + 2)) != 0;
                        int firstEdge = I32(fo + (bsp2 ? 8 : 4)), edgeCount = bsp2 ? I32(fo + 12) : I16(fo + 8);
                        int tex = bsp2 ? I32(fo + 16) : I16(fo + 10);
                        if (tex < 0 || tex >= texCount || edgeCount < 3) continue;
                        string name = names[tex];
                        if (q2)
                        {
                            int fl = flags[tex];
                            if ((fl & 0x80) != 0) continue;   // NODRAW
                            if ((fl & 4) != 0) name = "sky";
                            else if ((fl & 8) != 0) name = "*" + name[(name.LastIndexOf('/') + 1)..];   // WARP: a liquid
                        }
                        string? mat = QuakeMaterial(name);
                        if (mat == null) continue;
                        if (noclip && !mat.Contains("invisible")) mat += " (noclip)";
                        var poly = new List<Vector3d>(edgeCount);
                        for (int k = 0; k < edgeCount; k++)
                        {
                            int se = I32(surfedges + (firstEdge + k) * 4);
                            int eo2 = edges + Math.Abs(se) * edgeSize;
                            int v = bsp2 ? I32(eo2 + (se >= 0 ? 0 : 4)) : U16(eo2 + (se >= 0 ? 0 : 2));
                            if (v < 0 || v >= vertCount) throw new InvalidDataException("Quake .bsp: an edge names a corner that isn't there");
                            poly.Add(V3(verts + v * 12));
                        }
                        // the corners go round clockwise seen from the front in Quake; turn them to face the plane's side
                        Vector3d n = V3(planes + plane * 20) * (back ? -1 : 1);
                        if (Vector3d.Dot(PolyNormal(poly), n) < 0) poly.Reverse();
                        (string? key, int tw, int th) = pics[tex];
                        if (key != null && tw > 0 && th > 0)
                        {
                            (Vector4d sa, Vector4d ta) = axes[tex];
                            EmitPoly(obj, mat, poly, off, key, p => new Vector2((float)((Vector3d.Dot(p, sa.Xyz) + sa.W) / tw), (float)((Vector3d.Dot(p, ta.Xyz) + ta.W) / th)));
                        }
                        else EmitPoly(obj, mat, poly, off);
                    }
                }
                if (q2) ClipBrushes(Lump(14), Lump(15), 12, 4, (o) => (I32(o), I32(o + 4), I32(o + 8)), (o) => U16(o), 0x10000, 1);
            }

            // ---- Quake 3: triangle lists and curved patches ----
            void Q3Faces()
            {
                (int shaders, int shadersLen) = Lump(1);
                (int model, _) = Lump(7);
                (int verts, int vertsLen) = Lump(10);
                (int index, int indexLen) = Lump(11);
                (int surfs, int surfsLen) = Lump(13);
                int shaderCount = shadersLen / 72, vertCount = vertsLen / 44, indexCount = indexLen / 4, surfCount = surfsLen / 104;
                Vector3d P(int v) => v >= 0 && v < vertCount ? V3(verts + v * 44) : throw new InvalidDataException("Quake .bsp: a surface names a corner that isn't there");
                Vector3d N(int v) => V3(verts + v * 44 + 28);
                Vector2 St(int v) => new Vector2(F32(verts + v * 44 + 12), F32(verts + v * 44 + 16));   // already in repeats, t down
                var shaderPics = new Dictionary<int, string?>();
                for (int mi = 0; mi < owner.Length; mi++)
                {
                    (QuakeEnt? ent, string? obj, bool keep, Vector3d off) = owner[mi];
                    if (!keep || obj == null) continue;
                    bool noclipEnt = ent?.Class == "func_illusionary";
                    int mo = model + mi * 40;
                    int first = I32(mo + 24), count = I32(mo + 28);
                    for (int s = first; s < first + count; s++)
                    {
                        if (s < 0 || s >= surfCount) throw new InvalidDataException("Quake .bsp: a model's surfaces run off the list");
                        int so = surfs + s * 104;
                        int shader = I32(so), type = I32(so + 8);
                        if (shader < 0 || shader >= shaderCount || type is not (1 or 2 or 3)) continue;
                        int sflags = I32(shaders + shader * 72 + 64), contents = I32(shaders + shader * 72 + 68);
                        string name = Str(shaders + shader * 72, 64);
                        if ((sflags & 0x80) != 0 || (contents & 64) != 0) continue;   // NODRAW, fog
                        string? mat = (sflags & 4) != 0 ? QuakeMaterial("sky") : QuakeMaterial(name);
                        if (mat == null) continue;
                        if ((contents & 8) != 0) mat += " (lava)";
                        else if ((contents & 16) != 0) mat += " (acid)";
                        else if ((contents & 32) != 0) mat += " (water)";
                        else if (((sflags & 0x4000) != 0 || noclipEnt) && !mat.Contains("invisible")) mat += " (noclip)";
                        int fv = I32(so + 12), nv = I32(so + 16);
                        if (!shaderPics.TryGetValue(shader, out string? pic))
                            shaderPics[shader] = pic = (sflags & 4) != 0 || mat.Contains("invisible") ? null : QuakeTexture(dir, name).Key;
                        if (type == 2)
                        {
                            int w = I32(so + 96), h = I32(so + 100);
                            if (w < 3 || h < 3 || w % 2 == 0 || h % 2 == 0 || w * h > nv) continue;
                            Patch(obj, mat, fv, w, h, off, pic);
                            continue;
                        }
                        int fi = I32(so + 20), ni = I32(so + 24);
                        if (fi < 0 || ni < 0 || fi + ni > indexCount) throw new InvalidDataException("Quake .bsp: a surface's corners run off the list");
                        for (int i = 0; i + 2 < ni; i += 3)
                        {
                            int a = fv + I32(index + (fi + i) * 4), c = fv + I32(index + (fi + i + 1) * 4), d = fv + I32(index + (fi + i + 2) * 4);
                            Vector3d pa = P(a), pc = P(c), pd = P(d);
                            // Quake 3 winds its triangles clockwise; the corners' normals say which way is the front
                            if (Vector3d.Dot(Vector3d.Cross(pc - pa, pd - pa), N(a) + N(c) + N(d)) < 0) { (pc, pd) = (pd, pc); (c, d) = (d, c); }
                            if (pic != null) Emit(obj, mat, pa, pc, pd, off, pic, St(a), St(c), St(d));
                            else Emit(obj, mat, pa, pc, pd, off);
                        }
                    }
                }
                ClipBrushes(Lump(8), Lump(9), 12, 8, (o) => (I32(o), I32(o + 4), I32(o + 8)), (o) => I32(o), 0x10000, 1);

                // a patch: a grid of control points, cut into 3 x 3 Bezier pieces, each into 4 x 4 quads
                void Patch(string obj, string mat, int fv, int w, int h, Vector3d off, string? pic)
                {
                    const int Steps = 4;
                    for (int py = 0; py + 2 < h; py += 2)
                    {
                        for (int px = 0; px + 2 < w; px += 2)
                        {
                            var grid = new Vector3d[Steps + 1, Steps + 1];
                            var norm = new Vector3d[Steps + 1, Steps + 1];
                            var st = new Vector2[Steps + 1, Steps + 1];
                            for (int j = 0; j <= Steps; j++)
                            {
                                for (int i = 0; i <= Steps; i++)
                                {
                                    double u = i / (double)Steps, v = j / (double)Steps;
                                    double[] bu = { (1 - u) * (1 - u), 2 * u * (1 - u), u * u }, bv = { (1 - v) * (1 - v), 2 * v * (1 - v), v * v };
                                    Vector3d p = default, n = default;
                                    Vector2 t = default;
                                    for (int r = 0; r < 3; r++)
                                    {
                                        for (int q = 0; q < 3; q++)
                                        {
                                            int c = fv + (py + r) * w + px + q;
                                            p += P(c) * (bu[q] * bv[r]);
                                            n += N(c) * (bu[q] * bv[r]);
                                            t += St(c) * (float)(bu[q] * bv[r]);
                                        }
                                    }
                                    (grid[i, j], norm[i, j], st[i, j]) = (p, n, t);
                                }
                            }
                            for (int j = 0; j < Steps; j++)
                            {
                                for (int i = 0; i < Steps; i++)
                                {
                                    Tri(grid[i, j], grid[i + 1, j], grid[i + 1, j + 1], norm[i, j] + norm[i + 1, j + 1], st[i, j], st[i + 1, j], st[i + 1, j + 1]);
                                    Tri(grid[i, j], grid[i + 1, j + 1], grid[i, j + 1], norm[i, j] + norm[i + 1, j + 1], st[i, j], st[i + 1, j + 1], st[i, j + 1]);
                                }
                            }
                        }
                    }
                    void Tri(Vector3d a, Vector3d c, Vector3d d, Vector3d n, Vector2 ta, Vector2 tc, Vector2 td)
                    {
                        Vector3d x = Vector3d.Cross(c - a, d - a);
                        if (x.LengthSquared < 1e-8) return;
                        if (Vector3d.Dot(x, n) < 0) { (c, d) = (d, c); (tc, td) = (td, tc); }
                        if (pic != null) Emit(obj, mat, a, c, d, off, pic, ta, tc, td);
                        else Emit(obj, mat, a, c, d, off);
                    }
                }
            }

            // the world's player-clip brushes (solid to players, not drawn: no faces in the .bsp), rebuilt from their planes
            // as invisible walls. Quake 2 and 3 alike: a brush = first side, side count, contents (Quake 3: its shader's)
            void ClipBrushes((int Ofs, int Len) brushLump, (int Ofs, int Len) sideLump, int brushSize, int sideSize,
                Func<int, (int, int, int)> brush, Func<int, int> sidePlane, int clipBit, int solidBit)
            {
                (int planes, int planesLen) = Lump(kind == "q3" ? 2 : 1);
                int planeSize = kind == "q3" ? 16 : 20, planeCount = planesLen / planeSize, sideCount = sideLump.Len / sideSize;
                int first = 0, count = brushLump.Len / brushSize;
                if (kind == "q3")
                {
                    // only model 0's (the world's) brushes
                    (int model, _) = Lump(7);
                    (first, count) = (I32(model + 32), I32(model + 36));
                }
                (int shaders, int shadersLen) = kind == "q3" ? Lump(1) : (0, 0);
                for (int i = first; i < first + count && i < brushLump.Len / brushSize; i++)
                {
                    (int side, int sides, int contents) = brush(brushLump.Ofs + i * brushSize);
                    if (kind == "q3") contents = contents >= 0 && contents < shadersLen / 72 ? I32(shaders + contents * 72 + 68) : 0;
                    if ((contents & clipBit) == 0 || (contents & solidBit) != 0 || side < 0 || sides < 4 || side + sides > sideCount) continue;
                    var faces = new List<(Vector3d N, double D, string Tex)>();
                    for (int k = 0; k < sides; k++)
                    {
                        int p = sidePlane(sideLump.Ofs + (side + k) * sideSize);
                        if (p < 0 || p >= planeCount) continue;
                        int po = planes + p * planeSize;
                        faces.Add((V3(po), F32(po + 12), "clip"));
                    }
                    foreach ((List<Vector3d> poly, string tex) in BrushFaces(faces, 1))
                    {
                        EmitPoly("world", QuakeMaterial(tex)!, poly, Vector3d.Zero);
                    }
                }
            }
        }

        // a polygon's normal (Newell's), not unit length
        static Vector3d PolyNormal(List<Vector3d> poly)
        {
            Vector3d n = default;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector3d a = poly[i], c = poly[(i + 1) % poly.Count];
                n += new Vector3d((a.Y - c.Y) * (a.Z + c.Z), (a.Z - c.Z) * (a.X + c.X), (a.X - c.X) * (a.Y + c.Y));
            }
            return n;
        }

        // a .bsp's entity text: { "key" "value" ... } blocks
        static List<QuakeEnt> BspEntities(string text)
        {
            var ents = new List<QuakeEnt>();
            List<(string Text, bool Quoted)> tok = QuakeTokens(text);
            Dictionary<string, string>? keys = null;
            for (int i = 0; i < tok.Count; i++)
            {
                (string t, bool quoted) = tok[i];
                if (!quoted && t == "{") keys = new Dictionary<string, string>();
                else if (!quoted && t == "}" && keys != null)
                {
                    ents.Add(new QuakeEnt(keys));
                    keys = null;
                }
                else if (quoted && keys != null && i + 1 < tok.Count)
                {
                    keys[t] = tok[++i].Text;
                }
            }
            return ents;
        }
    }
}
