using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;

namespace PaskaFM
{
    public static class Thunder
    {
        private const float BurstSecs = 1.5f;
        private const float FadeOutSecs = 3f;
        private const float QuietSecs = 180f;
        private const float FadeInSecs = 5f;
        private const float FlashSecs = 10f;
        private const int MaxTries = 15;

        private class Cell
        {
            public GameObject Go;
            public AudioSource[] Sources;
            public Light[] Lights;
            public float LastFlash = -1000f;
            public bool WasPlaying;
            public AudioClip[] LastClip;
            public bool[] LastStrike;
        }

        private static List<Cell> cells = new List<Cell>();
        private static PlayMakerFSM rainFsm;
        private static AudioSource[] rainSources;
        private static bool found;
        private static float nextRainLook;
        private static bool raining;
        private static bool usable;
        private static int tries;
        private static float lastStrike = -1000f;
        private static float level = 1f;

        public static float MusicLevel { get { return level; } }

        public static bool Burst { get { return Time.realtimeSinceStartup - lastStrike < BurstSecs; } }

        public static bool Active { get { return level < 1f || Burst; } }

        public static void Find()
        {
            if (found)
            {
                cells.RemoveAll(delegate (Cell c) { return c.Go == null; });
                if (cells.Count == 0 || rainFsm == null) { cells.Clear(); rainFsm = null; found = false; usable = false; tries = 0; }
            }
            if (found || tries >= MaxTries) return;
            tries++;
            try
            {
                FindCells();
                FindRain();
            }
            catch (Exception e)
            {
                RadioLog.Error("thunder: looking for it failed: " + e.Message);
                tries = MaxTries;
                return;
            }

            int lights = 0;
            for (int i = 0; i < cells.Count; i++) lights += cells[i].Lights.Length;
            bool ok = cells.Count > 0 && rainFsm != null && rainSources != null && rainSources.Length > 0 && lights > 0;
            if (ok || tries >= MaxTries)
            {
                found = true;
                usable = ok;
                RadioLog.Info("thunder: rain logic " + (rainFsm != null ? "found" : "NOT found")
                    + ", rain sound sources " + (rainSources != null ? rainSources.Length.ToString() : "0")
                    + ", thunder cells " + cells.Count.ToString() + ", flash lights " + lights.ToString());
                for (int i = 0; i < cells.Count; i++)
                    RadioLog.Info("thunder: cell " + cells[i].Go.name + ": " + cells[i].Sources.Length.ToString() + " sound sources, "
                        + cells[i].Lights.Length.ToString() + " lights");
                if (!ok) RadioLog.Info("thunder: something is missing, Paska FM ignores storms");
            }
        }

        private static void FindCells()
        {
            cells.Clear();
            BindingFlags bf = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            PropertyInfo dataProp = typeof(FsmState).GetProperty("ActionData", bf);
            if (dataProp == null) return;
            FieldInfo uoField = null, foField = null;
            UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(PlayMakerFSM));
            for (int i = 0; i < all.Length; i++)
            {
                PlayMakerFSM f = all[i] as PlayMakerFSM;
                if (f == null || f.gameObject == null || f.FsmStates == null) continue;
                bool has = false;
                FsmState[] states = f.FsmStates;
                for (int s = 0; s < states.Length && !has; s++)
                {
                    object d = dataProp.GetValue(states[s], null);
                    if (d == null) continue;
                    if (uoField == null && foField == null)
                    {
                        uoField = d.GetType().GetField("unityObjectParams", bf);
                        foField = d.GetType().GetField("fsmObjectParams", bf);
                    }
                    has = HasThunder(uoField != null ? uoField.GetValue(d) as IList : null, false) ||
                          HasThunder(foField != null ? foField.GetValue(d) as IList : null, true);
                }
                if (!has) continue;
                bool known = false;
                for (int c = 0; c < cells.Count; c++) if (cells[c].Go == f.gameObject) known = true;
                if (known) continue;
                Cell cell = new Cell();
                cell.Go = f.gameObject;
                cell.Sources = f.gameObject.GetComponentsInChildren<AudioSource>(true);
                cell.LastClip = new AudioClip[cell.Sources.Length];
                cell.LastStrike = new bool[cell.Sources.Length];
                cell.Lights = f.gameObject.GetComponentsInChildren<Light>(true);
                if (cell.Lights.Length == 0 && f.transform.parent != null)
                    cell.Lights = f.transform.parent.GetComponentsInChildren<Light>(true);
                cells.Add(cell);
            }
        }

        private static void FindRain()
        {
            GameObject rain = GameObject.Find("PLAYER/Rain");
            rainFsm = null;
            rainSources = null;
            if (rain != null)
            {
                PlayMakerFSM[] rf = rain.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < rf.Length; i++) if (rf[i].FsmName == "Rain") rainFsm = rf[i];
            }

            List<AudioSource> found = new List<AudioSource>();
            UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(AudioSource));
            for (int i = 0; i < all.Length; i++)
            {
                AudioSource a = all[i] as AudioSource;
                if (a == null || a.gameObject == null || a.clip == null) continue;
                if (a.clip.name.IndexOf("rain", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (a.clip.name.IndexOf("train", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                found.Add(a);
                RadioLog.Info("thunder: rain sound candidate " + PathOf(a.transform) + " (" + a.clip.name + ")");
            }
            rainSources = found.ToArray();
        }

        private static string PathOf(Transform t)
        {
            string p = t.name;
            while (t.parent != null) { t = t.parent; p = t.name + "/" + p; }
            return p;
        }

        private static bool HasThunder(IList list, bool fsmObjects)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
            {
                UnityEngine.Object o = fsmObjects ? (list[i] is FsmObject ? ((FsmObject)list[i]).Value : null) : list[i] as UnityEngine.Object;
                if (o is AudioClip && o.name.StartsWith("lightning_strike")) return true;
            }
            return false;
        }

        private static bool IsStrike(Cell c, int k, AudioClip clip)
        {
            if (clip == null) return true;
            if (c.LastClip[k] != clip)
            {
                c.LastClip[k] = clip;
                c.LastStrike[k] = clip.name.StartsWith("lightning_strike");
            }
            return c.LastStrike[k];
        }

        private static bool RainNow()
        {
            if (rainFsm == null || rainSources == null) return false;
            string st = rainFsm.ActiveStateName;
            if (string.IsNullOrEmpty(st) || st.IndexOf("no rain", StringComparison.OrdinalIgnoreCase) >= 0
                || st.IndexOf("norain", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            for (int i = 0; i < rainSources.Length; i++)
            {
                AudioSource a = rainSources[i];
                if (a != null && a.isPlaying && a.volume > 0f) return true;
            }
            return false;
        }

        // a strike counts only with rain logic on, a rain sound playing, a strike sound in hearing range and a flash within FlashSecs
        public static void Tick(Transform listener)
        {
            float now = Time.realtimeSinceStartup;
            if (now >= nextRainLook)
            {
                nextRainLook = now + 1f;
                raining = usable && RainNow();
            }
            if (raining)
            {
                bool rain = true;
                for (int i = 0; i < cells.Count; i++)
                {
                    Cell c = cells[i];
                    if (c.Go == null) continue;
                    for (int k = 0; k < c.Lights.Length; k++)
                    {
                        Light lt = c.Lights[k];
                        if (lt != null && lt.enabled && lt.gameObject.activeInHierarchy && lt.intensity > 0f) { c.LastFlash = now; break; }
                    }
                    bool playing = false;
                    for (int k = 0; k < c.Sources.Length; k++)
                    {
                        AudioSource a = c.Sources[k];

                        if (a == null || !a.isPlaying || !IsStrike(c, k, a.clip)) continue;
                        if (listener != null && (a.transform.position - listener.position).sqrMagnitude > a.maxDistance * a.maxDistance) continue;
                        playing = true;
                        break;
                    }
                    if (playing && !c.WasPlaying && rain && now - c.LastFlash <= FlashSecs)
                    {
                        RadioLog.Info("thunder strike (" + c.Go.name + ")");
                        lastStrike = now;
                    }
                    c.WasPlaying = playing;
                }
            }

            float dt = Time.unscaledDeltaTime;
            if (now - lastStrike < QuietSecs) level = Mathf.Max(0f, level - dt / FadeOutSecs);
            else level = Mathf.Min(1f, level + dt / FadeInSecs);
        }
    }
}
