using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MphRecomp.Campaign.Retro
{
    // An imported enemy's clip lengths (seconds, by clip name) from its body (NativeBody: body.bin's anims), read once per
    // body folder. Reading them takes the whole 1.2 MB body.bin (meshes and every key frame): ~31 ms on the Odin, which was
    // one game step the first time a Splinter's clip that doesn't loop ended (its sniff, ~2.7 s into the Landing Site
    // fight: 1-2 frames dropped on screen, 2026-11-28). So Warm starts the read on a worker when the enemy is made (a
    // spawn at room load, seconds before its first clip ends) and Get waits for it only if it isn't done yet. The same
    // read either way, so the same lengths and the same game.
    public static class RetroClipLengths
    {
        static readonly Dictionary<string, Task<Dictionary<string, float>>> _byDir = new(StringComparer.OrdinalIgnoreCase);

        public static void Warm(string bodyDir) => Of(bodyDir);

        public static Dictionary<string, float> Get(string bodyDir) => Of(bodyDir).GetAwaiter().GetResult();

        static Task<Dictionary<string, float>> Of(string bodyDir)
        {
            lock (_byDir)
            {
                if (!_byDir.TryGetValue(bodyDir, out Task<Dictionary<string, float>>? t))
                {
                    _byDir[bodyDir] = t = Task.Run(() => Read(bodyDir));
                }
                return t;
            }
        }

        static Dictionary<string, float> Read(string bodyDir)
        {
            var d = new Dictionary<string, float>(StringComparer.Ordinal);
            if (NativeBody.Exists(bodyDir))
            {
                foreach ((string k, HdGun.Anim a) in NativeBody.Load(bodyDir).Data.Anims) d[k] = a.Duration;
            }
            return d;
        }
    }
}
