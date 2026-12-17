using System;
using System.Collections.Generic;
using System.IO;
using MSCLoader;
using UnityEngine;

namespace PaskaFM
{
    public static class RadioSettings
    {
        public static bool ShippedMusic = true;

        public static List<string> MusicFolders = new List<string>();

        public static SettingsKeybind SkipKey;
        public static SettingsSliderInt ToiveAds;
        public static int ToiveAdEvery
        {
            get
            {
                int v = ToiveAds != null ? ToiveAds.GetValue() : 2;
                if (v <= 0) return 0;
                if (v >= 8) return -1;
                return v + 3;
            }
        }
    }

    public class PaskaFMMod : Mod
    {
        public const int BUILD = 30;

        public override string ID { get { return "PaskaFM"; } }
        public override string Name { get { return "Paska FM"; } }
        public override byte[] Icon { get { return PaskaFMIcon.Png(); } }
        public override string Version { get { return "1.0"; } }
        public override string Author { get { return "id3m"; } }
        public override string Description { get { return "Pirate radio. Three stations on every radio: Alivieskan, Oma Radio (your own music folders, any format) and Paska FM (techno, 18-04). Radios fade with distance."; } }
        public override Game SupportedGames { get { return Game.MySummerCar; } }

        private SettingsCheckBox cbShipped;
        private SettingsCheckBox cbWheel;
        private SettingsCheckBox cbTuneWheel;
        private SettingsCheckBox cbBoombox;
        private SettingsTextBox tbMusic;

        private const int MaxFolders = 10;
        private SettingsText folderNote;
        private ModSetting[] rowGroup = new ModSetting[MaxFolders];
        private SettingsText[] rowText = new SettingsText[MaxFolders];
        private SettingsCheckBox[] rowTick = new SettingsCheckBox[MaxFolders];

        public override void ModSetup()
        {
            SetupFunction(Setup.OnLoad, Mod_OnLoad);
            SetupFunction(Setup.OnSave, Mod_OnSave);
            SetupFunction(Setup.ModSettings, Mod_Settings);
        }

        private void Mod_Settings()
        {
            MSCLoader.Settings.AddHeader("Your music (Oma Radio)", false, true);
            tbMusic = MSCLoader.Settings.AddTextBox("PR_MusicFolder", "", "", "Paste a folder path, e.g. D:\\Music", true);
            MSCLoader.Settings.AddButton("Add", AddMusicFolder, true);
            folderNote = MSCLoader.Settings.AddText("", false);
            for (int i = 0; i < MaxFolders; i++)
            {
                rowGroup[i] = MSCLoader.Settings.CreateGroup(true, false);
                rowText[i] = MSCLoader.Settings.AddText("", false);
                rowTick[i] = MSCLoader.Settings.AddCheckBox("PR_FolderOn" + i.ToString(), "", true, null, false);
                MSCLoader.Settings.EndGroup();
            }
            MSCLoader.Settings.AddButton("Reload music", ReloadMusic, true);
            LoadFolders();
            ShowFolders();

            MSCLoader.Settings.AddHeader("Oma Radio", false, true);
            RadioSettings.ToiveAds = MSCLoader.Settings.AddSlider("PR_ToiveAds", "Ads on Oma Radio", 0, 8, 2, null,
                new string[] { "none", "after every 4 songs", "after every 5 songs", "after every 6 songs", "after every 7 songs",
                    "after every 8 songs", "after every 9 songs", "after every 10 songs", "random (4 to 10 songs)" }, true);
            MSCLoader.Settings.AddButton("Skip the song on Oma Radio", RadioStations.SkipOmaRadio, true);
            try { RadioSettings.SkipKey = Keybind.Add("PR_SkipKey", "Skip the song on Oma Radio", KeyCode.None); }
            catch (Exception e) { RadioLog.Warn("the skip key could not be created: " + e.Message); }
            MSCLoader.Settings.AddText("Ads are never skipped: they cover the loading of the next song.", true);

            MSCLoader.Settings.AddHeader("Additional settings (require reload)", false, true);
            cbShipped = MSCLoader.Settings.AddCheckBox("PR_ShippedMusic", "Play the music and ads that come with the mod", true, null, true);
            cbWheel = MSCLoader.Settings.AddCheckBox("PR_WheelUp", "Volume wheel: scroll up = louder (the game has it backwards)", true, null, true);
            cbTuneWheel = MSCLoader.Settings.AddCheckBox("PR_TuneWheel", "Tuning wheel: turn the other way round", false, null, true);
            cbBoombox = MSCLoader.Settings.AddCheckBox("PR_Boombox", "Improved boombox texture", true, null, true);

            MSCLoader.Settings.AddHeader("Debugging", true, true);
            RadioLog.ShowInConsole = MSCLoader.Settings.AddCheckBox("PR_ShowLog", "Show what the radio does in the console", false, null, true);
            MSCLoader.Settings.AddButton("Reload everything (Oma Radio from scratch, its play history cleared)", ReloadEverything, true);
            MSCLoader.Settings.AddText("Off: those lines go only into the game's log file (output_log.txt). Warnings and errors always show.", true);
        }

        private string FoldersFile()
        {
            return Path.Combine(ModLoader.GetModAssetsFolder(this), "music_folders.txt");
        }

        private void LoadFolders()
        {
            RadioSettings.MusicFolders.Clear();
            try
            {
                string f = FoldersFile();
                if (File.Exists(f))
                {
                    string[] lines = File.ReadAllLines(f);
                    for (int i = 0; i < lines.Length && RadioSettings.MusicFolders.Count < MaxFolders; i++)
                    {
                        string p = lines[i].Trim();
                        if (p.Length > 0 && !HasFolder(p)) RadioSettings.MusicFolders.Add(p);
                    }
                }
            }
            catch (Exception e) { RadioLog.Error("could not read music_folders.txt: " + e.Message); }

            string old = BoxValue();
            if (old.Length > 0 && RadioSettings.MusicFolders.Count == 0 && Directory.Exists(old))
            {
                RadioSettings.MusicFolders.Add(old);
                SaveFolders();
                tbMusic.SetValue("");
            }
        }

        private void SaveFolders()
        {
            try { File.WriteAllLines(FoldersFile(), RadioSettings.MusicFolders.ToArray()); }
            catch (Exception e) { RadioLog.Error("could not save music_folders.txt: " + e.Message); }
        }

        private bool HasFolder(string p)
        {
            string a = p.TrimEnd('\\', '/');
            for (int i = 0; i < RadioSettings.MusicFolders.Count; i++)
                if (string.Equals(RadioSettings.MusicFolders[i].TrimEnd('\\', '/'), a, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private string BoxValue()
        {
            return tbMusic != null ? ConfigFile.Unquote((tbMusic.GetValue() ?? "").Trim()) : "";
        }

        private void ShowFolders()
        {
            for (int i = 0; i < MaxFolders; i++)
            {
                bool on = i < RadioSettings.MusicFolders.Count;
                if (rowGroup[i] == null) continue;
                rowText[i].SetValue(on ? ShortPath(RadioSettings.MusicFolders[i]) : "");
                rowTick[i].SetValue(true);
                rowGroup[i].SetVisibility(on);
                rowText[i].SetVisibility(on);
                rowTick[i].SetVisibility(on);
            }
        }

        private static string ShortPath(string p)
        {
            if (p.Length <= 40) return p;
            string t = p.TrimEnd('\\', '/');
            int cut = t.LastIndexOfAny(new char[] { '\\', '/' });
            string root = Path.GetPathRoot(t);
            if (cut < 0 || string.IsNullOrEmpty(root)) return p;
            return root.TrimEnd('\\') + "\\...\\" + t.Substring(cut + 1);
        }

        private void Note(string text)
        {
            if (folderNote == null) return;
            folderNote.SetValue(text);
            folderNote.SetVisibility(!string.IsNullOrEmpty(text));
        }

        private void AddMusicFolder()
        {
            string p = BoxValue();
            if (p.Length == 0) { Note("Paste a folder's path into the box first."); return; }
            if (!Directory.Exists(p)) { Note("Folder not found: " + p); return; }
            if (HasFolder(p)) { Note("Already in the list."); return; }
            if (RadioSettings.MusicFolders.Count >= MaxFolders) { Note("The list is full. Remove a folder first."); return; }
            RadioSettings.MusicFolders.Add(p);
            SaveFolders();
            ShowFolders();
            tbMusic.SetValue("");
            Note("Added.");
            RadioLog.Info("music folder added: " + p);
            RadioStations.MusicFoldersChanged();
        }

        // an unticked folder leaves the list on Reload music / Reload everything
        private void DropUnticked()
        {
            bool changed = false;
            for (int i = RadioSettings.MusicFolders.Count - 1; i >= 0; i--)
            {
                if (i >= MaxFolders || rowTick[i] == null || rowTick[i].GetValue()) continue;
                RadioLog.Info("music folder removed: " + RadioSettings.MusicFolders[i]);
                RadioSettings.MusicFolders.RemoveAt(i);
                changed = true;
            }
            if (changed) SaveFolders();
            ShowFolders();
        }

        private void ReloadMusic()
        {
            RadioLog.Info("reload music pressed");
            DropUnticked();
            Note("Music reloaded.");
            RadioStations.ReloadMusic();
        }

        private void ReloadEverything()
        {
            RadioLog.Info("reload everything pressed");
            DropUnticked();
            Note("");
            RadioStations.ReloadEverything();
        }

        private void Mod_OnSave()
        {
            RadioStations.SaveStations();
        }

        private void Mod_OnLoad()
        {
            RadioLog.Info("build " + BUILD.ToString() + ": loading");

            RadioSettings.ShippedMusic = cbShipped != null ? cbShipped.GetValue() : true;
            RadioLog.Info("shipped music " + (RadioSettings.ShippedMusic ? "on" : "off")
                + ", music folders " + (RadioSettings.MusicFolders.Count > 0 ? string.Join(" | ", RadioSettings.MusicFolders.ToArray()) : "(none set)"));

            GameObject rc = GameObject.Find("RadioChannels");
            if (rc == null)
            {
                RadioLog.Error("object 'RadioChannels' not found, mod not started");
                return;
            }
            if (rc.GetComponent<RadioStations>() != null)
            {
                return;
            }

            string assets = ModLoader.GetModAssetsFolder(this);
            try { Directory.CreateDirectory(assets); } catch (Exception) { }

            ModConfig cfg = ModConfig.Load(Path.Combine(assets, "config.txt"));
            RadioLog.DebugEnabled = cfg.DebugLogging;

            string ffDir = Path.Combine(assets, "ffmpeg");
            ConvertQueue queue = new ConvertQueue(Path.Combine(ffDir, "ffmpeg.exe"), Path.Combine(ffDir, "cache"), cfg.MaxCacheMb);
            queue.WipeCache();

            RadioLog.Info("cache limit " + cfg.MaxCacheMb.ToString() + " MB, converting to ogg");

            if (cbBoombox == null || cbBoombox.GetValue()) BoomboxTexture.Apply(assets);

            RadioStations stations = rc.AddComponent<RadioStations>();
            stations.Init(cfg, queue, assets);

            bool flipVol = cbWheel == null || cbWheel.GetValue();
            bool flipTune = cbTuneWheel != null && cbTuneWheel.GetValue();
            if (flipVol || flipTune)
            {
                VolumeWheelFix wf = rc.AddComponent<VolumeWheelFix>();
                wf.FlipVolume = flipVol;
                wf.FlipTune = flipTune;
            }
        }
    }
}
