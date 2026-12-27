using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MphRead;
using MphRead.Formats;

namespace MphRecomp.Render
{
    // Decodes one mesh's DS display list into a flat triangle list, reproducing MphRead's Scene.DoDlist exactly --
    // the GL immediate-mode state machine it drives (current colour / normal / texcoord / matrix id carried from
    // vertex to vertex; quads and strips expanded with GL's winding) -- so a GLES host can draw MphRead's RenderItems
    // with MphRead's own shader semantics. Per vertex (Stride floats):
    //   pos.xyz, normal.xyz, color.rgba, uv.st, matrix-stack index
    // color.a: 1 = COLOR command, 0 = DIF_AMB (diffuse smuggled in the colour, as MphRead does), 2 = no colour
    // command yet -> the shader uses the item's material diffuse (MphRead calls GL.Color3(item.Diffuse) before
    // each CallList).
    public static class DsDisplayList
    {
        public const int Stride = 13;
        public const float MaterialColor = 2f;

        // recomp: edges = each polygon's outline as line pairs (GL_LINES) instead of triangles: what the DS draws for a
        // wireframe polygon (polygon alpha 0, MPH's Material.Wireframe), e.g. First Hunt's Regulator tunnel. Quads keep
        // their four sides (no diagonal); every polygon of a strip has its own outline, as on the DS.
        public static float[] Decode(Model model, Mesh mesh, bool isRoom, bool edges = false)
        {
            Material material = model.Materials[mesh.MaterialId];
            int textureWidth = 0, textureHeight = 0;
            if (material.TextureId != -1)
            {
                Texture texture = model.Recolors[0].Textures[material.TextureId];
                textureWidth = texture.Width;
                textureHeight = texture.Height;
            }
            bool texgen = material.TexgenMode == TexgenMode.Normal;
            IReadOnlyList<RenderInstruction> list = model.RenderInstructionLists[mesh.DlistId];

            var output = new float[CountVertices(list, edges) * Stride];
            Span<Vertex> all = MemoryMarshal.Cast<float, Vertex>(output.AsSpan());
            int done = 0;
            Vertex[] prim = _prim ??= new Vertex[256];
            int n = 0;
            int primType = -1;
            Vertex v = default; // the state every vertex command takes a copy of
            v.Nz = 1; // GL's initial normal
            v.R = v.G = v.B = 1;
            v.A = MaterialColor;
            v.S = v.T = texgen ? 0.5f : 0f;

            static int Sign10(uint v) => (v & 0x200) != 0 ? (int)(v | 0xFFFFFC00) : (int)v;
            static int Sign16(uint v) => (v & 0x8000) != 0 ? (int)(v | 0xFFFF0000) : (int)v;

            for (int i = 0; i < list.Count; i++)
            {
                RenderInstruction ins = list[i];
                switch (ins.Code)
                {
                case InstructionCode.BEGIN_VTXS:
                    if (primType != -1)
                    {
                        done = EndPrimitive(all, done, prim, n, primType, edges);
                        n = 0;
                    }
                    primType = (int)ins.Arguments[0];
                    if (primType > 3)
                    {
                        throw new ProgramException("Invalid geometry type");
                    }
                    break;
                case InstructionCode.END_VTXS:
                    done = EndPrimitive(all, done, prim, n, primType, edges);
                    n = 0;
                    primType = -1;
                    break;
                case InstructionCode.COLOR:
                {
                    uint rgb = ins.Arguments[0];
                    v.R = ((rgb >> 0) & 0x1F) / 31f;
                    v.G = ((rgb >> 5) & 0x1F) / 31f;
                    v.B = ((rgb >> 10) & 0x1F) / 31f;
                    v.A = 1;
                    break;
                }
                case InstructionCode.DIF_AMB:
                {
                    uint rgb = ins.Arguments[0];
                    v.R = ((rgb >> 0) & 0x1F) / 31f;
                    v.G = ((rgb >> 5) & 0x1F) / 31f;
                    v.B = ((rgb >> 10) & 0x1F) / 31f;
                    v.A = 0;
                    break;
                }
                case InstructionCode.NORMAL:
                {
                    uint xyz = ins.Arguments[0];
                    v.Nx = Sign10(xyz & 0x3FF) / 512f;
                    v.Ny = Sign10((xyz >> 10) & 0x3FF) / 512f;
                    v.Nz = Sign10((xyz >> 20) & 0x3FF) / 512f;
                    break;
                }
                case InstructionCode.TEXCOORD:
                {
                    uint st = ins.Arguments[0];
                    if (textureWidth > 0 && textureHeight > 0)
                    {
                        v.S = Sign16(st & 0xFFFF) / 16f / textureWidth;
                        v.T = Sign16((st >> 16) & 0xFFFF) / 16f / textureHeight;
                    }
                    break;
                }
                case InstructionCode.VTX_16:
                {
                    uint xy = ins.Arguments[0];
                    v.X = Fixed.ToFloat(Sign16(xy & 0xFFFF));
                    v.Y = Fixed.ToFloat(Sign16((xy >> 16) & 0xFFFF));
                    v.Z = Fixed.ToFloat(Sign16(ins.Arguments[1] & 0xFFFF));
                    if (n == prim.Length) prim = Grow(prim);
                    prim[n++] = v;
                    break;
                }
                case InstructionCode.VTX_10:
                {
                    uint xyz = ins.Arguments[0];
                    v.X = Sign10(xyz & 0x3FF) / 64f;
                    v.Y = Sign10((xyz >> 10) & 0x3FF) / 64f;
                    v.Z = Sign10((xyz >> 20) & 0x3FF) / 64f;
                    if (n == prim.Length) prim = Grow(prim);
                    prim[n++] = v;
                    break;
                }
                case InstructionCode.VTX_XY:
                {
                    uint xy = ins.Arguments[0];
                    v.X = Fixed.ToFloat(Sign16(xy & 0xFFFF));
                    v.Y = Fixed.ToFloat(Sign16((xy >> 16) & 0xFFFF));
                    if (n == prim.Length) prim = Grow(prim);
                    prim[n++] = v;
                    break;
                }
                case InstructionCode.VTX_XZ:
                {
                    uint xz = ins.Arguments[0];
                    v.X = Fixed.ToFloat(Sign16(xz & 0xFFFF));
                    v.Z = Fixed.ToFloat(Sign16((xz >> 16) & 0xFFFF));
                    if (n == prim.Length) prim = Grow(prim);
                    prim[n++] = v;
                    break;
                }
                case InstructionCode.VTX_YZ:
                {
                    uint yz = ins.Arguments[0];
                    v.Y = Fixed.ToFloat(Sign16(yz & 0xFFFF));
                    v.Z = Fixed.ToFloat(Sign16((yz >> 16) & 0xFFFF));
                    if (n == prim.Length) prim = Grow(prim);
                    prim[n++] = v;
                    break;
                }
                case InstructionCode.VTX_DIFF:
                {
                    uint xyz = ins.Arguments[0];
                    v.X += Fixed.ToFloat(Sign10(xyz & 0x3FF));
                    v.Y += Fixed.ToFloat(Sign10((xyz >> 10) & 0x3FF));
                    v.Z += Fixed.ToFloat(Sign10((xyz >> 20) & 0x3FF));
                    if (n == prim.Length) prim = Grow(prim);
                    prim[n++] = v;
                    break;
                }
                case InstructionCode.MTX_RESTORE:
                    // MphRead keeps room meshes on stack entry 0 (so room node transforms can be toggled)
                    if (!isRoom)
                    {
                        v.Matrix = ins.Arguments[0];
                    }
                    break;
                case InstructionCode.NOP:
                    break;
                default:
                    throw new ProgramException("Unknown opcode");
                }
            }
            if (primType != -1)
            {
                EndPrimitive(all, done, prim, n, primType, edges);
            }
            return output;
        }

        // one vertex as the array holds it (Stride floats)
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Vertex
        {
            public float X, Y, Z, Nx, Ny, Nz, R, G, B, A, S, T, Matrix;
        }

        // the open primitive's vertices (each decoding thread keeps its own)
        [ThreadStatic] private static Vertex[]? _prim;

        private static Vertex[] Grow(Vertex[] prim)
        {
            Array.Resize(ref prim, prim.Length * 2);
            return _prim = prim;
        }

        // how many vertices Decode writes for this list
        private static int CountVertices(IReadOnlyList<RenderInstruction> list, bool edges)
        {
            int tri = edges ? 6 : 3, quad = edges ? 8 : 6;
            int total = 0, n = 0, type = -1;
            for (int i = 0; i < list.Count; i++)
            {
                InstructionCode code = list[i].Code;
                switch (code)
                {
                case InstructionCode.VTX_16:
                case InstructionCode.VTX_10:
                case InstructionCode.VTX_XY:
                case InstructionCode.VTX_XZ:
                case InstructionCode.VTX_YZ:
                case InstructionCode.VTX_DIFF:
                    n++;
                    break;
                case InstructionCode.BEGIN_VTXS:
                    if (type != -1)
                    {
                        total += Primitive(type, n, tri, quad);
                        n = 0;
                    }
                    type = (int)list[i].Arguments[0];
                    break;
                case InstructionCode.END_VTXS:
                    total += Primitive(type, n, tri, quad);
                    n = 0;
                    type = -1;
                    break;
                }
            }
            return type != -1 ? total + Primitive(type, n, tri, quad) : total;

            static int Primitive(int type, int n, int tri, int quad) => type switch
            {
                0 => n / 3 * tri,
                1 => n / 4 * quad,
                2 => n > 2 ? (n - 2) * tri : 0,
                3 => n > 3 ? (n - 2) / 2 * quad : 0,
                _ => 0,
            };
        }

        private static int Tri(Span<Vertex> all, int at, Vertex[] prim, int a, int b, int c, bool edges)
        {
            if (edges)
            {
                all[at] = prim[a]; all[at + 1] = prim[b];
                all[at + 2] = prim[b]; all[at + 3] = prim[c];
                all[at + 4] = prim[c]; all[at + 5] = prim[a];
                return at + 6;
            }
            all[at] = prim[a];
            all[at + 1] = prim[b];
            all[at + 2] = prim[c];
            return at + 3;
        }

        private static int Quad(Span<Vertex> all, int at, Vertex[] prim, int a, int b, int c, int d, bool edges)
        {
            if (edges)
            {
                all[at] = prim[a]; all[at + 1] = prim[b];
                all[at + 2] = prim[b]; all[at + 3] = prim[c];
                all[at + 4] = prim[c]; all[at + 5] = prim[d];
                all[at + 6] = prim[d]; all[at + 7] = prim[a];
                return at + 8;
            }
            at = Tri(all, at, prim, a, b, c, edges);
            return Tri(all, at, prim, a, c, d, edges);
        }

        // the n vertices of a finished primitive as triangles (or outlines), from `at` on; returns where the next goes
        private static int EndPrimitive(Span<Vertex> all, int at, Vertex[] prim, int n, int primType, bool edges)
        {
            switch (primType)
            {
            case 0: // triangles
                for (int i = 0; i + 2 < n; i += 3)
                {
                    at = Tri(all, at, prim, i, i + 1, i + 2, edges);
                }
                break;
            case 1: // quads: (0,1,2) (0,2,3)
                for (int i = 0; i + 3 < n; i += 4)
                {
                    at = Quad(all, at, prim, i, i + 1, i + 2, i + 3, edges);
                }
                break;
            case 2: // triangle strip, alternating winding
                for (int i = 2; i < n; i++)
                {
                    at = (i & 1) == 0
                        ? Tri(all, at, prim, i - 2, i - 1, i, edges)
                        : Tri(all, at, prim, i - 1, i - 2, i, edges);
                }
                break;
            case 3: // quad strip: quad k = v2k, v2k+1, v2k+3, v2k+2
                for (int i = 0; i + 3 < n; i += 2)
                {
                    at = Quad(all, at, prim, i, i + 1, i + 3, i + 2, edges);
                }
                break;
            }
            return at;
        }
    }
}
