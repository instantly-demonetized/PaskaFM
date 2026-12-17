using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace PaskaFM
{
    public enum FfResult
    {
        Ok,
        Failed,
        TooBig,
        Cancelled
    }

    public class ConvertJob
    {
        public int Index;
        public string Source;
        public string Output;
        public bool IsWav;
        public volatile bool Done;
        public volatile bool Cancel;
        public bool Ok;
        public string Error;
        public double Seconds;
    }

    public class ConvertQueue
    {
        private const int TimeoutSeconds = 180;

        private string ffmpegExe;
        private string cacheDir;
        private long perFileLimit;
        private bool haveFfmpeg;
        private int counter;

        private List<ConvertJob> jobs = new List<ConvertJob>();
        private List<Process> running = new List<Process>();
        private List<string> pendingDeletes = new List<string>();

        public bool HaveFfmpeg { get { return haveFfmpeg; } }

        private static readonly bool[] OggThenWav = { false, true };

        public ConvertQueue(string exe, string cache, int maxCacheMb)
        {
            this.ffmpegExe = exe;
            this.cacheDir = cache;
            this.perFileLimit = (long)maxCacheMb * 1024L * 1024L / 2L;
            this.haveFfmpeg = File.Exists(exe);

            if (haveFfmpeg)
            {
                RadioLog.Info("ffmpeg found: " + exe);
            }
            else
            {
                RadioLog.Warn("ffmpeg.exe NOT found at: " + exe + " (only .ogg files will play)");
            }
        }

        public void WipeCache()
        {
            try
            {
                if (!Directory.Exists(cacheDir))
                {
                    Directory.CreateDirectory(cacheDir);
                }
                string[] old = Directory.GetFiles(cacheDir);
                for (int i = 0; i < old.Length; i++)
                {
                    try { File.Delete(old[i]); } catch (Exception) { }
                }
            }
            catch (Exception e)
            {
                RadioLog.Error("cache folder problem: " + e.Message);
            }
        }

        public ConvertJob Start(int index, string source)
        {
            ConvertJob job = new ConvertJob();
            job.Index = index;
            job.Source = source;
            counter++;
            job.Output = Path.Combine(cacheDir, "t" + counter.ToString() + ".ogg");
            jobs.Add(job);

            Thread th = new Thread(delegate() { Convert(job); });
            th.IsBackground = true;
            th.Start();
            return job;
        }

        public void Release(ConvertJob job)
        {
            if (job == null) return;
            bool wasDone;
            lock (job)
            {
                job.Cancel = true;
                wasDone = job.Done;
            }
            jobs.Remove(job);

            if (wasDone) DeleteOrDefer(job.Output);
        }

        public void Shutdown()
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                lock (jobs[i]) { jobs[i].Cancel = true; }
            }

            lock (running)
            {
                for (int i = 0; i < running.Count; i++)
                {
                    try { running[i].Kill(); } catch (Exception) { }
                    try { running[i].WaitForExit(500); } catch (Exception) { }
                }
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                DeleteOrDefer(jobs[i].Output);
                DeleteOrDefer(Path.ChangeExtension(jobs[i].Output, ".ogg"));
                DeleteOrDefer(Path.ChangeExtension(jobs[i].Output, ".wav"));
            }
            jobs.Clear();
            RetryDeletes();
        }

        public void RetryDeletes()
        {
            lock (pendingDeletes)
            {
                for (int i = pendingDeletes.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (File.Exists(pendingDeletes[i])) File.Delete(pendingDeletes[i]);
                        pendingDeletes.RemoveAt(i);
                    }
                    catch (Exception) { }
                }
            }
        }

        private void DeleteOrDefer(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                lock (pendingDeletes)
                {
                    if (!pendingDeletes.Contains(path)) pendingDeletes.Add(path);
                }
            }
        }

        private void Convert(ConvertJob job)
        {
            DateTime start = DateTime.Now;
            try
            {
                bool[] order = OggThenWav;
                StringBuilder errs = new StringBuilder();
                for (int a = 0; a < order.Length; a++)
                {
                    bool wav = order[a];
                    string output = Path.ChangeExtension(job.Output, wav ? ".wav" : ".ogg");
                    string err;
                    FfResult r = RunFfmpeg(job, output, wav, out err);
                    if (r == FfResult.Ok)
                    {
                        job.Output = output;
                        job.IsWav = wav;
                        job.Ok = true;
                        break;
                    }
                    if (r == FfResult.Cancelled)
                    {
                        job.Error = "cancelled";
                        break;
                    }
                    if (errs.Length > 0) errs.Append(" | ");
                    errs.Append(wav ? "wav: " : "ogg: ").Append(err);
                    if (r == FfResult.TooBig && !wav) break;
                }
                if (!job.Ok && job.Error == null) job.Error = errs.ToString();
            }
            catch (Win32Exception we)
            {
                job.Error = "could not start ffmpeg, Windows error code " + we.NativeErrorCode.ToString() + ": " + we.Message;
            }
            catch (Exception e)
            {
                job.Error = e.Message;
            }
            job.Seconds = (DateTime.Now - start).TotalSeconds;

            lock (job)
            {
                if (job.Cancel && job.Ok)
                {
                    DeleteOrDefer(job.Output);
                    job.Ok = false;
                    job.Error = "cancelled";
                }
                job.Done = true;
            }
        }

        private FfResult RunFfmpeg(ConvertJob job, string output, bool wav, out string error)
        {
            error = "";
            StringBuilder args = new StringBuilder();
            args.Append("-nostdin -hide_banner -loglevel error -y -i \"").Append(job.Source).Append("\"");
            args.Append(" -map 0:a:0 -vn -sn -dn -map_metadata -1 -ac 2");
            if (wav) args.Append(" -c:a pcm_s16le");
            else args.Append(" -c:a libvorbis -q:a 4");
            args.Append(" \"").Append(output).Append("\"");

            ProcessStartInfo psi = new ProcessStartInfo(ffmpegExe, args.ToString());
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardInput = true;

            StringBuilder errText = new StringBuilder();
            Process p = new Process();
            p.StartInfo = psi;
            p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs ev)
            {
                if (ev.Data != null)
                {
                    lock (errText) { errText.AppendLine(ev.Data); }
                }
            };
            p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs ev) { };

            FfResult result = FfResult.Failed;
            bool started = false;
            try
            {
                p.Start();
                started = true;
                lock (running) { running.Add(p); }
                try { p.StandardInput.Close(); } catch (Exception) { }
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                DateTime t0 = DateTime.Now;
                bool stopped = false;
                while (!p.WaitForExit(250))
                {
                    if (job.Cancel)
                    {
                        Kill(p);
                        result = FfResult.Cancelled;
                        stopped = true;
                        break;
                    }
                    if ((DateTime.Now - t0).TotalSeconds > TimeoutSeconds)
                    {
                        Kill(p);
                        error = "timeout after " + TimeoutSeconds.ToString() + " s";
                        stopped = true;
                        break;
                    }
                    if (FileLength(output) > perFileLimit)
                    {
                        Kill(p);
                        result = FfResult.TooBig;
                        error = "output is larger than the cache limit";
                        stopped = true;
                        break;
                    }
                }

                if (stopped)
                {
                    p.WaitForExit(3000);
                }
                else
                {
                    p.WaitForExit();
                    long len = FileLength(output);
                    if (p.ExitCode == 0 && len > perFileLimit)
                    {
                        result = FfResult.TooBig;
                        error = "output is larger than the cache limit";
                    }
                    else if (p.ExitCode == 0 && len > 0)
                    {
                        result = FfResult.Ok;
                    }
                    else
                    {
                        string t;
                        lock (errText) { t = errText.ToString().Trim(); }
                        if (t.Length > 300) t = t.Substring(0, 300);
                        error = "exit " + p.ExitCode.ToString() + (t.Length > 0 ? " " + t : "");
                    }
                }
            }
            finally
            {
                if (started)
                {
                    lock (running) { running.Remove(p); }
                }
                try { p.Close(); } catch (Exception) { }
            }

            if (result != FfResult.Ok) DeleteOrDefer(output);
            return result;
        }

        private static void Kill(Process p)
        {
            try { p.Kill(); } catch (Exception) { }
        }

        private static long FileLength(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                return fi.Exists ? fi.Length : 0L;
            }
            catch (Exception)
            {
                return 0L;
            }
        }
    }
}
