using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PaskaFM
{
    public static class TagReader
    {
        private const int HeadBytes = 262144;
        private const int TailBytes = 262144;

        private static Dictionary<string, bool> cache;
        private static string cacheFile;
        private static bool dirty;

        public static void Open(string assetsDir)
        {
            cacheFile = Path.Combine(assetsDir, "player_tags.txt");
            cache = new Dictionary<string, bool>();
            try
            {
                if (File.Exists(cacheFile))
                {
                    string[] lines = File.ReadAllLines(cacheFile);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        int t = lines[i].LastIndexOf('\t');
                        if (t <= 0) continue;
                        cache[lines[i].Substring(0, t)] = lines[i].Substring(t + 1) == "1";
                    }
                }
            }
            catch (Exception e) { RadioLog.Warn("player_tags.txt could not be read: " + e.Message); }
        }

        public static void ForgetAll()
        {
            if (cache != null) cache.Clear();
            dirty = false;
            try { if (cacheFile != null && File.Exists(cacheFile)) File.Delete(cacheFile); } catch (Exception) { }
        }

        public static void Save()
        {
            if (!dirty || cache == null || cacheFile == null) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, bool> kv in cache) sb.Append(kv.Key).Append('\t').Append(kv.Value ? "1" : "0").Append("\r\n");
                File.WriteAllText(cacheFile, sb.ToString());
                dirty = false;
            }
            catch (Exception e) { RadioLog.Warn("player_tags.txt could not be written: " + e.Message); }
        }

        public static bool HasName(string path)
        {
            string key;
            try
            {
                FileInfo fi = new FileInfo(path);
                key = path.ToLower() + "|" + fi.Length.ToString() + "|" + fi.LastWriteTimeUtc.Ticks.ToString();
            }
            catch (Exception) { return false; }
            if (cache == null) cache = new Dictionary<string, bool>();
            bool known;
            if (cache.TryGetValue(key, out known)) return known;

            bool named = false;
            try { named = Read(path); }
            catch (Exception) { named = false; }
            cache[key] = named;
            dirty = true;
            return named;
        }

        private static bool Read(string path)
        {
            string ext = Path.GetExtension(path).ToLower();
            byte[] head;
            byte[] tail = null;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int n = (int)Math.Min(fs.Length, HeadBytes);
                head = new byte[n];
                ReadFully(fs, head, n);
                if (fs.Length > HeadBytes && (ext == ".mp3" || ext == ".m4a" || ext == ".aac" || ext == ".mp4"))
                {
                    int m = (int)Math.Min(fs.Length - HeadBytes, TailBytes);
                    tail = new byte[m];
                    fs.Seek(fs.Length - m, SeekOrigin.Begin);
                    ReadFully(fs, tail, m);
                }
                else if (ext == ".mp3") tail = head;
            }

            if (ext == ".mp3") return Id3v2(head) || Id3v1(tail);
            if (ext == ".ogg" || ext == ".oga" || ext == ".opus" || ext == ".flac") return Vorbis(head);
            if (ext == ".m4a" || ext == ".aac" || ext == ".mp4") return Mp4(head) || (tail != null && Mp4(tail));
            return false;
        }

        private static void ReadFully(FileStream fs, byte[] buf, int n)
        {
            int got = 0;
            while (got < n)
            {
                int r = fs.Read(buf, got, n - got);
                if (r <= 0) break;
                got += r;
            }
        }

        private static bool Id3v2(byte[] b)
        {
            if (b.Length < 10 || b[0] != 'I' || b[1] != 'D' || b[2] != '3') return false;
            int ver = b[3];
            int size = (b[6] << 21) | (b[7] << 14) | (b[8] << 7) | b[9];
            int end = Math.Min(b.Length, 10 + size);
            int p = 10;
            if ((b[5] & 0x40) != 0 && ver >= 3 && p + 4 <= end)
            {
                int ext = ver == 4 ? ((b[p] << 21) | (b[p + 1] << 14) | (b[p + 2] << 7) | b[p + 3]) : (((b[p] << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3]) + 4);
                p += ext;
            }
            int idLen = ver == 2 ? 3 : 4;
            int hdr = ver == 2 ? 6 : 10;
            while (p + hdr <= end)
            {
                if (b[p] == 0) break;
                string id = Encoding.ASCII.GetString(b, p, idLen);
                int fsz;
                if (ver == 2) fsz = (b[p + 3] << 16) | (b[p + 4] << 8) | b[p + 5];
                else if (ver == 4) fsz = (b[p + 4] << 21) | (b[p + 5] << 14) | (b[p + 6] << 7) | b[p + 7];
                else fsz = (b[p + 4] << 24) | (b[p + 5] << 16) | (b[p + 6] << 8) | b[p + 7];
                if (fsz <= 0) break;
                if (id == "TIT2" || id == "TPE1" || id == "TT2" || id == "TP1")
                {
                    for (int i = p + hdr + 1; i < p + hdr + fsz && i < end; i++) if (b[i] > 32) return true;
                }
                p += hdr + fsz;
            }
            return false;
        }

        private static bool Id3v1(byte[] b)
        {
            if (b == null || b.Length < 128) return false;
            int s = b.Length - 128;
            if (b[s] != 'T' || b[s + 1] != 'A' || b[s + 2] != 'G') return false;
            for (int i = s + 3; i < s + 63; i++) if (b[i] > 32) return true;
            return false;
        }

        private static bool Vorbis(byte[] b)
        {
            return Field(b, "title=") || Field(b, "artist=");
        }

        private static bool Field(byte[] b, string name)
        {
            int n = name.Length;
            for (int i = 4; i + n < b.Length; i++)
            {
                bool hit = true;
                for (int k = 0; k < n; k++)
                {
                    int c = b[i + k];
                    if (c >= 'A' && c <= 'Z') c += 32;
                    if (c != name[k]) { hit = false; break; }
                }
                if (!hit) continue;

                int len = b[i - 4] | (b[i - 3] << 8) | (b[i - 2] << 16) | (b[i - 1] << 24);
                if (len > n && len < 100000) return true;
            }
            return false;
        }

        private static bool Mp4(byte[] b)
        {
            for (int i = 0; i + 24 < b.Length; i++)
            {
                if (b[i] != 0xA9) continue;
                bool nam = b[i + 1] == 'n' && b[i + 2] == 'a' && b[i + 3] == 'm';
                bool art = b[i + 1] == 'A' && b[i + 2] == 'R' && b[i + 3] == 'T';
                if (!nam && !art) continue;
                int d = i + 4;
                if (b[d + 4] != 'd' || b[d + 5] != 'a' || b[d + 6] != 't' || b[d + 7] != 'a') continue;
                int size = (b[d] << 24) | (b[d + 1] << 16) | (b[d + 2] << 8) | b[d + 3];
                if (size > 16) return true;
            }
            return false;
        }
    }
}
