using System;
using System.Collections.Generic;
using System.IO;
using HutongGames.PlayMaker;
using UnityEngine;

namespace PaskaFM
{
    public class RadioStations : MonoBehaviour
    {
        private const double Window = 0.002;
        private const double MinFreq = 0.05;
        private const double MaxFreq = 0.11;
        private static readonly double[] GameFreqs = new double[] { 0.071, 0.091 };

        private class Station
        {
            public StationConfig Config;
            public Programme Prog;
            public GameObject Go;
            public AudioSource Source;
            public StationPlayer Player;
        }

        private List<Station> stations = new List<Station>();
        private ModConfig cfg;
        private ConvertQueue queue;
        private string assets;

        private Dictionary<string, string> stationOf = new Dictionary<string, string>();
        private const string StationsFile = "radio_stations.txt";

        private AudioSource folkSource;
        private AudioSource staticSource;
        private AudioSource antennaSource;
        private bool ready;

        private const float MaxHear = 30f;
        private const float FullNear = 2f;
        private const float ScanEvery = 20f;
        private List<RadioUnit> radios = new List<RadioUnit>();
        private Dictionary<PlayMakerFSM, RadioUnit> knownKnobs = new Dictionary<PlayMakerFSM, RadioUnit>();
        private float nextScan;
        private float nextListenerLook;
        private Transform listener;
        private FsmString playerVehicle;
        private bool vehicleLooked;

        // the player sits in a vehicle (the game's PlayerCurrentVehicle is set)
        private bool Seated()
        {
            if (!vehicleLooked) { vehicleLooked = true; playerVehicle = FsmVariables.GlobalVariables.FindFsmString("PlayerCurrentVehicle"); }
            return playerVehicle != null && !string.IsNullOrEmpty(playerVehicle.Value);
        }
        private List<Station> order = new List<Station>();
        private Station folkStation;
        private Station alrStation;
        private AudioSource channel1Source;
        private List<Station> extras = new List<Station>();

        public void Init(ModConfig cfg, ConvertQueue queue, string assetsDir)
        {
            this.cfg = cfg;
            this.queue = queue;
            this.assets = assetsDir;
        }

        private List<StationConfig> LoadStationConfigs()
        {
            List<StationConfig> list = new List<StationConfig>();
            string channelsDir = Path.Combine(assets, "channels");

            try
            {
                string[] dirs = Directory.GetDirectories(channelsDir);
                for (int i = 0; i < dirs.Length; i++)
                {
                    if (!File.Exists(Path.Combine(dirs[i], "channel.txt"))) continue;
                    StationConfig sc = StationConfig.Load(dirs[i]);
                    if (sc.IsGameStation)
                    {
                        bool dup = false;
                        for (int k = 0; k < list.Count; k++) { if (list[k].GameStation == sc.GameStation) dup = true; }
                        if (dup) RadioLog.Error("station '" + sc.Name + "' skipped: " + (sc.IsFolk ? "the game's Folk spot" : "ALR") + " is already taken by another station");
                        else list.Add(sc);
                        continue;
                    }
                    string problem = CheckFrequency(sc, list);
                    if (problem != null)
                    {
                        RadioLog.Error("station '" + sc.Name + "' skipped: " + problem);
                        continue;
                    }
                    list.Add(sc);
                }
            }
            catch (Exception e)
            {
                RadioLog.Error("could not read the stations: " + e.Message);
            }
            return list;
        }

        private static string CheckFrequency(StationConfig sc, List<StationConfig> others)
        {
            if (sc.Frequency - Window < MinFreq - 1e-9 || sc.Frequency + Window > MaxFreq + 1e-9)
            {
                return "frequency " + sc.Frequency.ToString("0.000") + " leaves the tuner range (" + (MinFreq + Window).ToString("0.000") + " to " + (MaxFreq - Window).ToString("0.000") + ")";
            }
            for (int i = 0; i < GameFreqs.Length; i++)
            {
                if (Math.Abs(sc.Frequency - GameFreqs[i]) < 2 * Window + 1e-9)
                    return "frequency " + sc.Frequency.ToString("0.000") + " overlaps the game's station at " + GameFreqs[i].ToString("0.000");
            }
            for (int i = 0; i < others.Count; i++)
            {
                if (others[i].IsGameStation) continue;
                if (Math.Abs(sc.Frequency - others[i].Frequency) < 2 * Window + 1e-9)
                    return "frequency " + sc.Frequency.ToString("0.000") + " overlaps station '" + others[i].Name + "'";
            }
            return null;
        }

        public static RadioStations Instance;

        public static void MusicFoldersChanged()
        {
            if (Instance == null) return;
            for (int i = 0; i < Instance.stations.Count; i++)
            {
                try { Instance.stations[i].Prog.RefreshPlayerMusic(); }
                catch (Exception e) { RadioLog.Error("[" + Instance.stations[i].Config.Name + "] reading the music folders failed: " + e.Message); }
            }
        }

        private void LoadStations()
        {
            stationOf.Clear();
            try
            {
                string f = Path.Combine(assets, StationsFile);
                if (!File.Exists(f)) return;
                string[] lines = File.ReadAllLines(f);
                for (int i = 0; i < lines.Length; i++)
                {
                    int eq = lines[i].IndexOf('=');
                    if (eq <= 0) continue;
                    stationOf[lines[i].Substring(0, eq).Trim()] = lines[i].Substring(eq + 1).Trim();
                }
            }
            catch (Exception e) { RadioLog.Warn("could not read " + StationsFile + ": " + e.Message); }
        }

        private void RestoreStations(int from)
        {
            for (int i = from; i < radios.Count; i++)
            {
                RadioUnit u = radios[i];
                if (u.Switch == null) continue;
                string name;
                if (stationOf.TryGetValue(u.Label, out name))
                {
                    for (int k = 0; k < order.Count; k++)
                    {
                        if (order[k] != null && order[k].Config.Name == name)
                        {
                            u.Switch.Position = k;
                            RadioLog.Info(u.Label + " put back on " + name);
                            break;
                        }
                    }
                }
                Remember(u);
            }
        }

        private void Remember(RadioUnit u)
        {
            int p = u.Switch.Position;
            if (p >= 0 && p < order.Count && order[p] != null) stationOf[u.Label] = order[p].Config.Name;
        }

        public static void SaveStations()
        {
            if (Instance == null || Instance.assets == null) return;
            try
            {
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, string> kv in Instance.stationOf) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(Path.Combine(Instance.assets, StationsFile), lines.ToArray());
                RadioLog.Info("game saved: radio stations written (" + lines.Count.ToString() + ")");
            }
            catch (Exception e) { RadioLog.Error("could not write " + StationsFile + ": " + e.Message); }
        }

        public static void ReloadMusic()
        {
            if (Instance == null) { RadioLog.Info("reload: the stations are not running"); return; }
            for (int i = 0; i < Instance.stations.Count; i++)
            {
                Station st = Instance.stations[i];
                if (!st.Prog.HasPlayerMusic) continue;
                st.Player.DropPrepared();
                try { st.Prog.ReloadPlayerMusic(); }
                catch (Exception e) { RadioLog.Error("[" + st.Config.Name + "] reloading the music failed: " + e.Message); continue; }
                st.Player.StopNow("music reloaded");
            }
        }

        public static void ReloadEverything()
        {
            if (Instance == null) { RadioLog.Info("reload everything: the stations are not running"); return; }
            TagReader.ForgetAll();
            for (int i = 0; i < Instance.stations.Count; i++)
            {
                Station st = Instance.stations[i];
                if (!st.Prog.HasPlayerMusic) continue;
                st.Player.DropPrepared();
                try { st.Prog.ReloadEverything(); }
                catch (Exception e) { RadioLog.Error("[" + st.Config.Name + "] reload everything failed: " + e.Message); continue; }
                st.Player.StopNow("everything reloaded");
            }
        }

        public static void SkipOmaRadio()
        {
            if (Instance == null || Instance.folkStation == null)
            {
                RadioLog.Info("skip: Oma Radio is not running");
                return;
            }
            if (!Instance.folkStation.Player.Skip()) RadioLog.Info("skip: nothing to skip on Oma Radio right now (an ad is never skipped)");
        }

        void Start()
        {
            Instance = this;
            Transform folk = transform.Find("Folk");
            Transform channel1 = transform.Find("Channel1");
            Transform stat = transform.Find("Static");
            Transform ant = transform.Find("StaticAntenna");
            if (folk == null || channel1 == null || stat == null)
            {
                RadioLog.Error("RadioChannels is not as expected (Folk, Channel1 or Static missing), stations not started");
                return;
            }
            folkSource = folk.GetComponent<AudioSource>();
            channel1Source = channel1.GetComponent<AudioSource>();
            staticSource = stat.GetComponent<AudioSource>();
            antennaSource = ant != null ? ant.GetComponent<AudioSource>() : null;
            if (folkSource == null || channel1Source == null || staticSource == null)
            {
                RadioLog.Error("the game's radio sounds were not found, stations not started");
                return;
            }

            GameObject home = new GameObject("PaskaFM_Stations");
            UnityEngine.Object.DontDestroyOnLoad(home);

            OpenBundles(assets);
            List<StationConfig> configs = LoadStationConfigs();
            for (int i = 0; i < configs.Count; i++)
            {
                if (configs[i].PlayerMusic == 1 || configs[i].PlayerMusic == 2) { TagReader.Open(assets); break; }
            }
            for (int i = 0; i < configs.Count; i++)
            {
                Station st = new Station();
                st.Config = configs[i];
                st.Prog = new Programme(configs[i], queue.HaveFfmpeg, Path.Combine(configs[i].Dir, "history.txt"));

                st.Go = new GameObject("PaskaFM_" + configs[i].Name);
                st.Go.transform.parent = home.transform;

                st.Source = st.Go.AddComponent<AudioSource>();
                st.Source.playOnAwake = false;
                st.Source.loop = false;
                st.Source.spatialBlend = 0f;
                st.Source.mute = true;

                st.Player = st.Go.AddComponent<StationPlayer>();
                st.Player.Init(configs[i].Name, configs[i], st.Source, queue, st.Prog);
                stations.Add(st);

                st.Player.Prepare();

                if (configs[i].IsAlr)
                {
                    if (st.Player.Empty)
                    {
                        RadioLog.Warn("ALR: '" + configs[i].Name + "' has nothing to play, the game's own ALR is left as it is");
                    }
                    else
                    {
                        alrStation = st;
                        TakeOverAlr(channel1);
                        RadioLog.Info("station '" + configs[i].Name + "' plays on ALR (the game's Channel1)");
                    }
                }
                else if (configs[i].IsFolk)
                {
                    if (st.Player.Empty)
                    {
                        RadioLog.Warn("'" + configs[i].Name + "' has nothing to play, the game's own Folk station is left as it is");
                    }
                    else
                    {
                        folkStation = st;
                        TakeOverFolk(folk);
                        RadioLog.Info("station '" + configs[i].Name + "' plays on the game's Folk spot");
                    }
                }
                else
                {
                    extras.Add(st);
                    RadioLog.Info("station '" + configs[i].Name + "' on the tuner at " + configs[i].Frequency.ToString("0.000"));
                }
            }
            order.Add(alrStation);
            order.Add(folkStation);
            for (int i = 0; i < extras.Count; i++) order.Add(extras[i]);

            Silence(channel1Source);
            Silence(folkSource);
            Silence(staticSource);
            Silence(antennaSource);

            LoadStations();
            int before = radios.Count;
            RadioUnit.Scan(knownKnobs, radios);
            RestoreStations(before);
            Thunder.Find();
            nextScan = Time.realtimeSinceStartup + ScanEvery;
            ready = true;
        }

        private static Dictionary<string, AudioClip[]> bundles = new Dictionary<string, AudioClip[]>();
        private static List<AssetBundle> openBundles = new List<AssetBundle>();

        private static void OpenBundles(string assets)
        {
            string[] names = { "data", "amisFM", "suomen" };
            if (!RadioSettings.ShippedMusic)
            {
                // opened earlier this session (box was on): close them and free their sounds
                for (int i = 0; i < openBundles.Count; i++) if (openBundles[i] != null) openBundles[i].Unload(true);
                if (openBundles.Count > 0) RadioLog.Info(openBundles.Count.ToString() + " .dat file(s) closed and their sounds removed");
                openBundles.Clear();
                bundles.Clear();
                RadioLog.Info("the music and ads that come with the mod are switched off: data.dat, suomen.dat not opened");
                return;
            }
            for (int i = 0; i < names.Length; i++)
            {
                if (bundles.ContainsKey(names[i].ToLower())) continue;
                string path = Path.Combine(assets, names[i] + ".dat");
                if (!File.Exists(path)) continue;
                try
                {
                    string head = "";
                    using (FileStream fs = File.OpenRead(path))
                    {
                        byte[] h = new byte[8];
                        int n = fs.Read(h, 0, 8);
                        head = System.Text.Encoding.ASCII.GetString(h, 0, n);
                    }
                    // AssetBundle.CreateFromFile opens only uncompressed bundles
                    if (head != "UnityRaw")
                    {
                        RadioLog.Error(names[i] + ".dat is packed with compression, the game cannot open it: pack it again with the Paska FM menu in Unity");
                        continue;
                    }
                    AssetBundle b = AssetBundle.CreateFromFile(path);
                    if (b == null) { RadioLog.Error(names[i] + ".dat could not be opened"); continue; }
                    openBundles.Add(b);
                    UnityEngine.Object[] objs = b.LoadAllAssets(typeof(AudioClip));
                    AudioClip[] clips = new AudioClip[objs.Length];
                    for (int k = 0; k < objs.Length; k++) clips[k] = objs[k] as AudioClip;
                    bundles[names[i].ToLower()] = clips;
                    RadioLog.Info(names[i] + ".dat: " + clips.Length.ToString() + " sounds");
                }
                catch (Exception e) { RadioLog.Error(names[i] + ".dat could not be read: " + e.Message); }
            }
        }

        public static AudioClip[] BundleClips(string name)
        {
            AudioClip[] c;
            return bundles.TryGetValue(name.Trim().ToLower(), out c) ? c : new AudioClip[0];
        }

        private static void Silence(AudioSource s)
        {
            if (s == null) return;
            s.Stop();
            s.enabled = false;
        }

        private void TakeOverFolk(Transform folk)
        {
            PlayMakerFSM[] all = folk.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].FsmName == "Update") all[i].enabled = false;
            }
            try
            {
                folkSource.Stop();
                folkSource.clip = null;
            }
            catch (Exception) { }
        }

        private void TakeOverAlr(Transform channel1)
        {
            PlayMakerFSM[] all = channel1.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].FsmName == "Update") all[i].enabled = false;
            }
            GameObject pk = GameObject.Find("RADIO/Paikallisradio");
            if (pk != null)
            {
                PlayMakerFSM[] pf = pk.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < pf.Length; i++)
                {
                    if (pf[i].FsmName == "Play") pf[i].enabled = false;
                }
            }
            else RadioLog.Warn("RADIO/Paikallisradio not found: the game's talk programme player could not be switched off");
            try
            {
                if (channel1Source != null)
                {
                    channel1Source.Stop();
                    channel1Source.clip = null;
                }
            }
            catch (Exception) { }
        }

        void LateUpdate()
        {
            if (!ready) return;

            if (RadioSettings.SkipKey != null && RadioSettings.SkipKey.GetKeybindDown()) SkipOmaRadio();

            if (Time.realtimeSinceStartup >= nextScan)
            {
                nextScan = Time.realtimeSinceStartup + ScanEvery;
                int before = radios.Count;
                RadioUnit.Scan(knownKnobs, radios);
                RestoreStations(before);
                Thunder.Find();
            }
            if (listener == null && Time.realtimeSinceStartup >= nextListenerLook)
            {
                nextListenerLook = Time.realtimeSinceStartup + 1f;
                AudioListener l = UnityEngine.Object.FindObjectOfType(typeof(AudioListener)) as AudioListener;
                if (l != null) listener = l.transform;
            }
            Thunder.Tick(listener);

            for (int i = radios.Count - 1; i >= 0; i--)
            {
                RadioUnit u = radios[i];
                if (u.Knob == null || u.Speaker == null)
                {
                    radios.RemoveAt(i);
                    continue;
                }
                UpdateRadio(u);
            }
        }

        private void UpdateRadio(RadioUnit u)
        {
            float nowT = Time.realtimeSinceStartup;
            if (nowT < u.FarUntil) return;                       // beyond hearing: looked at four times a second
            u.AutoOn(nowT);
            bool on = u.IsOn();
            float d2 = listener != null ? (u.Speaker.position - listener.position).sqrMagnitude : float.MaxValue;
            bool near = d2 <= MaxHear * MaxHear;
            if (!near) u.FarUntil = nowT + 0.25f;

            // the game resets its channel button as the radio comes on: that is not a press
            if (on && !u.PowerWasOn) u.OnSince = nowT;
            u.PowerWasOn = on;

            bool pressed = false;
            if (u.Switch != null && u.Switch.Toggle.Value != u.Switch.LastToggle)
            {
                u.Switch.LastToggle = u.Switch.Toggle.Value;
                if (on && nowT - u.OnSince >= 0.5f)
                {
                    u.Switch.Position = (u.Switch.Position + 1) % order.Count;
                    pressed = true;
                    Remember(u);
                }
            }

            if (!on || !near)
            {
                if (u.WasOn) { u.StopAll(); u.WasOn = false; u.Tuned = -2; }
                return;
            }
            bool switchedOn = !u.WasOn;
            if (switchedOn)
            {
                u.WasOn = true;
                if (u.Out == null) u.MakeOutput(channel1Source, staticSource, antennaSource, MaxHear);
            }

            int idx = -1;
            if (u.Switch != null)
            {
                idx = u.Switch.Position < order.Count ? u.Switch.Position : 0;
            }
            else
            {
                double tune = u.Tune.Value;
                for (int k = 0; k < order.Count; k++)
                {
                    if (order[k] == null) continue;
                    if (Math.Abs(tune - FreqOf(k)) <= Window + 1e-6) { idx = k; break; }
                }
            }
            Station st = (idx >= 0) ? order[idx] : null;
            if (st != null && st.Player.Empty) st = null;
            if (idx != u.Tuned)
            {
                u.Tuned = idx;
                u.SetLight(st != null && st.Config.LightEffect);
                RadioLog.Debug(u.Label + ": " + (st != null ? st.Config.Name : "static"));
            }
            if (u.Switch != null && u.Switch.Lcd != null && (pressed || switchedOn))
            {
                u.Switch.LcdText = idx >= 0 && order[idx] != null ? ShortName(order[idx].Config.Name) : "";
                u.Switch.Lcd.text = u.Switch.LcdText;
                // the volume knob writes this stored name back on the display after showing the volume
                if (u.Switch.GameName != null) u.Switch.GameName.Value = u.Switch.LcdText;
                u.Switch.LcdUntil = nowT + 1f;
            }
            else if (u.Switch != null && u.Switch.Lcd != null)
            {
                // keep the mod's station name: the game writes its own name when it switches the radio on; "vol 05" stays
                string shown = u.Switch.Lcd.text;
                if (shown != u.Switch.LcdText && (nowT < u.Switch.LcdUntil || shown == null || !shown.StartsWith("vol"))) u.Switch.Lcd.text = u.Switch.LcdText;
                if (u.Switch.GameName != null && u.Switch.GameName.Value != u.Switch.LcdText) u.Switch.GameName.Value = u.Switch.LcdText;
            }

            if (st != null && !st.Player.Started) st.Player.Begin();

            u.ApplyFilters();

            // the game's own distance rolloff is off (SwitchRadios.Setup): full up to FullNear, then (1-t)^2, silent at MaxHear
            float dist = Mathf.Sqrt(d2);
            float t = Mathf.Clamp01((dist - FullNear) / (MaxHear - FullNear));
            // seated within 3 m of a car radio: inside that car, it sounds close
            u.SetDistance(u.Car && dist < 3f && Seated() ? 0f : dist);
            float vol = u.Level() * (1f - t) * (1f - t);

            bool storm = st != null && st.Config.ThunderOffAir && Thunder.Active;

            AudioSource m = st != null ? st.Source : null;
            bool playing = st != null && st.Player.Ready && m.clip != null;
            if (playing)
            {
                if (u.Music.clip != m.clip)
                {
                    u.Music.clip = m.clip;
                    u.Music.time = Mathf.Min(m.time, m.clip.length - 0.05f);
                    u.Music.Play();
                }
                else if (!u.Music.isPlaying || Mathf.Abs(u.Music.time - m.time) > 0.25f)
                {
                    u.Music.time = Mathf.Min(m.time, m.clip.length - 0.05f);
                    if (!u.Music.isPlaying) u.Music.Play();
                }
                u.Music.volume = vol * st.Player.Fade * (storm ? Thunder.MusicLevel : 1f);
            }
            else if (u.Music.clip != null)
            {
                u.Music.Stop();
                u.Music.clip = null;
            }
            u.SyncWet();

            bool wantStatic = (!playing && !(st != null && st.Player.Silent)) || storm;
            if (wantStatic != u.Static.isPlaying)
            {
                if (wantStatic) u.Static.Play(); else u.Static.Stop();
            }
            if (!storm) u.Static.volume = vol;
            else if (Thunder.Burst) u.Static.volume = Mathf.Min(1f, vol * 2f);
            else u.Static.volume = playing ? vol * (1f - Thunder.MusicLevel) : vol;

            if (u.Antenna != null)
            {
                bool wantAnt = u.AntennaOn != null && u.AntennaOn.Value;
                if (wantAnt != u.Antenna.isPlaying) { if (wantAnt) u.Antenna.Play(); else u.Antenna.Stop(); }
                u.Antenna.volume = vol;
            }
        }

        private double FreqOf(int k)
        {
            if (k == 0) return 0.091;
            if (k == 1) return 0.071;
            return order[k].Config.Frequency;
        }

        private static string ShortName(string name)
        {
            string n = name.ToLower();
            return n.Length > 10 ? n.Substring(0, 10) : n;
        }

        void OnDestroy()
        {
            if (queue != null) queue.Shutdown();
        }
    }
}
