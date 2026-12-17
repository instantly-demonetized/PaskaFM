using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MSCLoader;

namespace PaskaFM
{
    public static class RadioLog
    {
        public static bool DebugEnabled = false;

        public static SettingsCheckBox ShowInConsole;

        public static void Info(string m)
        {
            if (ShowInConsole != null && ShowInConsole.GetValue()) ModConsole.Print("Paska FM: " + m);
            else UnityEngine.Debug.Log("Paska FM: " + m);
        }
        public static void Warn(string m) { ModConsole.Warning("Paska FM: " + m); }
        public static void Error(string m) { ModConsole.Error("Paska FM: " + m); }
        public static void Debug(string m)
        {
            if (DebugEnabled) Info("[debug] " + m);
        }
    }

    public class ConfigLine
    {
        public string Key;
        public string Value;
        public int LineNo;
    }

    public static class ConfigFile
    {
        public static List<ConfigLine> Read(string file)
        {
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception e)
            {
                RadioLog.Error("could not read " + file + ": " + e.Message + " (using defaults)");
                return null;
            }
            List<ConfigLine> result = new List<ConfigLine>();
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                if (l.Length == 0 || l[0] == '#') continue;
                int eq = l.IndexOf('=');
                if (eq <= 0)
                {
                    RadioLog.Warn(Path.GetFileName(file) + " line " + (i + 1).ToString() + " ignored (expected key = value)");
                    continue;
                }
                ConfigLine c = new ConfigLine();
                c.Key = l.Substring(0, eq).Trim().ToLower();
                c.Value = l.Substring(eq + 1).Trim();
                c.LineNo = i + 1;
                result.Add(c);
            }
            return result;
        }

        public static bool TryBool(string v, out bool result)
        {
            string s = v.Trim().ToLower();
            if (s == "true" || s == "1" || s == "yes" || s == "on") { result = true; return true; }
            if (s == "false" || s == "0" || s == "no" || s == "off") { result = false; return true; }
            result = false;
            return false;
        }

        public static void BadValue(string file, ConfigLine c)
        {
            RadioLog.Warn(Path.GetFileName(file) + " line " + c.LineNo.ToString() + ": bad value '" + c.Value + "' for " + c.Key + ", keeping the default");
        }

        public static string Unquote(string v)
        {
            if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"') return v.Substring(1, v.Length - 2);
            return v;
        }
    }

    public class ModConfig
    {
        public const int MinCacheMb = 150;
        public const int DefaultCacheMb = 500;

        public int MaxCacheMb = DefaultCacheMb;
        public bool InvertVolumeWheel = true;
        public int IdleStopMinutes = 15;
        public bool DebugLogging = false;

        public static ModConfig Load(string file)
        {
            ModConfig c = new ModConfig();
            try
            {
                if (!File.Exists(file))
                {
                    WriteDefault(file);
                    RadioLog.Info("created " + file);
                }
            }
            catch (Exception e)
            {
                RadioLog.Error("could not create " + file + ": " + e.Message + " (using defaults)");
            }

            List<ConfigLine> lines = File.Exists(file) ? ConfigFile.Read(file) : null;
            if (lines != null)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    ConfigLine l = lines[i];
                    bool b;
                    int n;
                    switch (l.Key)
                    {
                        case "convert_format":
                            break;

                        case "max_cache_mb":
                            if (int.TryParse(l.Value, out n)) c.MaxCacheMb = n; else ConfigFile.BadValue(file, l);
                            break;
                        case "invert_volume_wheel":
                            break;
                        case "idle_stop_minutes":
                            if (int.TryParse(l.Value, out n) && n >= 0) c.IdleStopMinutes = n; else ConfigFile.BadValue(file, l);
                            break;
                        case "debug_logging":
                            if (ConfigFile.TryBool(l.Value, out b)) c.DebugLogging = b; else ConfigFile.BadValue(file, l);
                            break;
                        default:
                            RadioLog.Warn("config.txt line " + l.LineNo.ToString() + ": unknown setting '" + l.Key + "' ignored");
                            break;
                    }
                }
            }

            if (c.MaxCacheMb < MinCacheMb)
            {
                RadioLog.Warn("max_cache_mb " + c.MaxCacheMb.ToString() + " is below the minimum, using " + MinCacheMb.ToString());
                c.MaxCacheMb = MinCacheMb;
            }
            return c;
        }

        private static void WriteDefault(string file)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Paska FM settings for the whole mod");
            sb.AppendLine("# Lines are: key = value. Lines starting with # are comments.");
            sb.AppendLine("# Restart the game after changing this file.");
            sb.AppendLine("");
            sb.AppendLine("# Size limit of the temp cache in MB. Values below " + MinCacheMb.ToString() + " are raised to " + MinCacheMb.ToString() + ".");
            sb.AppendLine("max_cache_mb = " + DefaultCacheMb.ToString());
            sb.AppendLine("");
            sb.AppendLine("");
            sb.AppendLine("# Extra console output about playback (used for testing).");
            sb.AppendLine("debug_logging = false");
            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
        }
    }

    public class StationConfig
    {
        public string Name;
        public string Dir;
        public double Frequency = 0.057;
        public List<string> Folders = new List<string>();
        public bool UseDefaultFolder = true;
        public List<string> Exclude = new List<string>();
        public int RepeatAvoidance = 1;
        public double LoopStintMinutes = 5.0;
        public bool PlaylistOnly = false;
        public string GameStation = "";
        public List<string> GameLists = new List<string>();
        public List<string> AdLists = new List<string>();
        public List<string> BundleAds = new List<string>();
        public List<string> AdFolders = new List<string>();
        public List<string> ExcludeClips = new List<string>();
        public int AdEvery = 0;
        public int PlayerMusic;
        public List<string> PlayerMusicHours = new List<string>();
        public bool PlayerMusicOncePerDay;
        public bool BufferAds;
        public bool AdEverySetting;
        public bool ThunderOffAir;
        public bool LightEffect;

        public bool IsFolk { get { return GameStation == "folk"; } }
        public bool IsAlr { get { return GameStation == "alr"; } }
        public bool IsGameStation { get { return IsFolk || IsAlr; } }

        public static StationConfig Load(string stationDir)
        {
            StationConfig c = new StationConfig();
            c.Dir = stationDir;
            c.Name = new DirectoryInfo(stationDir).Name;
            string file = Path.Combine(stationDir, "channel.txt");

            List<ConfigLine> lines = ConfigFile.Read(file);
            if (lines == null) return c;
            for (int i = 0; i < lines.Count; i++)
            {
                ConfigLine l = lines[i];
                bool b;
                switch (l.Key)
                {
                    case "name":
                        if (l.Value.Length > 0) c.Name = l.Value;
                        break;
                    case "frequency":
                        {
                            double f;
                            if (double.TryParse(l.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) c.Frequency = f;
                            else ConfigFile.BadValue(file, l);
                        }
                        break;
                    case "folder":
                        {
                            string v = ConfigFile.Unquote(l.Value);
                            if (v.Length > 0) c.Folders.Add(v);
                        }
                        break;
                    case "use_default_folder":
                        if (ConfigFile.TryBool(l.Value, out b)) c.UseDefaultFolder = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "exclude":
                        if (l.Value.Length > 0) c.Exclude.Add(l.Value.ToLower());
                        break;
                    case "repeat_avoidance":
                        {
                            string v = l.Value.ToLower();
                            if (v == "off") c.RepeatAvoidance = 0;
                            else if (v == "mild") c.RepeatAvoidance = 1;
                            else if (v == "medium") c.RepeatAvoidance = 2;
                            else if (v == "strong") c.RepeatAvoidance = 3;
                            else if (v == "deck") c.RepeatAvoidance = 4;
                            else ConfigFile.BadValue(file, l);
                        }
                        break;

                    case "loop_stint_minutes":
                        {
                            double d;
                            if (double.TryParse(l.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d > 0.0) c.LoopStintMinutes = d;
                            else ConfigFile.BadValue(file, l);
                        }
                        break;
                    case "playlist_only":
                        if (ConfigFile.TryBool(l.Value, out b)) c.PlaylistOnly = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "game_station":
                        {
                            string gs = l.Value.Trim().ToLower();
                            if (gs == "folk" || gs == "alr" || gs.Length == 0) c.GameStation = gs;
                            else
                            {
                                RadioLog.Warn(c.Name + " channel.txt line " + l.LineNo.ToString() + ": game_station '" + l.Value + "' is not supported (folk or alr), ignored");
                            }
                        }
                        break;
                    case "game_list":
                        if (l.Value.Length > 0) c.GameLists.Add(l.Value);
                        break;
                    case "ad_list":
                        if (l.Value.Length > 0) c.AdLists.Add(l.Value);
                        break;
                    case "ad_folder":
                        {
                            string v = ConfigFile.Unquote(l.Value);
                            if (v.Length > 0) c.AdFolders.Add(v);
                        }
                        break;
                    case "exclude_clip":
                        if (l.Value.Length > 0) c.ExcludeClips.Add(ConfigFile.Unquote(l.Value).Trim().ToLower());
                        break;
                    case "player_music":
                        {
                            string v = l.Value.Trim().ToLower();
                            if (v == "named") c.PlayerMusic = 1;
                            else if (v == "unnamed") c.PlayerMusic = 2;
                            else if (v == "all") c.PlayerMusic = 3;
                            else if (v == "no" || v == "none") c.PlayerMusic = 0;
                            else ConfigFile.BadValue(file, l);
                        }
                        break;
                    case "player_music_hours":
                        if (l.Value.Trim().Length > 0) c.PlayerMusicHours.Add(l.Value.Trim());
                        break;
                    case "player_music_once_per_day":
                        if (ConfigFile.TryBool(l.Value, out b)) c.PlayerMusicOncePerDay = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "bundle_ads":
                        if (l.Value.Trim().Length > 0) c.BundleAds.Add(l.Value.Trim());
                        break;
                    case "buffer_ads":
                        if (ConfigFile.TryBool(l.Value, out b)) c.BufferAds = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "light_effect":
                        if (ConfigFile.TryBool(l.Value, out b)) c.LightEffect = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "thunder_off_air":
                        if (ConfigFile.TryBool(l.Value, out b)) c.ThunderOffAir = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "ad_every_setting":
                        if (ConfigFile.TryBool(l.Value, out b)) c.AdEverySetting = b; else ConfigFile.BadValue(file, l);
                        break;
                    case "ad_every":
                        {
                            int n;
                            if (int.TryParse(l.Value.Trim(), out n) && n >= 0) c.AdEvery = n;
                            else ConfigFile.BadValue(file, l);
                        }
                        break;

                    case "ads_enabled":
                    case "ads_max_in_a_row":
                    case "filler_every":
                    case "ads_folder":
                        break;

                    default:
                        RadioLog.Warn(c.Name + " channel.txt line " + l.LineNo.ToString() + ": unknown setting '" + l.Key + "' ignored");
                        break;
                }
            }
            return c;
        }
    }
}
