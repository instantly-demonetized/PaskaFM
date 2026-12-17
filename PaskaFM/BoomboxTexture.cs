using System;
using System.IO;
using UnityEngine;

namespace PaskaFM
{
    // ghettoblaster.png from the mod's folder replaces the game's texture of that name (shine in its see-through layer).
    public static class BoomboxTexture
    {
        public static void Apply(string assets)
        {
            string file = Path.Combine(assets, "ghettoblaster.png");
            if (!File.Exists(file)) { RadioLog.Warn("ghettoblaster.png not found: the boombox keeps the game's texture"); return; }
            try
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.ARGB32, true);
                if (!tex.LoadImage(File.ReadAllBytes(file))) { RadioLog.Warn("ghettoblaster.png could not be read"); return; }
                tex.name = "ghettoblaster";
                tex.Apply(true, true);
                int n = 0;
                UnityEngine.Object[] mats = Resources.FindObjectsOfTypeAll(typeof(Material));
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i] as Material;
                    if (m == null || m.mainTexture == null || m.mainTexture == tex) continue;
                    if (!string.Equals(m.mainTexture.name, "ghettoblaster", StringComparison.OrdinalIgnoreCase)) continue;
                    m.mainTexture = tex;
                    n++;
                    RadioLog.Info("boombox texture put on material " + m.name);
                }
                if (n == 0) RadioLog.Warn("boombox texture: no material uses the game's ghettoblaster texture");
            }
            catch (Exception e) { RadioLog.Error("boombox texture: " + e.Message); }
        }
    }
}
