using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PaskaFM
{
    public class HistoryEntry
    {
        public double Count;
        public long Updated;
    }

    public class PlayHistory
    {
        private const double HalfLifeDays = 14.0;
        private const long PruneSeconds = 60L * 24L * 3600L;

        private Dictionary<string, HistoryEntry> entries = new Dictionary<string, HistoryEntry>();
        private string file;
        private bool saveFailedReported;

        public int EntryCount { get { return entries.Count; } }

        public PlayHistory(string file)
        {
            this.file = file;
        }

        public static long Now()
        {
            TimeSpan t = DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (long)t.TotalSeconds;
        }

        public void Load()
        {
            entries.Clear();
            if (!File.Exists(file)) return;
            try
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string l = lines[i].Trim();
                    if (l.Length == 0 || l[0] == '#') continue;
                    int a = l.IndexOf('|');
                    if (a < 0) continue;
                    int b = l.IndexOf('|', a + 1);
                    if (b < 0) continue;

                    double count;
                    long updated;
                    if (!double.TryParse(l.Substring(0, a), NumberStyles.Float, CultureInfo.InvariantCulture, out count)) continue;
                    if (!long.TryParse(l.Substring(a + 1, b - a - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out updated)) continue;
                    string key = l.Substring(b + 1);
                    if (key.Length == 0 || count < 0) continue;

                    HistoryEntry e = new HistoryEntry();
                    e.Count = count;
                    e.Updated = updated;
                    entries[key] = e;
                }
            }
            catch (Exception ex)
            {
                RadioLog.Warn("could not read history file, starting fresh: " + ex.Message);
                entries.Clear();
            }
        }

        public double Effective(string key, long now)
        {
            HistoryEntry e;
            if (!entries.TryGetValue(key, out e)) return 0.0;
            double days = (now - e.Updated) / 86400.0;
            if (days < 0.0) days = 0.0;
            return e.Count * Math.Pow(0.5, days / HalfLifeDays);
        }

        public void RecordPlay(string key)
        {
            long now = Now();
            double eff = Effective(key, now);
            HistoryEntry e;
            if (!entries.TryGetValue(key, out e))
            {
                e = new HistoryEntry();
                entries[key] = e;
            }
            e.Count = eff + 1.0;
            e.Updated = now;
        }

        public int Prune(Dictionary<string, bool> known)
        {
            long now = Now();
            List<string> remove = new List<string>();
            foreach (KeyValuePair<string, HistoryEntry> kv in entries)
            {
                if (known.ContainsKey(kv.Key)) continue;
                if (now - kv.Value.Updated < PruneSeconds) continue;
                if (File.Exists(kv.Key)) continue;
                remove.Add(kv.Key);
            }
            for (int i = 0; i < remove.Count; i++) entries.Remove(remove[i]);
            if (remove.Count > 0) Save();
            return remove.Count;
        }

        public void Clear()
        {
            entries.Clear();
            try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { }
        }

        public void Save()
        {
            try
            {
                List<string> lines = new List<string>();
                lines.Add("# Paska FM play history. Delete this file to reset. Format: count|last update (unix seconds)|path");
                foreach (KeyValuePair<string, HistoryEntry> kv in entries)
                {
                    lines.Add(kv.Value.Count.ToString("0.####", CultureInfo.InvariantCulture) + "|"
                        + kv.Value.Updated.ToString(CultureInfo.InvariantCulture) + "|" + kv.Key);
                }
                File.WriteAllLines(file, lines.ToArray(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                if (!saveFailedReported)
                {
                    saveFailedReported = true;
                    RadioLog.Warn("could not write history file: " + ex.Message);
                }
            }
        }
    }
}
