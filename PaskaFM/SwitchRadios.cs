using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;

namespace PaskaFM
{
    public class SwitchRadio
    {
        public FsmBool Toggle;
        public bool LastToggle;
        public TextMesh Lcd;
        public string LcdText;
        public FsmString GameName;

        public float LcdUntil;
        public int Position;
    }

    public class RadioUnit
    {
        public string Label;
        public PlayMakerFSM Knob;
        public Transform Speaker;
        public FsmFloat KnobVolume;
        public FsmBool Ok;
        public FsmBool Power;
        public PlayMakerFSM Use;      // Satsuma CD player: the game switches this off with the radio (ignition off)
        public float AutoOnAt;
        public FsmFloat Volume;
        public FsmFloat Distortion;
        public FsmBool HighPass;
        public FsmBool LowPass;
        public FsmBool AntennaOn;
        public FsmBool AntennaDist;
        public FsmFloat Tune;
        public SwitchRadio Switch;
        public bool PowerWasOn;
        public float OnSince;
        public float FarUntil;
        public bool Car;              // car radio: steep treble fall beyond 3 m (heard from outside the car)
        public bool BassFar;          // Satsuma and portable radio: bass carries far (the radio's bass cut eases beyond 3 m)
        public float DistOverride = -1f;   // Satsuma: crackle at the portable radio's level

        public GameObject Out;
        public AudioSource Music;
        public AudioSource Static;
        public AudioSource Antenna;
        public AudioSource Wet;       // reverb-only copy of the music: bright tail, not dulled by distance
        public AudioHighPassFilter Hp;
        public AudioLowPassFilter Lp;
        public AudioDistortionFilter Dist;
        public AudioDistortionFilter AntennaFilter;

        public bool WasOn;
        public int Tuned = -2;

        public bool IsOn()
        {
            if (Knob == null || Speaker == null || Volume == null) return false;
            if (Power != null && !Power.Value) return false;
            if (Use != null && !Use.enabled) return false;
            if (Ok != null && !Ok.Value) return false;
            if (KnobVolume != null && KnobVolume.Value <= 0.001f) return false;
            return Level() > 0.001f;
        }

        // Satsuma CD player: power back (ignition on) with the knob not at zero, but the game left the radio off:
        // run the game's own switch-on step (as turning the knob up), one notch taken off first so the volume stays
        public void AutoOn(float now)
        {
            if (Use == null || Use.enabled || Ok == null || !Ok.Value || KnobVolume == null || KnobVolume.Value <= 0.001f) return;
            if (now < AutoOnAt || Knob.ActiveStateName != "Mouse off 2") return;
            AutoOnAt = now + 1f;
            KnobVolume.Value = Mathf.Max(0f, KnobVolume.Value - 0.1f);
            Knob.SendEvent("SUSKI");
            RadioLog.Info(Label + ": power back, switched on (volume knob not at zero)");
        }

        public float Level()
        {
            return Volume.Value;
        }

        public static int Scan(Dictionary<PlayMakerFSM, RadioUnit> known, List<RadioUnit> list)
        {
            int added = 0;
            UnityEngine.Object[] all = UnityEngine.Object.FindObjectsOfType(typeof(PlayMakerFSM));
            for (int i = 0; i < all.Length; i++)
            {
                PlayMakerFSM f = all[i] as PlayMakerFSM;
                if (f == null || f.FsmName != "Knob" || known.ContainsKey(f)) continue;
                if (f.FsmVariables.FindFsmFloat("Volume") == null) continue;
                FsmGameObject sp = f.FsmVariables.FindFsmGameObject("Speaker");
                if (sp == null) sp = f.FsmVariables.FindFsmGameObject("SpeakerBass");
                if (sp == null || sp.Value == null) continue;
                RadioUnit u = Build(f, sp.Value.transform);
                known[f] = u;
                if (u == null) continue;
                list.Add(u);
                added++;
                RadioLog.Info("radio found: " + u.Label + (u.Tune != null ? " (tuner)" : " (channel button)"));
            }
            return added;
        }

        private static RadioUnit Build(PlayMakerFSM knob, Transform speaker)
        {
            Transform t = knob.transform;
            Transform parent = t.parent;
            if (parent == null) return null;

            RadioUnit u = new RadioUnit();
            u.Knob = knob;
            u.Speaker = speaker;
            u.KnobVolume = knob.FsmVariables.FindFsmFloat("Volume");
            u.Ok = knob.FsmVariables.FindFsmBool("Ok");

            if (parent.name == "ButtonsRadio")
            {
                Transform tuner = parent.parent != null ? parent.parent.Find("TunerPivot/RadioTuner") : null;
                PlayMakerFSM tf = FsmOn(tuner, "Knob");
                if (tf == null) return null;
                u.Tune = tf.FsmVariables.FindFsmFloat("Tune");
                if (u.Tune == null) return null;
                u.Label = "tuner radio " + t.root.name;
                u.Car = true;
            }
            else if (parent.name == "ButtonsCD")
            {
                PlayMakerFSM use = FsmOn(parent.Find("RadioCDSwitch"), "Use");
                PlayMakerFSM change = FsmOn(parent.Find("TrackChannelSwitch"), "ChangeChannel");
                if (use == null || change == null) return null;
                u.Power = use.FsmVariables.FindFsmBool("RadioOn");
                u.Use = use;
                SwitchRadio s = new SwitchRadio();
                s.Toggle = change.FsmVariables.FindFsmBool("Channel");
                if (u.Power == null || s.Toggle == null) return null;
                s.LastToggle = s.Toggle.Value;
                s.Position = s.Toggle.Value ? 1 : 0;
                Transform up = parent;
                for (int lvl = 0; lvl < 4 && up != null && s.Lcd == null; lvl++)
                {
                    Transform lcd = up.Find("LCD");
                    if (lcd != null) s.Lcd = lcd.GetComponent<TextMesh>();
                    up = up.parent;
                }
                s.GameName = knob.FsmVariables.FindFsmString("Channel");
                u.Switch = s;
                u.Label = "Satsuma CD player";
                u.Car = true;
                u.BassFar = true;
                u.DistOverride = 0.1f;
            }
            else if (parent.Find("Power") != null && (parent.Find("Play") != null || parent.Find("Channel") != null))
            {
                bool portable = parent.Find("Play") != null;
                PlayMakerFSM power = FsmOn(parent.Find("Power"), "Knob");
                PlayMakerFSM button = FsmOn(parent.Find(portable ? "Play" : "Channel"), "Knob");
                if (power == null || button == null) return null;
                u.Power = power.FsmVariables.FindFsmBool("On");
                SwitchRadio s = new SwitchRadio();
                s.Toggle = button.FsmVariables.FindFsmBool("On");
                if (u.Power == null || s.Toggle == null) return null;
                s.LastToggle = s.Toggle.Value;
                FsmInt ch = power.FsmVariables.FindFsmInt("Channel");
                s.Position = (ch != null && ch.Value == 1) ? 1 : 0;
                u.Switch = s;
                u.Label = portable ? "portable radio" : "jail radio";
                u.BassFar = portable;
            }
            else return null;

            PlayMakerFSM set = FsmOn(speaker, "Settings");
            if (set == null) return null;
            u.Volume = set.FsmVariables.FindFsmFloat("Volume");
            u.Distortion = set.FsmVariables.FindFsmFloat("DistortionLevel");
            u.HighPass = set.FsmVariables.FindFsmBool("HighPass");
            u.LowPass = set.FsmVariables.FindFsmBool("LowPass");
            u.AntennaOn = set.FsmVariables.FindFsmBool("StaticAntenna");
            u.AntennaDist = set.FsmVariables.FindFsmBool("StaticAntenna1");
            if (u.Volume == null) return null;
            return u;
        }

        private static PlayMakerFSM FsmOn(Transform t, string name)
        {
            if (t == null) return null;
            PlayMakerFSM[] fs = t.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fs.Length; i++) if (fs[i].FsmName == name) return fs[i];
            return null;
        }

        public void MakeOutput(AudioSource gameMusic, AudioSource gameStatic, AudioSource gameAntenna, float maxHear)
        {
            Out = new GameObject("PaskaFM_Out");
            Out.transform.parent = Speaker;
            Out.transform.localPosition = Vector3.zero;
            Out.transform.localRotation = Quaternion.identity;
            Music = Out.AddComponent<AudioSource>();
            Setup(Music, gameMusic, maxHear);

            AudioHighPassFilter gh = gameMusic != null ? gameMusic.GetComponent<AudioHighPassFilter>() : null;
            AudioLowPassFilter gl = gameMusic != null ? gameMusic.GetComponent<AudioLowPassFilter>() : null;
            Hp = Out.AddComponent<AudioHighPassFilter>();
            Lp = Out.AddComponent<AudioLowPassFilter>();
            Dist = Out.AddComponent<AudioDistortionFilter>();
            if (gh != null) { Hp.cutoffFrequency = gh.cutoffFrequency; Hp.highpassResonanceQ = gh.highpassResonanceQ; }
            if (gl != null) { Lp.cutoffFrequency = gl.cutoffFrequency; Lp.lowpassResonanceQ = gl.lowpassResonanceQ; }
            baseHp = Hp.cutoffFrequency;
            baseLp = Lp.cutoffFrequency;
            ApplyFilters();

            GameObject st = new GameObject("PaskaFM_Static");
            st.transform.parent = Out.transform;
            st.transform.localPosition = Vector3.zero;
            Static = st.AddComponent<AudioSource>();
            Setup(Static, gameStatic, maxHear);
            Static.clip = gameStatic != null ? gameStatic.clip : null;
            Static.loop = true;
            StaticDistLp = st.AddComponent<AudioLowPassFilter>();
            StaticDistLp.cutoffFrequency = 22000f;

            GameObject w = new GameObject("PaskaFM_Wet");
            w.transform.parent = Out.transform;
            w.transform.localPosition = Vector3.zero;
            Wet = w.AddComponent<AudioSource>();
            Setup(Wet, gameMusic, maxHear);
            WetHp = w.AddComponent<AudioHighPassFilter>();
            WetLp = w.AddComponent<AudioLowPassFilter>();
            WetHp.highpassResonanceQ = Hp.highpassResonanceQ;
            WetHp.cutoffFrequency = Hp.cutoffFrequency;
            WetHp.enabled = Hp.enabled;
            WetLp.lowpassResonanceQ = Lp.lowpassResonanceQ;
            // slapback echo (output is the echo only), then a gentle short tail on it, bass kept
            AudioEchoFilter echo = w.AddComponent<AudioEchoFilter>();
            echo.delay = 35f;
            echo.decayRatio = 0.15f;
            echo.dryMix = 0f;
            echo.wetMix = 1f;
            Rev = w.AddComponent<AudioReverbFilter>();
            Rev.reverbPreset = AudioReverbPreset.User;
            Rev.dryLevel = 0f;
            Rev.room = -1500f;
            Rev.roomHF = -2000f;
            Rev.roomLF = 0f;
            Rev.decayTime = 0.9f;
            Rev.decayHFRatio = 0.3f;
            Rev.reflectionsLevel = -10000f;
            Rev.reflectionsDelay = 0f;
            Rev.reverbLevel = 0f;
            Rev.reverbDelay = 0.02f;
            Rev.diffusion = 100f;
            Rev.density = 100f;
            UpdateLp();

            if (AntennaOn != null && gameAntenna != null)
            {
                GameObject an = new GameObject("PaskaFM_Antenna");
                an.transform.parent = Out.transform;
                an.transform.localPosition = Vector3.zero;
                Antenna = an.AddComponent<AudioSource>();
                Setup(Antenna, gameAntenna, maxHear);
                Antenna.clip = gameAntenna.clip;
                Antenna.loop = true;
                AudioDistortionFilter gd = gameAntenna.GetComponent<AudioDistortionFilter>();
                if (gd != null)
                {
                    AntennaFilter = an.AddComponent<AudioDistortionFilter>();
                    AntennaFilter.distortionLevel = gd.distortionLevel;
                }
            }
        }

        private float baseHp, baseLp;
        public AudioLowPassFilter StaticDistLp;
        private float distCut = 22000f;
        private bool gameLp;

        // treble falls with distance beyond 3 m, bass carries. Unity allows one low-pass per object, so the music's
        // low-pass carries both the radio effect and the distance: the lower of the two cutoffs wins.
        public AudioReverbFilter Rev;
        public AudioHighPassFilter WetHp;
        public AudioLowPassFilter WetLp;
        public bool WantWet;
        private float wetGain;
        private float hpDist = 1f;

        // car radio treble cut by distance: full to 2 m, sharp drop 2.5-5 m, steady after, mostly bass by 15 m
        private static readonly float[] CarD = { 2f, 2.5f, 5f, 15f, 30f };
        private static readonly float[] CarCut = { 22000f, 17000f, 2500f, 450f, 180f };

        private static float CarCurve(float d)
        {
            if (d <= CarD[0]) return 22000f;
            for (int i = 1; i < CarD.Length; i++)
                if (d < CarD[i])
                    return CarCut[i - 1] * Mathf.Pow(CarCut[i] / CarCut[i - 1], (d - CarD[i - 1]) / (CarD[i] - CarD[i - 1]));
            return CarCut[CarCut.Length - 1];
        }

        // echo loudness against the music: none to 3 m, near-even rise to 10 m, steeper to 15 m, barely audible at most
        private static float WetCurve(float d)
        {
            if (d <= 3f) return 0f;
            if (d <= 10f) return 0.06f * (d - 3f) / 7f;
            return Mathf.Min(0.2f, 0.06f + 0.14f * (d - 10f) / 5f);
        }

        public void SetDistance(float d)
        {
            if (Lp == null) return;
            WantWet = d > 3f;
            wetGain = WetCurve(d);
            float cut = Car ? CarCurve(d) : (d <= 3f ? 22000f : Mathf.Max(180f, 18000f * Mathf.Pow(3f / d, 0.9f)));
            // Satsuma and portable radio: the radio's own bass cut eases with distance, so the bass carries
            float hp = BassFar && d > 3f ? Mathf.Pow(3f / d, 1.5f) : 1f;
            if (Mathf.Abs(cut - distCut) < distCut * 0.03f && Mathf.Abs(hp - hpDist) < hpDist * 0.03f) return;
            distCut = cut;
            hpDist = hp;
            if (StaticDistLp != null) StaticDistLp.cutoffFrequency = cut;
            UpdateHp();
            UpdateLp();
        }

        private void UpdateLp()
        {
            float effect = gameLp ? (light ? Mathf.Min(22000f, baseLp * 2f) : baseLp) : 22000f;
            Lp.cutoffFrequency = Mathf.Min(effect, distCut);
            Lp.enabled = gameLp || distCut < 22000f;
            if (WetLp != null) { WetLp.cutoffFrequency = Lp.cutoffFrequency; WetLp.enabled = Lp.enabled; }   // the echo is dulled like the music
        }

        // the reverb-only player follows the music (same song, place and volume) while beyond 3 m
        public void SyncWet()
        {
            if (Wet == null) return;
            if (!WantWet || Music.clip == null || !Music.isPlaying)
            {
                if (Wet.clip != null) { Wet.Stop(); Wet.clip = null; }
                return;
            }
            if (Wet.clip != Music.clip || !Wet.isPlaying || Mathf.Abs(Wet.time - Music.time) > 0.1f)
            {
                Wet.clip = Music.clip;
                Wet.time = Music.time;
                if (!Wet.isPlaying) Wet.Play();
            }
            Wet.volume = Music.volume * wetGain;
        }
        private bool light;

        // light effect: the muffling halved (treble cut an octave higher, bass cut an octave lower); crackle unchanged
        public void SetLight(bool on)
        {
            if (Hp == null || on == light) return;
            light = on;
            UpdateHp();
            UpdateLp();
        }

        private void UpdateHp()
        {
            float effect = light ? baseHp * 0.5f : baseHp;
            Hp.cutoffFrequency = hpDist < 1f ? Mathf.Max(40f, effect * hpDist) : effect;
            if (WetHp != null) WetHp.cutoffFrequency = Hp.cutoffFrequency;   // the echo keeps the bass too
        }

        private int lastFilters = -1;
        private float lastDist = -1f;

        // written only when the game's values change
        public void ApplyFilters()
        {
            if (Hp == null) return;
            bool hp = HighPass != null && HighPass.Value;
            bool lp = LowPass != null && LowPass.Value;
            bool an = AntennaFilter != null && AntennaDist != null && AntennaDist.Value;
            int f = (hp ? 1 : 0) | (lp ? 2 : 0) | (an ? 4 : 0);
            if (f != lastFilters)
            {
                lastFilters = f;
                Hp.enabled = hp;
                if (WetHp != null) WetHp.enabled = hp;
                gameLp = lp;
                UpdateLp();
                Dist.enabled = Distortion != null;
                if (AntennaFilter != null) AntennaFilter.enabled = an;
            }
            if (Distortion != null && Distortion.Value != lastDist)
            {
                lastDist = Distortion.Value;
                Dist.distortionLevel = DistOverride >= 0f ? DistOverride : lastDist;
            }
        }

        private static void Setup(AudioSource s, AudioSource like, float maxHear)
        {
            s.playOnAwake = false;
            s.loop = false;
            if (like != null)
            {
                s.spatialBlend = like.spatialBlend;
                s.dopplerLevel = like.dopplerLevel;
                s.spread = like.spread;
                s.priority = like.priority;
                s.minDistance = Mathf.Min(like.minDistance, maxHear * 0.5f);
                try
                {
                    System.Reflection.PropertyInfo p = typeof(AudioSource).GetProperty("outputAudioMixerGroup");
                    if (p != null && p.CanWrite) p.SetValue(s, p.GetValue(like, null), null);
                }
                catch (Exception) { }
            }
            else
            {
                s.spatialBlend = 1f;
                s.minDistance = 1f;
            }

            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = maxHear;
            s.maxDistance = maxHear * 1.1f;
        }

        public void StopAll()
        {
            if (Music != null) { Music.Stop(); Music.clip = null; }
            if (Wet != null) { Wet.Stop(); Wet.clip = null; }
            if (Static != null && Static.isPlaying) Static.Stop();
            if (Antenna != null && Antenna.isPlaying) Antenna.Stop();
        }
    }
}
