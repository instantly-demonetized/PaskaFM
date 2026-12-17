using System;
using HutongGames.PlayMaker;
using UnityEngine;

namespace PaskaFM
{
    public static class GameClock
    {
        public static bool Ready;
        public static int Hours;
        public static int Minutes;
        public static int Day;

        private static PlayMakerFSM colorFsm;
        private static FsmInt blockHour;
        private static FsmFloat clockMinutes;
        private static FsmInt dayVar;
        private static float nextInitTry;
        private static int lastFrame = -1;
        private static bool loggedOnce;
        private static int lastLoggedHour = -1;

        public static int MinuteOfDay { get { return Hours * 60 + Minutes; } }

        private static bool TryInit()
        {
            float rt = Time.realtimeSinceStartup;
            if (rt < nextInitTry) return false;
            nextInitTry = rt + 1f;

            GameObject map = GameObject.Find("MAP");
            if (map == null) return false;
            Transform sun = map.transform.Find("SUN/Pivot/SUN");
            if (sun == null) return false;
            PlayMakerFSM[] all = sun.GetComponents<PlayMakerFSM>();
            if (all == null || all.Length == 0) return false;

            PlayMakerFSM color = null;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].FsmName == "Color") color = all[i];
            }
            if (color == null) color = all[0];

            FsmInt bh = color.FsmVariables.FindFsmInt("Time");
            FsmFloat cm = PlayMakerGlobals.Instance.Variables.FindFsmFloat("ClockMinutes");
            if (bh == null || cm == null) return false;

            colorFsm = color;
            blockHour = bh;
            clockMinutes = cm;
            dayVar = PlayMakerGlobals.Instance.Variables.FindFsmInt("GlobalDay");
            Ready = true;
            loggedOnce = false;
            return true;
        }

        public static void Refresh()
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;

            if (Ready && (colorFsm == null || blockHour == null || clockMinutes == null)) Ready = false;
            if (!Ready && !TryInit()) return;

            if (dayVar == null && Time.realtimeSinceStartup >= nextInitTry)
            {
                nextInitTry = Time.realtimeSinceStartup + 1f;
                dayVar = PlayMakerGlobals.Instance.Variables.FindFsmInt("GlobalDay");
            }
            Day = (dayVar != null) ? dayVar.Value : 0;
            if (Day < 1 || Day > 7) Day = 0;

            int block = blockHour.Value;
            int cm = Mathf.Clamp(Mathf.FloorToInt(clockMinutes.Value + 0.001f), 0, 119);
            Hours = (block + cm / 60) % 24;
            Minutes = cm % 60;

            if (Hours != lastLoggedHour)
            {
                if (lastLoggedHour >= 0)
                    RadioLog.Info("game hour " + Hours.ToString("00") + ":00 starts, real time " + Time.realtimeSinceStartup.ToString("0") + " s");
                lastLoggedHour = Hours;
            }

            if (!loggedOnce && Day > 0)
            {
                loggedOnce = true;
                RadioLog.Info("game clock found: " + Hours.ToString("00") + ":" + Minutes.ToString("00")
                    + ", day " + (Day > 0 ? Day.ToString() + " (1 = Monday)" : "unknown"));
            }
        }
    }
}
