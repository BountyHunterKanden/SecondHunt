using MphRecomp.Arenas;
using MphRecomp.Render;

namespace MphRecomp.Campaign
{
    // The GL programs of the first-person Prime gun (the device's CampaignGun and the PC's -guntest speccheck build the
    // same sources) and of the HD suit (below). The MP4 Legacy gun through the GX interpreter kept the Odin's GPU 93-99% busy in the VDO 2 Slench
    // fight (2026-10-03): seven normal-mapped materials, each pixel walking the interpreter's stage loop. Now
    //   * each material runs its own straight-line TEV program (ArenaGxSpec, with the gun's tint and normal maps); a
    //     material it can't write stays on the interpreter;
    //   * the gun's depth goes in first (Depth: no fragment work), so the room behind it and the gun's own hidden faces
    //     skip their shading, then the colour pass shades each gun pixel once.
    // Every program uses Vert, GxShader.Vert with an invariant position: the depth pass and the colour pass must put a
    // pixel at exactly the same depth for the colour pass's <= test.
    public static class GunPrograms
    {
        public static readonly string Vert = GxShader.Vert.Replace("#version 300 es\n", "#version 300 es\ninvariant gl_Position;\n");

        // The first-person guns' own: Vert, plus Prime's world reflection (GxLayer.WorldEnv, a gun's gx.json "world"). Prime
        // reads the shine map at 0.5 x the world direction the surface faces (sideways, up) + 0.05 x the gun's place in
        // metres, so the shine runs over the hull as the player turns and walks. uWorldTc: those texcoords, one bit each
        // (WorldMask); uWorldAt: the place's part (WorldAt). MPH's world has x and z turned from Retro's (x, y), and the
        // textures are stored upside down. The bodies stay on Vert.
        public static readonly string GunVert = Vert
            .Replace("vec2 tg(int i, vec3 Ne){\n", "uniform int uWorldTc; uniform vec2 uWorldAt;\nvec2 tg(int i, vec3 Ne){\n"
                + "  if (((uWorldTc >> i) & 1) == 1) return vec2(uWorldAt.x - 0.5 * vN.x, 1.0 - 0.5 * vN.y - uWorldAt.y);\n")
            // ... and the charge's point light, light 2 (GunRoomLight.Charge): uGunPt its place in the world and its strength
            // one unit away (0: none, light 2 is directional); it falls off with the distance squared
            .Replace("float term(int i, vec3 N, int dif, int attn, out bool spec){\n  vec3 L = uLightDir[i]; float ndl = dot(N, L);\n",
                "uniform vec4 uGunPt;\nfloat term(int i, vec3 N, int dif, int attn, out bool spec){\n  vec3 L = uLightDir[i]; float fall = 1.0;\n"
                + "  if (i == 2 && uGunPt.w > 0.0) { L = uViewRot * (uGunPt.xyz - vP); float dd = max(dot(L, L), 1e-6); L /= sqrt(dd); fall = uGunPt.w / dd; }\n"
                + "  float ndl = dot(N, L);\n")
            .Replace("  if (!spec) return d;\n", "  if (!spec) return d * fall;\n");

        public static int WorldMask(Assets.GxMaterial m)
        {
            int mask = 0;
            for (int t = 0; t < m.Layers.Length; t++) if (m.Layers[t]?.WorldEnv == true) mask |= 1 << t;
            return mask;
        }

        // MPH units per Prime metre, as every Prime arena is imported (recipes/arenas "scale")
        public const float UnitsPerMetre = 0.5925926f;

        // uWorldAt for a gun at `at` in the world: whole turns taken out (the map repeats), so it stays exact far from 0
        public static OpenTK.Mathematics.Vector2 WorldAt(OpenTK.Mathematics.Vector3 at)
        {
            float x = -at.X * (0.05f / UnitsPerMetre), y = at.Z * (0.05f / UnitsPerMetre);
            return new OpenTK.Mathematics.Vector2(x - System.MathF.Floor(x), y - System.MathF.Floor(y));
        }

        public const string DepthFrag = "#version 300 es\nprecision mediump float;\nvoid main(){}\n";

        // material m's own fragment program, or null (the interpreter, GxShader.Frag)
        public static string? Frag(HdGun gun, int m, GxShader.Params p) =>
            ArenaGxSpec.Frag(p, (int)TintMode(gun, m, p), gun.GlowUnit, normalMaps: true);

        // ... in its seat's team or copy colours (Prime 4 Sylux's gun: SeatLook.Hunter), its lights still in the weapon's (uGlowTint)
        public static string? SeatFrag(HdGun gun, int m, GxShader.Params p) =>
            ArenaGxSpec.Frag(p, (int)TintMode(gun, m, p), gun.GlowUnit, normalMaps: true, seatTint: ArenaGxSpec.SeatLook.Hunter);

        // GxShader's uTint.w for material m: 0 none, 1 the whole material, 2 only texture unit GlowUnit
        public static float TintMode(HdGun gun, int m, GxShader.Params p) =>
            gun.TintMode(m, gun.GlowUnit >= 0 && gun.GlowUnit < 8 && p.Units[gun.GlowUnit] != null);

        // The HD suit's body and ball (the device's CampaignSuit, the PC's -suitspec): the same treatment, plus uFade,
        // MphRead's unmorph / cloak alpha, multiplying the output alpha. The MP4 Legacy body (28.5k triangles) through the
        // interpreter, twice a frame, filled the Odin's GPU when a cutscene camera passed through it (owner queue #37:
        // the Celestial Archives landing, 85-99% busy, 50-82 fps, 2026-10-04).

        // the interpreter with uFade; GxShader.Frag as it is (no fade) if its text ever changes under these two lines
        public static readonly string SuitInterpFrag = AddRoom(AddFade(GxShader.Frag));
        public static bool SuitFades => SuitInterpFrag != GxShader.Frag;

        static string AddFade(string f)
        {
            const string decl = "uniform int uBlendAlpha;", outA = "uBlendAlpha==1?outa:1.0)";
            if (!f.Contains(decl) || !f.Contains(outA)) return f;
            return f.Replace(decl, decl + " uniform float uFade;").Replace(outA, "(uBlendAlpha==1?outa:1.0)*uFade)");
        }

        // a suit material's own program (no tint), or null (the interpreter, SuitInterpFrag)
        public static string? SuitFrag(GxShader.Params p) => WithFade(ArenaGxSpec.Frag(p, normalMaps: true, glow: true), p);

        // ... and in seat colours (SuitColours: uTint.w > 10.5, no double damage), or null (the interpreter)
        public static string? SuitTintFrag(GxShader.Params p) => WithFade(ArenaGxSpec.Frag(p, normalMaps: true, suitTint: true, glow: true), p);

        // whose seat colours native body `id` takes (`shipped`: the stand-in trooper and mods' bodies, coloured as a trooper), and
        // whether they come from tint w / lights w2 as its programs expect them; None: no seat colours, or the interpreter's
        public static ArenaGxSpec.SeatLook SeatLookOf(string id, bool shipped)
        {
            bool Is(string start) => id.StartsWith(start, System.StringComparison.OrdinalIgnoreCase);
            if (shipped || Is("MP1") && id.EndsWith("Trooper", System.StringComparison.OrdinalIgnoreCase)) return ArenaGxSpec.SeatLook.Trooper;
            if (id.Equals("MP1AlphaDrone", System.StringComparison.OrdinalIgnoreCase)) return ArenaGxSpec.SeatLook.Drone;
            if (Is("MP2DarkSamus") || Is("MP3DarkSamus")) return ArenaGxSpec.SeatLook.DarkSamus;
            return Is("SSBB") || Is("MP4Sylux") ? ArenaGxSpec.SeatLook.Hunter : ArenaGxSpec.SeatLook.None;
        }
        public static bool SeatTintFits(ArenaGxSpec.SeatLook look, float w, float w2) => look switch
        {
            ArenaGxSpec.SeatLook.None => false,
            ArenaGxSpec.SeatLook.Hunter => w > 6.5f && w < 10.5f && w2 > 0.5f,
            ArenaGxSpec.SeatLook.Trooper => w > 6.5f && w < 10.5f && w2 < -0.5f,
            ArenaGxSpec.SeatLook.Drone => w > 2.5f && w < 10.5f && w2 < -0.5f,
            _ => w > 2.5f && w < 10.5f && w2 > -0.5f && w2 < 0.5f,
        };

        // a body in its seat's team or copy colours (SeatTintFits; no flash or double damage), or null (the interpreter)
        public static string? SeatTintFrag(GxShader.Params p, ArenaGxSpec.SeatLook look) => WithFade(ArenaGxSpec.Frag(p, normalMaps: true, glow: true, seatTint: look), p);

        // the room's light and fog on a body's finished pixel (the App's BodyRoomLight sets them; uRoomAmb.w 0, as unset: none):
        // times the two lights MphRead lights that player with (world space, their travel directions), but for what its glow
        // stages added (e); then the scene shader's fog by window depth (SceneShaderSource), which only fades an additive layer.
        // uRoomMode: 1 = lit, fog 0 none / 1 over / 2 fading (RoomMode below)
        const string Room =
            "uniform vec4 uRoomAmb; uniform vec3 uRoomD0; uniform vec3 uRoomC0; uniform vec3 uRoomD1; uniform vec3 uRoomC1;\n" +
            "uniform vec2 uRoomMode; uniform vec3 uRoomFogCol; uniform vec3 uRoomFog;\n" +
            "vec3 room(vec3 c, vec3 e){\n" +
            "  if (uRoomAmb.w < 0.5) return c;\n" +
            "  if (uRoomMode.x > 0.5) {\n" +
            "    vec3 n = normalize(vN); e = min(e, c);\n" +
            "    vec3 l = uRoomAmb.rgb + uRoomC0 * max(-dot(uRoomD0, n), 0.0) + uRoomC1 * max(-dot(uRoomD1, n), 0.0);\n" +
            "    c = min((c - e) * l + e, vec3(1.0));\n" +
            "  }\n" +
            "  if (uRoomFog.z > 0.5 && uRoomMode.y > 0.5) {\n" +
            "    float z = gl_FragCoord.z, f = z >= uRoomFog.y ? 124.0 / 128.0 : clamp((z - uRoomFog.x) / (uRoomFog.y - uRoomFog.x), 0.0, 1.0) * 124.0 / 128.0;\n" +
            "    c = c * (1.0 - f) + (uRoomMode.y > 1.5 ? vec3(0.0) : uRoomFogCol * f);\n" +
            "  }\n" +
            "  return c;\n" +
            "}\n";

        // the interpreter with it: the glow stages found as GlowStage finds them, from the uniforms
        static string AddRoom(string f)
        {
            const string set = "    gC[uDst[s].x]=cr;", main = "void main(){\n", end = "*uFade);\n}\n";
            if (!f.Contains(set) || !f.Contains(main) || !f.EndsWith(end)) return f;
            f = f[..^2] + "  o.rgb = room(o.rgb, rgl);\n}\n";
            return f.Replace(set, "    if(s>0 && tm>=0 && uTgMode[uDst[s].w]==0 && uDst[s].x==0 && uCabcd[s].w==0 && uCmod[s].x==0 && uCmod[s].y==0 && uCmod[s].z==0\n" +
                    "      && !any(lessThan(uCabcd[s].xyz,ivec3(8))) && !any(equal(uCabcd[s].xyz,ivec3(10))) && !any(equal(uCabcd[s].xyz,ivec3(11)))\n" +
                    "      && any(equal(uCabcd[s].xyz,ivec3(8)))) rgl+=max(cr-gC[0],0.0);\n" + set)
                .Replace(main, Room + main + "  vec3 rgl=vec3(0.0);\n");
        }

        // stage s adds a texture's own colour to what is there, neither lit nor a reflection: a glow
        public static bool GlowStage(GxShader.Params p, int s)
        {
            int o = s * 4;
            if (s == 0 || p.Dst[o + 2] < 0 || p.TgMode[p.Dst[o + 3]] != 0 || p.Dst[o] != 0) return false;
            if (p.Cabcd[o + 3] != 0 || p.Cmod[o] != 0 || p.Cmod[o + 1] != 0 || p.Cmod[o + 2] != 0) return false;
            bool tex = false;
            for (int k = 0; k < 3; k++)
            {
                int c = p.Cabcd[o + k];
                if (c < 8 || c == 10 || c == 11) return false;
                tex |= c == 8;
            }
            return tex;
        }

        // how a material takes the room (uRoomMode): solid and see-through parts lit and fogged; an additive layer lit only
        // when it is a reflection (no texture on the mesh's own UVs), else a glow, and it fades in the fog; other blends as is
        public static (bool Lit, int Fog) RoomMode(GxShader.Params p)
        {
            if (!p.Blend || p.BlendSrc == 4 && p.BlendDst == 5) return (true, 1);
            if (p.BlendDst != 1 || p.BlendSubtract) return (false, 0);
            for (int s = 0; s < p.NumStages; s++)
            {
                if (p.Dst[s * 4 + 2] >= 0 && p.TgMode[p.Dst[s * 4 + 3]] == 0) return (false, 2);
            }
            return (true, 2);
        }

        static string? WithFade(string? f, GxShader.Params p)
        {
            string a = p.Blend ? "outa" : "1.0", end = $" * uExposure, {a});\n}}\n";
            if (f == null || !f.EndsWith(end) || !f.Contains("out vec4 o;\n")) return null;
            f = f[..^end.Length] + $" * uExposure, {a} * uFade);\n  o.rgb = room(o.rgb, gl);\n}}\n";
            string normal = f.Contains("in vec3 vN;") ? "" : "in vec3 vN;\n";
            return f.Replace("out vec4 o;\n", "out vec4 o;\nuniform float uFade;\n").Replace("void main(){\n", normal + Room + "void main(){\n");
        }
    }
}
