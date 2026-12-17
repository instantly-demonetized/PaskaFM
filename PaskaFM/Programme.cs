using System;
using System.Collections.Generic;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace PaskaFM
{
    public enum EntryRole { Song, Loop, Talk }

    public class PlaylistEntry
    {
        public string Target;
        public EntryRole Role = EntryRole.Song;
        public int HoursStart = -1;
        public int HoursEnd = -1;
        public double Weight = 1.0;
        public bool OncePerDay;
        public double StintMinutes;
        public double In;
        public double Out;
        public double FadeIn;
        public double FadeOut;
        public int Days;
        public bool First;

        public bool AllowsDay(int day)
        {
            if (Days == 0) return true;
            if (day < 1 || day > 7) return false;
            return (Days & (1 << (day - 1))) != 0;
        }

        public bool Allows(int minuteOfDay)
        {
            if (HoursStart < 0 || HoursStart == HoursEnd) return true;
            if (HoursStart < HoursEnd) return minuteOfDay >= HoursStart && minuteOfDay < HoursEnd;
            return minuteOfDay >= HoursStart || minuteOfDay < HoursEnd;
        }
    }

    public class Track
    {
        public string Key;
        public string Name;
        public string Path;
        public string ClipName;
        public AudioClip Clip;
        public PlaylistEntry Entry;
        public bool IsAd;
        public bool Scheduled;
        public bool IsPlayer;
        public bool Gone;
        public bool Unlisted;

        public bool IsGameClip { get { return ClipName != null; } }
    }

    public class ScheduleItem
    {
        public int Day;
        public int Hour;
        public List<int> Parts = new List<int>();
        public string Key;
    }

    public class Programme
    {
        private static readonly string[] Extensions = new string[]
        {
            ".ogg", ".oga", ".mp3", ".flac", ".wav", ".aiff", ".aif",
            ".m4a", ".aac", ".opus", ".wma", ".ape", ".wv"
        };

        private static readonly string[] AlwaysExcluded = new string[] { "ads", "mwc", "mywintercar" };

        private const int RecentMax = 64;

        private StationConfig cfg;
        private bool haveFfmpeg;
        private PlayHistory history;

        private List<Track> tracks = new List<Track>();
        private List<int> recent = new List<int>();
        private int pending = -1;
        private Dictionary<string, bool> playedToday = new Dictionary<string, bool>();
        private int lastDay = -1;
        private int lastHour = -1;
        private bool warnedNoClock;
        private int skippedNoFfmpeg;
        private int skippedShipped;
        private List<string> shippedRoots = new List<string>();
        private System.Random rnd = new System.Random();
        private Dictionary<string, AudioClip> gameClips;
        private List<int> ads = new List<int>();
        private int songsSinceAd;
        private int lastAd = -1;
        private int randomGap = -1;
        private List<PlaylistEntry> missingEntries = new List<PlaylistEntry>();
        private int leftOut;
        private int missingTries;
        private float nextMissingTry;
        private const int MaxMissingTries = 10;
        private List<ScheduleItem> schedule = new List<ScheduleItem>();
        private List<int> queued = new List<int>();
        private List<PlaylistEntry> listed = new List<PlaylistEntry>();

        public int Count { get { return tracks.Count; } }

        public Programme(StationConfig cfg, bool haveFfmpeg, string historyFile)
        {
            this.cfg = cfg;
            this.haveFfmpeg = haveFfmpeg;
            this.history = new PlayHistory(historyFile);
        }

        public Track TrackAt(int idx) { return tracks[idx]; }

        public static bool IsDirectOgg(string path)
        {
            return string.Equals(System.IO.Path.GetExtension(path), ".ogg", StringComparison.OrdinalIgnoreCase);
        }

        public void Scan()
        {
            float t0 = Time.realtimeSinceStartup;
            tracks.Clear();
            recent.Clear();
            pending = -1;
            ads.Clear();
            schedule.Clear();
            queued.Clear();
            songsSinceAd = 0;
            lastAd = -1;
            skippedNoFfmpeg = 0;
            skippedShipped = 0;
            leftOut = 0;
            shippedRoots.Clear();

            List<string> dirs = new List<string>();
            if (cfg.UseDefaultFolder)
            {
                AddDir(dirs, Application.dataPath + "\\..\\Radio\\", false, false);
                AddDir(dirs, Application.persistentDataPath + "\\Radio", false, false);
                AddDir(dirs, Application.persistentDataPath + "\\..\\Radio", false, false);
            }
            for (int i = 0; i < cfg.Folders.Count; i++)
            {
                string fo = cfg.Folders[i];
                bool shipped = !IsRooted(fo);
                if (shipped) fo = System.IO.Path.Combine(cfg.Dir, fo);
                AddDir(dirs, fo, true, shipped);
            }

            List<string> files = new List<string>();
            Dictionary<string, bool> seen = new Dictionary<string, bool>();
            for (int i = 0; i < dirs.Count; i++)
            {
                if (Directory.Exists(dirs[i])) ScanDir(dirs[i], seen, files);
            }

            List<PlaylistEntry> entries = new List<PlaylistEntry>();
            string playlistFile = System.IO.Path.Combine(cfg.Dir, "playlist.txt");
            bool hasPlaylist = File.Exists(playlistFile);
            if (hasPlaylist) entries = ReadPlaylist(playlistFile);
            listed = entries;

            gameClips = null;
            missingEntries.Clear();
            missingTries = 0;
            nextMissingTry = Time.realtimeSinceStartup + 60f;
            List<string> missing = new List<string>();
            Dictionary<string, bool> used = new Dictionary<string, bool>();
            int clipTracks = 0;
            for (int e = 0; e < entries.Count; e++)
            {
                int before = tracks.Count;
                BuildFromEntry(entries[e], files, used, missing);
                if (tracks.Count > before && tracks[before].IsGameClip) clipTracks += tracks.Count - before;
            }

            if (!(hasPlaylist && cfg.PlaylistOnly))
            {
                PlaylistEntry plain = new PlaylistEntry();
                for (int f = 0; f < files.Count; f++)
                {
                    if (used.ContainsKey(files[f].ToLower())) continue;
                    int before = tracks.Count;
                    AddFileTrack(plain, files[f]);
                    for (int t = before; t < tracks.Count; t++) tracks[t].Unlisted = true;
                }
            }

            if (cfg.PlayerMusic != 0) AddPlayerMusic();

            int listClips = AddGameLists();
            AddAds();
            LoadSchedule();

            history.Load();
            Dictionary<string, bool> known = new Dictionary<string, bool>();
            for (int i = 0; i < tracks.Count; i++) known[tracks[i].Key] = true;
            int pruned = history.Prune(known);

            int direct = 0;
            int fileTracks = 0;
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks[i].IsGameClip || tracks[i].IsAd) continue;
                fileTracks++;
                if (IsDirectOgg(tracks[i].Path)) direct++;
            }

            RadioLog.Info("[" + cfg.Name + "] " + tracks.Count.ToString() + " tracks: "
                + fileTracks.ToString() + " from files (" + direct.ToString() + " direct .ogg, " + (fileTracks - direct).ToString() + " via ffmpeg), "
                + clipTracks.ToString() + " game clips, "
                + listClips.ToString() + " from the game's lists, "
                + ads.Count.ToString() + " ads" + (cfg.AdEverySetting ? " (how often: settings page)" : (cfg.AdEvery > 0 ? " (one after every " + cfg.AdEvery.ToString() + " songs)" : "")) + ", "
                + schedule.Count.ToString() + " talk programmes, "
                + skippedNoFfmpeg.ToString() + " skipped (no ffmpeg), "
                + (skippedShipped > 0 ? skippedShipped.ToString() + " shipped skipped (switched off), " : "")
                + entries.Count.ToString() + " playlist entries, "
                + history.EntryCount.ToString() + " history entries"
                + (pruned > 0 ? " (" + pruned.ToString() + " old ones dropped)" : "")
                + ", scan " + ((Time.realtimeSinceStartup - t0) * 1000f).ToString("0") + " ms");

            {
                string lens = "";
                Dictionary<string, bool> listed = new Dictionary<string, bool>();
                for (int i = 0; i < tracks.Count; i++)
                {
                    Track t = tracks[i];
                    if (!t.IsGameClip || t.IsAd || t.Clip == null || !entries.Contains(t.Entry)) continue;
                    if (listed.ContainsKey(t.Key)) continue;
                    listed[t.Key] = true;
                    int sec = Mathf.RoundToInt(t.Clip.length);
                    lens += (lens.Length > 0 ? ", " : "") + t.Name + " " + (sec / 60).ToString() + ":" + (sec % 60).ToString("00");
                }
                if (lens.Length > 0) RadioLog.Info("[" + cfg.Name + "] lengths of the game clips in playlist.txt: " + lens);
            }

            if (leftOut > 0)
                RadioLog.Info("[" + cfg.Name + "] " + leftOut.ToString() + " playlist entries left out (the music that comes with the mod is switched off)");
            if (missing.Count > 0)
            {
                string list = "";
                for (int i = 0; i < missing.Count && i < 12; i++) list += (i > 0 ? ", " : "") + missing[i];
                if (missing.Count > 12) list += ", ...";
                RadioLog.Warn("[" + cfg.Name + "] " + missing.Count.ToString()
                    + " playlist entries found neither as a file nor as a game clip in memory: " + list);
            }
        }

        private void AddPlayerMusic() { PlayerMusic(false); }

        public void RefreshPlayerMusic()
        {
            if (cfg.PlayerMusic == 0) return;
            PlayerMusic(true);
        }

        private void PlayerMusic(bool refresh)
        {
            List<string> pd = new List<string>();
            AddDir(pd, Application.dataPath + "\\..\\Radio\\", false, false);
            AddDir(pd, Application.persistentDataPath + "\\Radio", false, false);
            AddDir(pd, Application.persistentDataPath + "\\..\\Radio", false, false);
            for (int i = 0; i < RadioSettings.MusicFolders.Count; i++) AddDir(pd, RadioSettings.MusicFolders[i], true, false);
            List<string> pf = new List<string>();
            Dictionary<string, bool> seenP = new Dictionary<string, bool>();
            for (int i = 0; i < pd.Count; i++)
            {
                if (Directory.Exists(pd[i])) ScanDir(pd[i], seenP, pf);
            }

            List<PlaylistEntry> es = new List<PlaylistEntry>();
            if (cfg.PlayerMusicHours.Count == 0)
            {
                PlaylistEntry e0 = new PlaylistEntry();
                e0.OncePerDay = cfg.PlayerMusicOncePerDay;
                es.Add(e0);
            }
            for (int i = 0; i < cfg.PlayerMusicHours.Count; i++)
            {
                PlaylistEntry e = new PlaylistEntry();
                if (!ParseHours(cfg.PlayerMusicHours[i], out e.HoursStart, out e.HoursEnd))
                {
                    RadioLog.Warn("[" + cfg.Name + "] player_music_hours '" + cfg.PlayerMusicHours[i] + "' is not HH:MM-HH:MM, ignored");
                    continue;
                }
                e.OncePerDay = cfg.PlayerMusicOncePerDay;
                es.Add(e);
            }

            bool all = cfg.PlayerMusic == 3;
            bool wantNamed = cfg.PlayerMusic == 1;
            int took = 0, other = 0;
            Dictionary<string, bool> now = new Dictionary<string, bool>();
            Dictionary<string, bool> have = new Dictionary<string, bool>();
            if (refresh)
            {
                for (int i = 0; i < tracks.Count; i++) if (tracks[i].IsPlayer) have[tracks[i].Key] = true;
            }
            for (int f = 0; f < pf.Count; f++)
            {
                if (!all && TagReader.HasName(pf[f]) != wantNamed) { other++; continue; }
                string key = pf[f].ToLower();
                now[key] = true;
                took++;
                if (have.ContainsKey(key)) continue;
                for (int k = 0; k < es.Count; k++)
                {
                    int before = tracks.Count;
                    AddFileTrack(es[k], pf[f]);
                    for (int t = before; t < tracks.Count; t++) tracks[t].IsPlayer = true;
                }
            }
            if (refresh)
            {
                int gone = 0;
                for (int i = 0; i < tracks.Count; i++)
                {
                    if (!tracks[i].IsPlayer) continue;
                    bool g = !now.ContainsKey(tracks[i].Key);
                    if (g && !tracks[i].Gone) gone++;
                    tracks[i].Gone = g;
                }
                if (gone > 0) RadioLog.Info("[" + cfg.Name + "] " + gone.ToString() + " songs from the old music folder are no longer played");
            }
            if (all) { RadioLog.Info("[" + cfg.Name + "] the player's music: " + took.ToString() + " songs"); return; }
            TagReader.Save();
            RadioLog.Info("[" + cfg.Name + "] the player's music: " + took.ToString() + " songs " + (wantNamed ? "with" : "without")
                + " a name in their tags play here, " + other.ToString() + " go to the other station");
        }

        private static bool IsRooted(string path)
        {
            try { return System.IO.Path.IsPathRooted(path); }
            catch (Exception) { return true; }
        }

        private bool IsShipped(string file)
        {
            string f = file.ToLower();
            for (int i = 0; i < shippedRoots.Count; i++)
            {
                if (f.StartsWith(shippedRoots[i])) return true;
            }
            return false;
        }

        private void AddDir(List<string> dirs, string path, bool warnIfMissing, bool shipped)
        {
            try
            {
                string full = System.IO.Path.GetFullPath(path);
                if (shipped) shippedRoots.Add(full.TrimEnd('\\', '/').ToLower() + "\\");
                for (int i = 0; i < dirs.Count; i++)
                {
                    if (string.Equals(dirs[i], full, StringComparison.OrdinalIgnoreCase)) return;
                }
                if (warnIfMissing && !Directory.Exists(full))
                {
                    RadioLog.Debug("folder from channel.txt not there (the .dat files hold the shipped sounds): " + full);
                }
                dirs.Add(full);
            }
            catch (Exception)
            {
                if (warnIfMissing) RadioLog.Warn("folder from channel.txt is not a valid path: " + path);
            }
        }

        private bool IsExcluded(string folderName)
        {
            string n = folderName.ToLower();
            for (int i = 0; i < AlwaysExcluded.Length; i++)
            {
                if (n == AlwaysExcluded[i]) return true;
            }
            for (int i = 0; i < cfg.Exclude.Count; i++)
            {
                if (n == cfg.Exclude[i]) return true;
            }
            return false;
        }

        private void ScanDir(string dir, Dictionary<string, bool> seen, List<string> files)
        {
            try
            {
                string[] list = Directory.GetFiles(dir);
                for (int i = 0; i < list.Length; i++)
                {
                    string ext = System.IO.Path.GetExtension(list[i]).ToLower();
                    if (Array.IndexOf(Extensions, ext) < 0) continue;
                    string key = list[i].ToLower();
                    if (seen.ContainsKey(key)) continue;
                    seen[key] = true;
                    files.Add(list[i]);
                }

                string[] subs = Directory.GetDirectories(dir);
                for (int i = 0; i < subs.Length; i++)
                {
                    string name = new DirectoryInfo(subs[i]).Name;
                    if (IsExcluded(name)) continue;
                    ScanDir(subs[i], seen, files);
                }
            }
            catch (Exception e)
            {
                RadioLog.Error("scan of " + dir + " failed: " + e.Message);
            }
        }

        private static bool IsRoleWord(string s)
        {
            return s == "song" || s == "loop" || s == "talk" || s == "filler" || s == "buffer" || s == "both";
        }

        private List<PlaylistEntry> ReadPlaylist(string file)
        {
            List<PlaylistEntry> list = new List<PlaylistEntry>();
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception ex)
            {
                RadioLog.Error("could not read " + file + ": " + ex.Message);
                return list;
            }

            int adLines = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] parts = line.Split(';');
                for (int p = 0; p < parts.Length; p++) parts[p] = parts[p].Trim();
                if (parts[0].Length == 0) continue;

                PlaylistEntry e = new PlaylistEntry();
                e.Target = ConfigFile.Unquote(parts[0]);

                int first = 1;
                if (parts.Length > 1 && IsRoleWord(parts[1].ToLower()))
                {
                    string role = parts[1].ToLower();
                    first = 2;
                    if (role == "filler" || role == "buffer" || role == "both") { adLines++; continue; }
                    e.Role = role == "loop" ? EntryRole.Loop : (role == "talk" ? EntryRole.Talk : EntryRole.Song);
                }

                bool ok = true;
                for (int p = first; p < parts.Length && ok; p++)
                {
                    if (parts[p].Length == 0) continue;
                    if (!ApplySetting(e, parts[p].ToLower()))
                    {
                        RadioLog.Warn("[" + cfg.Name + "] playlist.txt line " + (i + 1).ToString() + ": bad setting '" + parts[p] + "', line skipped");
                        ok = false;
                    }
                }
                if (ok) list.Add(e);
            }
            if (adLines > 0)
            {
                RadioLog.Info("[" + cfg.Name + "] " + adLines.ToString() + " ad entries (filler, buffer, both) in playlist.txt ignored: ads are not supported yet");
            }
            return list;
        }

        private static bool ApplySetting(PlaylistEntry e, string t)
        {
            if (t == "once_per_day") { e.OncePerDay = true; return true; }
            if (t == "first") { e.First = true; return true; }

            int eq = t.IndexOf('=');
            if (eq > 0)
            {
                string key = t.Substring(0, eq).Trim();
                string val = t.Substring(eq + 1).Trim();
                double d;
                switch (key)
                {
                    case "weight":
                        if (!ParseNumber(val, out d) || d < 0.0) return false;
                        e.Weight = d; return true;
                    case "stint":
                        if (!ParseNumber(val, out d) || d <= 0.0) return false;
                        e.StintMinutes = d; return true;
                    case "in":
                        if (!ParseTime(val, out d) || d < 0.0) return false;
                        e.In = d; return true;
                    case "out":
                        if (!ParseTime(val, out d) || d <= 0.0) return false;
                        e.Out = d; return true;
                    case "fadein":
                        if (!ParseNumber(val, out d) || d < 0.0) return false;
                        e.FadeIn = d; return true;
                    case "fadeout":
                        if (!ParseNumber(val, out d) || d < 0.0) return false;
                        e.FadeOut = d; return true;
                    case "days":
                        {
                            string[] ds = val.Split(',');
                            int mask = 0;
                            for (int j = 0; j < ds.Length; j++)
                            {
                                int dn = ParseDay(ds[j]);
                                if (dn == 0) return false;
                                mask |= 1 << (dn - 1);
                            }
                            e.Days = mask;
                            return true;
                        }
                }
                return false;
            }

            int s, en;
            if (ParseHours(t, out s, out en)) { e.HoursStart = s; e.HoursEnd = en; return true; }
            return false;
        }

        private static bool ParseNumber(string v, out double d)
        {
            return double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        private static bool ParseTime(string v, out double seconds)
        {
            seconds = 0.0;
            int c = v.IndexOf(':');
            if (c < 0) return ParseNumber(v, out seconds);
            double m, s;
            if (!ParseNumber(v.Substring(0, c), out m) || !ParseNumber(v.Substring(c + 1), out s)) return false;
            seconds = m * 60.0 + s;
            return true;
        }

        private static bool ParseHours(string v, out int start, out int end)
        {
            start = -1;
            end = -1;
            string[] ab = v.Split('-');
            if (ab.Length != 2) return false;
            int a, b;
            if (!ParseClock(ab[0].Trim(), out a) || !ParseClock(ab[1].Trim(), out b)) return false;
            start = a;
            end = b;
            return true;
        }

        private static bool ParseClock(string v, out int minuteOfDay)
        {
            minuteOfDay = 0;
            string[] hm = v.Split(':');
            if (hm.Length != 2) return false;
            int h, m;
            if (!int.TryParse(hm[0], out h) || !int.TryParse(hm[1], out m)) return false;
            if (h < 0 || h > 24 || m < 0 || m > 59 || (h == 24 && m != 0)) return false;
            minuteOfDay = h * 60 + m;
            return true;
        }

        private void BuildFromEntry(PlaylistEntry e, List<string> files, Dictionary<string, bool> used, List<string> missing)
        {
            string t = e.Target;
            bool isFolder = t.EndsWith("\\") || t.EndsWith("/");
            int before = tracks.Count;

            if (isFolder)
            {
                string name = t.TrimEnd('\\', '/');
                string rooted = null;
                try
                {
                    if (System.IO.Path.IsPathRooted(name) && Directory.Exists(name)) rooted = System.IO.Path.GetFullPath(name);
                }
                catch (Exception) { }
                for (int f = 0; f < files.Count; f++)
                {
                    if (MatchesFolder(files[f], name, rooted))
                    {
                        used[files[f].ToLower()] = true;
                        AddFileTrack(e, files[f]);
                    }
                }
                if (tracks.Count == before) missing.Add(t + " (no files)");
                return;
            }

            string tl = t.ToLower();
            bool matched = false;
            for (int f = 0; f < files.Count; f++)
            {
                string fn = System.IO.Path.GetFileName(files[f]).ToLower();
                string fnx = System.IO.Path.GetFileNameWithoutExtension(files[f]).ToLower();
                if (fn == tl || fnx == tl || files[f].ToLower() == tl)
                {
                    matched = true;
                    used[files[f].ToLower()] = true;
                    AddFileTrack(e, files[f]);
                }
            }
            if (matched) return;

            AudioClip clip = FindGameClip(t);
            if (clip != null)
            {
                tracks.Add(EntryClipTrack(e, clip));
            }
            else if (!RadioSettings.ShippedMusic)
            {
                leftOut++;
            }
            else
            {
                missing.Add(t);
                missingEntries.Add(e);
            }
        }

        private static Track EntryClipTrack(PlaylistEntry e, AudioClip clip)
        {
            Track tr = new Track();
            tr.Key = "game:" + e.Target.ToLower();
            tr.Name = e.Target;
            tr.ClipName = e.Target;
            tr.Clip = clip;
            tr.Entry = e;
            return tr;
        }

        private void RetryMissing()
        {
            if (missingEntries.Count == 0 || missingTries >= MaxMissingTries) return;
            float now = Time.realtimeSinceStartup;
            if (now < nextMissingTry) return;
            nextMissingTry = now + 60f;
            missingTries++;

            gameClips = null;
            string found = "";
            for (int i = missingEntries.Count - 1; i >= 0; i--)
            {
                PlaylistEntry e = missingEntries[i];
                AudioClip clip = FindGameClip(e.Target);
                if (clip == null) continue;
                tracks.Add(EntryClipTrack(e, clip));
                missingEntries.RemoveAt(i);
                int sec = Mathf.RoundToInt(clip.length);
                found += (found.Length > 0 ? ", " : "") + e.Target + " " + (sec / 60).ToString() + ":" + (sec % 60).ToString("00");
            }
            if (found.Length > 0) RadioLog.Info("[" + cfg.Name + "] found later (try " + missingTries.ToString() + "): " + found);
            if (missingTries >= MaxMissingTries && missingEntries.Count > 0)
            {
                string left = "";
                for (int i = 0; i < missingEntries.Count; i++) left += (i > 0 ? ", " : "") + missingEntries[i].Target;
                RadioLog.Warn("[" + cfg.Name + "] still not found after " + MaxMissingTries.ToString() + " tries, not looked for again: " + left);
            }
        }

        private static bool MatchesFolder(string file, string name, string rooted)
        {
            if (rooted != null)
            {
                string dir = System.IO.Path.GetDirectoryName(file) ?? "";
                string r = rooted.TrimEnd('\\', '/');
                return dir.Equals(r, StringComparison.OrdinalIgnoreCase)
                    || dir.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
            }
            string d = ("\\" + (System.IO.Path.GetDirectoryName(file) ?? "").Replace('/', '\\') + "\\").ToLower();
            string n = ("\\" + name.Replace('/', '\\').Trim('\\') + "\\").ToLower();
            return d.IndexOf(n) >= 0;
        }

        private bool IsExcludedClip(string name)
        {
            if (cfg.ExcludeClips.Count == 0 || string.IsNullOrEmpty(name)) return false;
            string n = name.Trim().ToLower();
            for (int i = 0; i < cfg.ExcludeClips.Count; i++)
            {
                if (n == cfg.ExcludeClips[i]) return true;
            }
            return false;
        }

        private void AddFileTrack(PlaylistEntry e, string path)
        {
            if (IsExcludedClip(System.IO.Path.GetFileNameWithoutExtension(path))) return;
            if (!RadioSettings.ShippedMusic && IsShipped(path))
            {
                skippedShipped++;
                return;
            }
            if (!haveFfmpeg && !IsDirectOgg(path))
            {
                skippedNoFfmpeg++;
                return;
            }
            Track tr = new Track();
            tr.Key = path.ToLower();
            tr.Name = System.IO.Path.GetFileName(path);
            tr.Path = path;
            tr.Entry = e;
            tracks.Add(tr);
        }

        private AudioClip FindGameClip(string name)
        {
            if (gameClips == null)
            {
                gameClips = new Dictionary<string, AudioClip>();
                UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(AudioClip));
                for (int i = 0; i < all.Length; i++)
                {
                    AudioClip c = all[i] as AudioClip;
                    if (c == null || string.IsNullOrEmpty(c.name)) continue;
                    string k = c.name.ToLower();
                    if (!gameClips.ContainsKey(k)) gameClips[k] = c;
                }
                RadioLog.Debug("[" + cfg.Name + "] " + gameClips.Count.ToString() + " audio clips are loaded in the game");
            }
            AudioClip found;
            return gameClips.TryGetValue(name.ToLower(), out found) ? found : null;
        }

        private static bool SplitListRef(string v, out string path, out string list, out string prefix)
        {
            path = ""; list = ""; prefix = "";
            string[] p = v.Split(':');
            if (p.Length < 2) return false;
            path = p[0].Trim();
            list = p[1].Trim();
            if (p.Length > 2) prefix = p[2].Trim().ToLower();
            return path.Length > 0 && list.Length > 0;
        }

        private ArrayList GetGameList(string path, string list)
        {
            GameObject go = GameObject.Find(path);
            if (go == null)
            {
                RadioLog.Warn("[" + cfg.Name + "] the game object " + path + " was not found, its list " + list + " is not used");
                return null;
            }
            PlayMakerArrayListProxy[] px = go.GetComponents<PlayMakerArrayListProxy>();
            for (int i = 0; i < px.Length; i++)
            {
                if (px[i].referenceName == list) return px[i].arrayList;
            }
            RadioLog.Warn("[" + cfg.Name + "] the list " + list + " was not found on " + path);
            return null;
        }

        private Track ClipTrack(AudioClip clip)
        {
            Track tr = new Track();
            tr.Key = "game:" + clip.name.ToLower();
            tr.Name = clip.name;
            tr.ClipName = clip.name;
            tr.Clip = clip;
            tr.Entry = new PlaylistEntry();
            tr.Entry.Target = clip.name;
            return tr;
        }

        private int AddGameLists()
        {
            int added = 0;
            Dictionary<string, int> byName = new Dictionary<string, int>();
            Dictionary<string, bool> already = new Dictionary<string, bool>();
            for (int i = 0; i < tracks.Count; i++) already[tracks[i].Key] = true;
            for (int g = 0; g < cfg.GameLists.Count; g++)
            {
                string path, list, prefix;
                if (!SplitListRef(cfg.GameLists[g], out path, out list, out prefix))
                {
                    RadioLog.Warn("[" + cfg.Name + "] game_list '" + cfg.GameLists[g] + "' is not 'object : list', ignored");
                    continue;
                }
                ArrayList al = GetGameList(path, list);
                if (al == null) continue;
                for (int i = 0; i < al.Count; i++)
                {
                    AudioClip c = al[i] as AudioClip;
                    if (c == null || string.IsNullOrEmpty(c.name)) continue;
                    if (prefix.Length > 0 && !c.name.ToLower().StartsWith(prefix)) continue;
                    if (IsExcludedClip(c.name)) continue;
                    if (c.name.ToLower().StartsWith("ad_")) continue;
                    if (already.ContainsKey("game:" + c.name.ToLower())) continue;
                    string k = c.name.ToLower();
                    int at;
                    if (byName.TryGetValue(k, out at)) { tracks[at].Entry.Weight += 1.0; continue; }
                    byName[k] = tracks.Count;
                    tracks.Add(ClipTrack(c));
                    added++;
                }
            }
            return added;
        }

        private void AddAds()
        {
            Dictionary<string, bool> seenAd = new Dictionary<string, bool>();
            for (int g = 0; g < cfg.AdLists.Count; g++)
            {
                string path, list, prefix;
                if (!SplitListRef(cfg.AdLists[g], out path, out list, out prefix))
                {
                    RadioLog.Warn("[" + cfg.Name + "] ad_list '" + cfg.AdLists[g] + "' is not 'object : list', ignored");
                    continue;
                }
                ArrayList al = GetGameList(path, list);
                if (al == null) continue;
                for (int i = 0; i < al.Count; i++)
                {
                    AudioClip c = al[i] as AudioClip;
                    if (c == null || string.IsNullOrEmpty(c.name)) continue;
                    if (prefix.Length > 0 && !c.name.ToLower().StartsWith(prefix)) continue;
                    if (IsExcludedClip(c.name)) continue;
                    string k = "game:" + c.name.ToLower();
                    if (seenAd.ContainsKey(k)) continue;
                    seenAd[k] = true;
                    Track tr = ClipTrack(c);
                    tr.IsAd = true;
                    ads.Add(tracks.Count);
                    tracks.Add(tr);
                }
            }

            for (int g = 0; g < cfg.BundleAds.Count; g++)
            {
                string[] parts = cfg.BundleAds[g].Split(':');
                string pre = parts.Length > 1 ? parts[1].Trim().ToLower() : "";
                AudioClip[] bc = RadioStations.BundleClips(parts[0]);
                for (int i = 0; i < bc.Length; i++)
                {
                    AudioClip c = bc[i];
                    if (c == null || string.IsNullOrEmpty(c.name)) continue;
                    if (pre.Length > 0 && !c.name.ToLower().StartsWith(pre)) continue;
                    string k = "game:" + c.name.ToLower();
                    if (seenAd.ContainsKey(k)) continue;
                    seenAd[k] = true;
                    seenAd["name:" + c.name.ToLower()] = true;
                    Track tr = ClipTrack(c);
                    tr.IsAd = true;
                    ads.Add(tracks.Count);
                    tracks.Add(tr);
                }
            }
            for (int f = 0; f < cfg.AdFolders.Count; f++)
            {
                string dir = cfg.AdFolders[f];
                if (!IsRooted(dir)) dir = System.IO.Path.Combine(cfg.Dir, dir);
                if (!Directory.Exists(dir))
                {
                    RadioLog.Debug("[" + cfg.Name + "] ad folder not there (the .dat files hold the ads): " + dir);
                    continue;
                }
                string[] list;
                try { list = Directory.GetFiles(dir); }
                catch (Exception) { continue; }
                Array.Sort(list, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < list.Length; i++)
                {
                    string ext = System.IO.Path.GetExtension(list[i]).ToLower();
                    if (Array.IndexOf(Extensions, ext) < 0) continue;
                    if (IsExcludedClip(System.IO.Path.GetFileNameWithoutExtension(list[i]))) continue;
                    if (!haveFfmpeg && !IsDirectOgg(list[i])) { skippedNoFfmpeg++; continue; }
                    string k = list[i].ToLower();
                    if (seenAd.ContainsKey(k) || seenAd.ContainsKey("name:" + System.IO.Path.GetFileNameWithoutExtension(list[i]).ToLower())) continue;
                    seenAd[k] = true;
                    Track tr = new Track();
                    tr.Key = k;
                    tr.Name = System.IO.Path.GetFileName(list[i]);
                    tr.Path = list[i];
                    tr.Entry = new PlaylistEntry();
                    tr.Entry.Target = tr.Name;
                    tr.IsAd = true;
                    ads.Add(tracks.Count);
                    tracks.Add(tr);
                }
            }
        }

        private static int ParseDay(string d)
        {
            switch (d.Trim().ToLower())
            {
                case "mon": return 1;
                case "tue": return 2;
                case "wed": return 3;
                case "thu": return 4;
                case "fri": return 5;
                case "sat": return 6;
                case "sun": return 7;
            }
            return 0;
        }

        private void LoadSchedule()
        {
            string file = System.IO.Path.Combine(cfg.Dir, "programmes.txt");
            if (!File.Exists(file)) return;
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch (Exception ex)
            {
                RadioLog.Error("could not read " + file + ": " + ex.Message);
                return;
            }
            string owner = "";
            Dictionary<string, ArrayList> lists = new Dictionary<string, ArrayList>();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.ToLower().StartsWith("owner"))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) owner = line.Substring(eq + 1).Trim();
                    continue;
                }
                string[] p = line.Split(';');
                int day = p.Length == 3 ? ParseDay(p[0]) : 0;
                int hour;
                if (day == 0 || !int.TryParse(p[1].Trim(), out hour) || hour < 0 || hour > 23 || owner.Length == 0)
                {
                    RadioLog.Warn("[" + cfg.Name + "] programmes.txt line " + (i + 1).ToString() + " not understood, skipped");
                    continue;
                }
                ScheduleItem item = new ScheduleItem();
                item.Day = day;
                item.Hour = hour;
                item.Key = "programme:" + day.ToString() + ":" + hour.ToString();
                string[] parts = p[2].Split('+');
                for (int k = 0; k < parts.Length; k++)
                {
                    string[] li = parts[k].Trim().Split(' ');
                    int index;
                    if (li.Length != 2 || !int.TryParse(li[1], out index))
                    {
                        RadioLog.Warn("[" + cfg.Name + "] programmes.txt line " + (i + 1).ToString() + ": part '" + parts[k].Trim() + "' not understood");
                        continue;
                    }
                    ArrayList al;
                    if (!lists.TryGetValue(li[0], out al))
                    {
                        al = GetGameList(owner, li[0]);
                        lists[li[0]] = al;
                    }
                    if (al == null || index < 0 || index >= al.Count) continue;
                    AudioClip c = al[index] as AudioClip;
                    if (c == null || IsExcludedClip(c.name)) continue;
                    Track tr = ClipTrack(c);
                    tr.Scheduled = true;
                    tr.Entry.Role = li[0].ToLower() == "programs" ? EntryRole.Talk : EntryRole.Song;
                    item.Parts.Add(tracks.Count);
                    tracks.Add(tr);
                }
                if (item.Parts.Count > 0) schedule.Add(item);
            }
        }

        private ScheduleItem DueProgramme()
        {
            if (schedule.Count == 0) return null;
            GameClock.Refresh();
            if (!GameClock.Ready || GameClock.Day == 0) return null;
            int h = GameClock.Hours;
            for (int i = 0; i < schedule.Count; i++)
            {
                ScheduleItem s = schedule[i];
                if (s.Day != GameClock.Day) continue;
                if (h < s.Hour || h >= s.Hour + 2) continue;
                if (playedToday.ContainsKey(s.Key)) continue;
                return s;
            }
            return null;
        }

        private int AdEveryNow()
        {
            int every = cfg.AdEverySetting ? RadioSettings.ToiveAdEvery : cfg.AdEvery;
            if (every < 0)
            {
                if (randomGap < 0) randomGap = rnd.Next(4, 11);
                every = randomGap;
            }
            return every;
        }

        public bool HasAds { get { return ads.Count > 0 && AdEveryNow() > 0; } }

        public int TakeBufferAd()
        {
            if (!HasAds) return -1;
            return PickAd();
        }

        public void PutBack(int idx)
        {
            pending = idx;
        }

        public bool HasPlayerMusic { get { return cfg.PlayerMusic != 0; } }

        public void ReloadEverything()
        {
            history.Clear();
            playedToday.Clear();
            Scan();
            RadioLog.Info("[" + cfg.Name + "] everything reloaded, play history cleared");
        }

        public void ReloadPlayerMusic()
        {
            pending = -1;
            if (cfg.PlayerMusic == 0) return;
            PlayerMusic(true);
            RadioLog.Info("[" + cfg.Name + "] music reloaded from the folder list");
        }

        private int PickAd()
        {
            if (ads.Count == 1) return ads[0];
            int r = rnd.Next(ads.Count);
            if (ads[r] == lastAd) r = (r + 1) % ads.Count;
            return ads[r];
        }

        private int ClockMinute()
        {
            GameClock.Refresh();
            if (!GameClock.Ready)
            {
                if (!warnedNoClock)
                {
                    warnedNoClock = true;
                    RadioLog.Warn("[" + cfg.Name + "] the game clock was not found, the hours in playlist.txt are ignored for now");
                }
                return -1;
            }
            return GameClock.MinuteOfDay;
        }

        private void CheckDay()
        {
            GameClock.Refresh();
            if (!GameClock.Ready) return;
            bool changed;
            if (GameClock.Day != 0) changed = GameClock.Day != lastDay;
            else changed = GameClock.Hours < lastHour;
            lastDay = GameClock.Day;
            lastHour = GameClock.Hours;
            if (changed && playedToday.Count > 0)
            {
                playedToday.Clear();
                RadioLog.Debug("[" + cfg.Name + "] a new day, once_per_day starts over");
            }
        }

        public int Peek()
        {
            if (pending >= 0 && tracks[pending].Gone) pending = -1;
            if (pending >= 0)
            {
                int minute = ClockMinute();
                if (minute >= 0 && !tracks[pending].Entry.Allows(minute)) pending = -1;
                else if (pending >= 0 && !tracks[pending].Entry.AllowsDay(GameClock.Ready ? GameClock.Day : 0)) pending = -1;
            }
            if (pending < 0) pending = Pick();
            return pending;
        }

        public int Take()
        {
            RetryMissing();
            CheckDay();
            if (queued.Count > 0)
            {
                int q = queued[0];
                queued.RemoveAt(0);
                return q;
            }
            ScheduleItem due = DueProgramme();
            if (due != null)
            {
                playedToday[due.Key] = true;
                for (int i = 1; i < due.Parts.Count; i++) queued.Add(due.Parts[i]);
                RadioLog.Info("[" + cfg.Name + "] talk programme starts: " + tracks[due.Parts[0]].Name);
                return due.Parts[0];
            }
            int every = AdEveryNow();
            if (every > 0 && ads.Count > 0 && songsSinceAd >= every) return PickAd();

            int idx = Peek();
            pending = -1;
            return idx;
        }

        public void MarkPlayed(int idx)
        {
            history.RecordPlay(tracks[idx].Key);
            history.Save();
            if (tracks[idx].Entry.OncePerDay) playedToday[tracks[idx].Key] = true;
            if (tracks[idx].IsAd)
            {
                songsSinceAd = 0;
                lastAd = idx;
                randomGap = -1;
            }
            else if (!tracks[idx].Scheduled) songsSinceAd++;
        }

        private static void Strength(int level, out int window, out double k, out double recentFactor)
        {
            switch (level)
            {
                case 0: window = 1; k = 0.0; recentFactor = 1.0; break;
                case 2: window = 5; k = 0.7; recentFactor = 0.10; break;
                case 3: window = 8; k = 1.5; recentFactor = 0.05; break;
                case 4: window = 0; k = 0.0; recentFactor = 0.0; break;
                default: window = 3; k = 0.3; recentFactor = 0.20; break;
            }
        }

        // on air: at least one playlist line allows this time (no playlist: always)
        private bool OnAir(int minute)
        {
            if (listed.Count == 0) return true;
            for (int i = 0; i < listed.Count; i++) if (listed[i].Allows(minute)) return true;
            return false;
        }

        private void Collect(List<int> list, int minute, bool useOnce)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks[i].IsAd || tracks[i].Scheduled || tracks[i].Gone) continue;
                PlaylistEntry e = tracks[i].Entry;
                if (e.Weight <= 0.0) continue;
                if (!e.AllowsDay(GameClock.Ready ? GameClock.Day : 0)) continue;
                if (minute >= 0 && !e.Allows(minute)) continue;
                if (minute >= 0 && tracks[i].Unlisted && !OnAir(minute)) continue;
                if (useOnce && e.OncePerDay && playedToday.ContainsKey(tracks[i].Key)) continue;
                list.Add(i);
            }
        }

        private static int LastPos(List<int> list, int value)
        {
            for (int i = list.Count - 1; i >= 0; i--) { if (list[i] == value) return i; }
            return -1;
        }

        private int Choose(int idx)
        {
            recent.Add(idx);
            while (recent.Count > RecentMax) recent.RemoveAt(0);
            return idx;
        }

        private int Pick()
        {
            CheckDay();
            int n = tracks.Count;
            if (n == 0) return -1;

            int minute = ClockMinute();
            List<int> cand = new List<int>();
            Collect(cand, minute, true);
            if (cand.Count == 0) return -1;

            for (int c = 0; c < cand.Count; c++)
            {
                if (tracks[cand[c]].Entry.First) return Choose(cand[c]);
            }
            if (cand.Count == 1) return Choose(cand[0]);

            int window;
            double k;
            double recentFactor;
            Strength(cfg.RepeatAvoidance, out window, out k, out recentFactor);
            if (cfg.RepeatAvoidance == 4) window = (cand.Count * 4) / 5;
            if (window > cand.Count - 1) window = cand.Count - 1;

            long now = PlayHistory.Now();
            double[] eff = new double[cand.Count];
            double min = double.MaxValue;
            for (int c = 0; c < cand.Count; c++)
            {
                eff[c] = history.Effective(tracks[cand[c]].Key, now);
                if (eff[c] < min) min = eff[c];
            }

            double[] w = new double[cand.Count];
            double total = 0.0;
            for (int c = 0; c < cand.Count; c++)
            {
                double wi = tracks[cand[c]].Entry.Weight;
                if (k > 0.0) wi *= 1.0 / (1.0 + k * (eff[c] - min));

                int pos = LastPos(recent, cand[c]);
                if (pos >= 0)
                {
                    int back = recent.Count - pos;
                    if (back == 1) wi = 0.0;
                    else if (back <= window) wi *= recentFactor;
                }
                w[c] = wi;
                total += wi;
            }

            int chosen = -1;
            if (total > 0.0)
            {
                double r = rnd.NextDouble() * total;
                for (int c = 0; c < cand.Count; c++)
                {
                    if (w[c] <= 0.0) continue;
                    r -= w[c];
                    chosen = cand[c];
                    if (r < 0.0) break;
                }
            }
            if (chosen < 0)
            {
                int last = recent.Count > 0 ? recent[recent.Count - 1] : -1;
                chosen = cand[0] == last ? cand[1] : cand[0];
            }
            return Choose(chosen);
        }
    }
}
