using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace PaskaFM
{
    public class StationPlayer : MonoBehaviour
    {
        private const float StallSeconds = 5f;

        private const float StaticCover = 0.7f;

        private string stationName;
        private StationConfig cfg;
        private ConvertQueue queue;
        private Programme prog;
        private AudioSource src;
        private bool scanned;

        private ConvertJob nextJob;
        private ConvertJob curJob;
        private ConvertJob loadingJob;
        private WWW loadingWww;
        private AudioClip curClip;
        private bool curClipOurs;
        private WWW curWww;
        private Track curTrack;
        private int failures;

        private float lastTime;
        private float notPlayingSince = -1f;

        private float curStart;
        private float fadeInDur;
        private float fadeOutDur;
        private float stintSeconds;
        private float outSeconds;
        private bool isLoop;
        private float fadeOutBegan = -1f;
        private bool forceEnd;
        private float fade = 1f;
        private bool coverDone;
        private bool bufferNext;
        private int buffersInRow;
        private const int MaxBuffers = 2;
        private float nextClockRead;

        public bool Started { get; private set; }
        public bool Empty { get; private set; }
        public Track Current { get { return curTrack; } }
        public float Fade { get { return fade; } }
        public bool Silent { get; private set; }

        public bool Skip()
        {
            if (!Started || curTrack == null || curTrack.IsAd || curClip == null) return false;
            RadioLog.Info("[" + stationName + "] skipped " + curTrack.Name);
            forceEnd = true;
            src.Stop();
            return true;
        }

        public void StopNow(string why)
        {
            if (!Started || curTrack == null || curClip == null || forceEnd) return;
            RadioLog.Info("[" + stationName + "] stopped " + curTrack.Name + ": " + why);
            forceEnd = true;
            src.Stop();
        }

        public void DropPrepared()
        {
            if (nextJob != null && queue != null) queue.Release(nextJob);
            nextJob = null;
            bufferNext = false;
        }

        public bool Ready
        {
            get
            {
                if (curClip == null || src == null || src.clip != curClip || !src.isPlaying) return false;
                if (!coverDone)
                {
                    if (Time.unscaledTime - curStart > StaticCover) coverDone = true;
                    else return false;
                }
                return true;
            }
        }

        public void Init(string name, StationConfig config, AudioSource source, ConvertQueue queue, Programme programme)
        {
            this.stationName = name;
            this.cfg = config;
            this.src = source;
            this.queue = queue;
            this.prog = programme;
        }

        public void Prepare()
        {
            if (scanned) return;
            prog.Scan();
            scanned = true;
            if (prog.Count == 0)
            {
                Empty = true;
                RadioLog.Warn("[" + stationName + "] nothing to play, the game's static is left on");
                return;
            }
            int next = prog.Peek();
            if (next >= 0)
            {
                Track nt = prog.TrackAt(next);
                if (!nt.IsGameClip && !Programme.IsDirectOgg(nt.Path))
                {
                    nextJob = queue.Start(next, nt.Path);
                    RadioLog.Debug("[" + stationName + "] converting the first track on load: " + nt.Name);
                }
            }
        }

        public void Begin()
        {
            if (Started) return;
            Started = true;
            RadioLog.Info("[" + stationName + "] tuned in for the first time, starting playback");
            StartCoroutine(Run());
        }

        void OnEnable()
        {
            if (Started) StartCoroutine(Run());
        }

        void OnDisable()
        {
            StopAllCoroutines();
            if (loadingWww != null)
            {
                try { loadingWww.Dispose(); } catch (Exception) { }
                loadingWww = null;
            }
            if (loadingJob != null && queue != null) queue.Release(loadingJob);
            loadingJob = null;
        }

        void OnDestroy()
        {
            try { if (curClip != null && curClipOurs) UnityEngine.Object.Destroy(curClip); } catch (Exception) { }
            curClip = null;
            if (curWww != null) { try { curWww.Dispose(); } catch (Exception) { } curWww = null; }
            if (queue != null)
            {
                queue.Release(curJob);
                queue.Release(nextJob);
            }
            curJob = null;
            nextJob = null;
        }

        void Update()
        {
            if (curTrack == null) { fade = 1f; return; }
            float now = Time.unscaledTime;
            float f = 1f;
            if (fadeInDur > 0f)
            {
                float t = now - curStart;
                if (t < fadeInDur) f = t / fadeInDur;
            }
            if (fadeOutBegan >= 0f)
            {
                float outF = fadeOutDur > 0f ? 1f - (now - fadeOutBegan) / fadeOutDur : 0f;
                if (outF < f) f = outF;
            }
            fade = Mathf.Clamp01(f);
        }

        private IEnumerator Run()
        {
            yield return null;

            if (!scanned) Prepare();
            if (prog.Count == 0)
            {
                Empty = true;
                yield break;
            }

            while (true)
            {
                string reason;
                if (TrackEnded(out reason))
                {
                    RadioLog.Debug("[" + stationName + "] next track: " + reason);
                    yield return StartCoroutine(PlayNext());
                    if (failures >= 10)
                    {
                        RadioLog.Error("[" + stationName + "] 10 tracks in a row failed, station stopped");
                        yield break;
                    }
                }
                else
                {
                    CheckFadeTriggers();
                }

                if (Time.unscaledTime >= nextClockRead)
                {
                    nextClockRead = Time.unscaledTime + 1f;
                    GameClock.Refresh();
                }
                yield return new WaitForSeconds(NextWait());
            }
        }

        // how long the loop may sleep: a tenth of a second while nothing plays or a fade-out runs, otherwise until the
        // next fade point, at most a second, and short again within the song's last second so its end is caught
        private float NextWait()
        {
            if (curClip == null || forceEnd || fadeOutBegan >= 0f || !src.isPlaying) return 0.1f;
            float w = 1f;
            float pos = src.time;
            float len = curClip.length;
            if (stintSeconds > 0f) w = Mathf.Min(w, stintSeconds - fadeOutDur - (Time.unscaledTime - curStart));
            if (!isLoop)
            {
                if (outSeconds > 0f) w = Mathf.Min(w, outSeconds - pos);
                if (fadeOutDur > 0f && len > fadeOutDur + 1f) w = Mathf.Min(w, len - fadeOutDur - pos);
                w = Mathf.Min(w, len - 1f - pos);
            }
            return Mathf.Max(0.1f, w);
        }

        private bool TrackEnded(out string reason)
        {
            reason = "";
            if (curClip == null || src.clip != curClip)
            {
                reason = "nothing loaded";
                return true;
            }
            if (forceEnd)
            {
                reason = "faded out";
                return true;
            }

            if (src.isPlaying)
            {
                lastTime = src.time;
                notPlayingSince = -1f;
                return false;
            }

            if (notPlayingSince < 0f) notPlayingSince = Time.unscaledTime;
            bool usable = src.gameObject.activeInHierarchy && src.enabled;

            float len = curClip.length;
            if (len > 1f && lastTime >= len - 1.5f)
            {
                reason = "reached the end (" + lastTime.ToString("0.0") + " of " + len.ToString("0.0") + " s)";
                return true;
            }

            if (usable && (Time.unscaledTime - notPlayingSince) > StallSeconds)
            {
                reason = "WATCHDOG: source stopped " + StallSeconds.ToString("0") + " s ago at "
                    + lastTime.ToString("0.0") + " of " + len.ToString("0.0") + " s";
                return true;
            }
            return false;
        }

        private void CheckFadeTriggers()
        {
            if (curTrack == null || curClip == null) return;

            if (fadeOutBegan < 0f)
            {
                float elapsed = Time.unscaledTime - curStart;
                bool begin = false;
                string why = "";
                if (stintSeconds > 0f && elapsed >= stintSeconds - fadeOutDur)
                {
                    begin = true;
                    why = "stint of " + (stintSeconds / 60f).ToString("0.0") + " min used up";
                }
                else if (!isLoop && outSeconds > 0f && src.isPlaying && src.time >= outSeconds)
                {
                    begin = true;
                    why = "exit point " + outSeconds.ToString("0.0") + " s reached";
                }
                else if (!isLoop && fadeOutDur > 0f && curClip.length > fadeOutDur + 1f && src.isPlaying && src.time >= curClip.length - fadeOutDur)
                {
                    begin = true;
                    why = "end is near";
                }
                if (begin)
                {
                    fadeOutBegan = Time.unscaledTime;
                    RadioLog.Debug("[" + stationName + "] fade out starts: " + why);
                }
            }

            if (fadeOutBegan >= 0f && Time.unscaledTime - fadeOutBegan >= fadeOutDur)
            {
                forceEnd = true;
                src.Stop();
            }
        }

        private static void RequestLoad(AudioClip clip)
        {
            try
            {
                System.Reflection.MethodInfo m = typeof(AudioClip).GetMethod("LoadAudioData");
                if (m != null) m.Invoke(clip, null);
            }
            catch (Exception) { }
        }

        private IEnumerator PlayNext()
        {
            queue.RetryDeletes();

            int idx;
            bool covering = false;
            if (bufferNext)
            {
                bufferNext = false;
                idx = prog.TakeBufferAd();
                covering = idx >= 0;
                if (!covering) idx = prog.Take();
            }
            else idx = prog.Take();
            if (idx < 0)
            {
                RadioLog.Debug("[" + stationName + "] nothing allowed right now (static), trying again in 5 s");
                yield return new WaitForSeconds(5f);
                yield break;
            }
            Track tr = prog.TrackAt(idx);
            string how = "";
            float t0 = Time.realtimeSinceStartup;
            ConvertJob job = null;
            WWW www = null;
            AudioClip clip = null;
            bool ours = true;
            AudioType type = AudioType.OGGVORBIS;

            if (!covering && nextJob != null && nextJob.Index != idx)
            {
                queue.Release(nextJob);
                nextJob = null;
            }

            if (tr.IsGameClip)
            {
                if (tr.Clip == null)
                {
                    failures++;
                    RadioLog.Error("[" + stationName + "] the game clip " + tr.Name + " is no longer available");
                    yield break;
                }
                clip = tr.Clip;
                ours = false;
                how = "game clip";
                if (clip.loadState == AudioDataLoadState.Unloaded) RequestLoad(clip);
                float lw = 0f;
                while (clip.loadState == AudioDataLoadState.Loading && lw < 10f)
                {
                    lw += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (clip.loadState == AudioDataLoadState.Failed)
                {
                    failures++;
                    RadioLog.Error("[" + stationName + "] the game clip " + tr.Name + " could not be loaded");
                    yield break;
                }
            }
            else
            {
                string path = tr.Path;
                string playable = path;
                how = "direct";

                if (!Programme.IsDirectOgg(path))
                {
                    if (nextJob != null)
                    {
                        job = nextJob;
                        how = "prefetched";
                    }
                    else
                    {
                        job = queue.Start(idx, path);
                        how = "converted on demand";
                    }
                    nextJob = null;

                    if (!job.Done && cfg.BufferAds && buffersInRow < MaxBuffers && prog.HasAds)
                    {
                        nextJob = job;
                        prog.PutBack(idx);
                        bufferNext = true;
                        buffersInRow++;
                        RadioLog.Debug("[" + stationName + "] " + Path.GetFileName(path) + " is not ready yet, an ad covers the wait");
                        yield break;
                    }
                    loadingJob = job;

                    float waited = 0f;
                    Silent = cfg.BufferAds && prog.HasAds;
                    while (!job.Done)
                    {
                        waited += Time.unscaledDeltaTime;
                        yield return null;
                    }
                    Silent = false;
                    if (!job.Ok)
                    {
                        failures++;
                        RadioLog.Error("[" + stationName + "] ffmpeg failed for " + Path.GetFileName(path) + ": " + job.Error);
                        queue.Release(job);
                        loadingJob = null;
                        yield break;
                    }
                    if (tr.Gone)
                    {
                        RadioLog.Info("[" + stationName + "] " + Path.GetFileName(path) + " dropped: its folder was removed");
                        queue.Release(job);
                        loadingJob = null;
                        yield break;
                    }
                    playable = job.Output;
                    if (job.IsWav) type = AudioType.WAV;
                    how = how + ", ffmpeg " + job.Seconds.ToString("0.0") + " s, waited " + waited.ToString("0.0") + " s";
                }

                www = new WWW("file:///" + playable.Replace('\\', '/'));
                loadingWww = www;
                yield return www;
                if (!string.IsNullOrEmpty(www.error))
                {
                    failures++;
                    RadioLog.Error("[" + stationName + "] could not load " + Path.GetFileName(path) + ": " + www.error);
                    www.Dispose();
                    loadingWww = null;
                    queue.Release(job);
                    loadingJob = null;
                    yield break;
                }

                clip = www.GetAudioClip(false, false, type);
                float loadWait = 0f;
                while (clip != null && clip.loadState == AudioDataLoadState.Loading && loadWait < 30f)
                {
                    loadWait += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (clip == null || clip.loadState == AudioDataLoadState.Failed)
                {
                    failures++;
                    RadioLog.Error("[" + stationName + "] Unity could not decode " + Path.GetFileName(path));
                    www.Dispose();
                    loadingWww = null;
                    queue.Release(job);
                    loadingJob = null;
                    yield break;
                }
            }

            AudioClip oldClip = curClip;
            bool oldOurs = curClipOurs;
            WWW oldWww = curWww;
            ConvertJob oldJob = curJob;

            PlaylistEntry e = tr.Entry;
            isLoop = e.Role == EntryRole.Loop;
            fadeInDur = (float)e.FadeIn;
            fadeOutDur = (float)e.FadeOut;
            outSeconds = (float)e.Out;
            if (e.StintMinutes > 0.0) stintSeconds = (float)(e.StintMinutes * 60.0);
            else stintSeconds = isLoop ? (float)(cfg.LoopStintMinutes * 60.0) : 0f;
            fadeOutBegan = -1f;
            forceEnd = false;
            fade = fadeInDur > 0f ? 0f : 1f;
            curStart = Time.unscaledTime;

            src.Stop();
            src.clip = clip;
            src.loop = isLoop;
            src.Play();
            if (e.In > 0.0 && clip.length > 2f)
            {
                src.time = (float)Math.Min(e.In, clip.length - 1.0);
            }

            curClip = clip;
            curClipOurs = ours;
            curWww = www;
            curJob = job;
            curTrack = tr;
            loadingWww = null;
            loadingJob = null;
            failures = 0;
            lastTime = 0f;
            notPlayingSince = -1f;

            if (oldClip != null && oldOurs) UnityEngine.Object.Destroy(oldClip);
            if (oldWww != null) oldWww.Dispose();
            queue.Release(oldJob);

            prog.MarkPlayed(idx);
            if (!tr.IsAd) buffersInRow = 0;

            RadioLog.Info("[" + stationName + "] playing " + tr.Name + " [" + (tr.IsAd ? (covering ? "ad covering the wait" : "ad") : e.Role.ToString().ToLower()) + ", " + how + ", start took "
                + (Time.realtimeSinceStartup - t0).ToString("0.00") + " s]");
            RadioLog.Debug("[" + stationName + "] clip length " + clip.length.ToString("0.0") + " s"
                + (isLoop ? ", loop for " + (stintSeconds / 60f).ToString("0.0") + " min" : "")
                + (e.In > 0.0 ? ", starts at " + e.In.ToString("0.0") + " s" : "")
                + (fadeInDur > 0f ? ", fade in " + fadeInDur.ToString("0.0") + " s" : "")
                + (fadeOutDur > 0f ? ", fade out " + fadeOutDur.ToString("0.0") + " s" : ""));

            if (nextJob == null)
            {
                int next = prog.Peek();
                if (next >= 0)
                {
                    Track nt = prog.TrackAt(next);
                    if (!nt.IsGameClip && !Programme.IsDirectOgg(nt.Path))
                    {
                        nextJob = queue.Start(next, nt.Path);
                    }
                }
            }
        }
    }
}
