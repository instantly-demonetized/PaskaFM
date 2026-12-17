using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;

namespace PaskaFM
{
    public class VolumeWheelFix : MonoBehaviour
    {
        public bool FlipVolume = true;
        public bool FlipTune;

        private List<PlayMakerFSM> done = new List<PlayMakerFSM>();
        private FsmString hand;
        private string lastHand;
        private Transform eye;

        // all radio knobs once, a few seconds after load; the pointer check below is only a backstop
        System.Collections.IEnumerator Start()
        {
            yield return new WaitForSeconds(3f);
            try
            {
                UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(PlayMakerFSM));
                for (int i = 0; i < all.Length; i++)
                {
                    PlayMakerFSM fsm = all[i] as PlayMakerFSM;
                    if (fsm == null || fsm.gameObject.hideFlags != HideFlags.None || fsm.FsmName != "Knob") continue;
                    bool vol = FlipVolume && fsm.FsmVariables.FindFsmFloat("Volume") != null;
                    bool tune = FlipTune && fsm.FsmVariables.FindFsmFloat("Tune") != null;
                    if ((vol || tune) && !done.Contains(fsm)) Flip(fsm, vol);
                }
            }
            catch (Exception e) { RadioLog.Error("wheel fix: " + e.Message); }
        }

        private void Flip(PlayMakerFSM fsm, bool vol)
        {
            int r = Patch(fsm);
            if (r < 0) return;                    // not readable yet: the backstop tries again when pointed at
            done.Add(fsm);
            if (r > 0) RadioLog.Info("wheel flipped on " + PathOf(fsm.transform));
            else RadioLog.Info((vol ? "volume" : "tuning") + " knob without a wheel action left alone: " + PathOf(fsm.transform));
        }

        // backstop: a knob that appeared after load is flipped when the game puts up its hand-icon text
        void Update()
        {
            if (hand == null)
            {
                hand = FsmVariables.GlobalVariables.FindFsmString("GUIinteraction");
                if (hand == null) return;
            }
            string h = hand.Value;
            if (h == lastHand) return;
            lastHand = h;
            if (!(FlipVolume && (h == "ON/OFF/VOLUME" || h == "VOLUME")) && !(FlipTune && h == "TUNER")) return;
            try { FixPointed(); }
            catch (Exception e) { RadioLog.Error("wheel fix: " + e.Message); }
        }

        private void FixPointed()
        {
            if (eye == null)
            {
                Camera cam = Camera.main;
                if (cam != null) eye = cam.transform;
                else
                {
                    AudioListener l = UnityEngine.Object.FindObjectOfType(typeof(AudioListener)) as AudioListener;
                    if (l != null) eye = l.transform;
                }
                if (eye == null) return;
            }
            // everything within the game's own pointer reach; the nearest radio knob wins
            RaycastHit[] hits = Physics.RaycastAll(eye.position, eye.forward, 1f);
            PlayMakerFSM best = null;
            float bestD = float.MaxValue;
            bool bestVol = false;
            for (int k = 0; k < hits.Length; k++)
            {
                if (hits[k].distance >= bestD) continue;
                Transform t = hits[k].collider.transform;
                for (int up = 0; up < 3 && t != null; up++, t = t.parent)
                {
                    PlayMakerFSM[] fsms = t.GetComponents<PlayMakerFSM>();
                    PlayMakerFSM found = null;
                    for (int i = 0; i < fsms.Length && found == null; i++)
                    {
                        if (fsms[i].FsmName != "Knob") continue;
                        bool vol = FlipVolume && fsms[i].FsmVariables.FindFsmFloat("Volume") != null;
                        bool tune = FlipTune && fsms[i].FsmVariables.FindFsmFloat("Tune") != null;
                        if (vol || tune) { found = fsms[i]; bestVol = vol; }
                    }
                    if (found != null) { best = found; bestD = hits[k].distance; break; }
                }
            }
            if (best == null) return;
            if (!done.Contains(best)) Flip(best, bestVol);
        }

        private static int Patch(PlayMakerFSM fsm)
        {
            bool found = false;
            FsmState[] states = fsm.FsmStates;
            for (int i = 0; i < states.Length; i++)
            {
                FsmStateAction[] acts;
                try { acts = states[i].Actions; }
                catch (Exception) { return -1; }
                if (acts == null) return -1;

                for (int j = 0; j < acts.Length; j++)
                {
                    if (acts[j].GetType().Name != "GetAxis") continue;
                    FsmString axis = FieldOf(acts[j], "axisName") as FsmString;
                    FsmFloat mult = FieldOf(acts[j], "multiplier") as FsmFloat;
                    if (axis == null || mult == null) continue;
                    if (axis.Value != "Mouse ScrollWheel") continue;
                    found = true;
                    if (mult.Value > 0f) mult.Value = -mult.Value;
                }
            }
            return found ? 1 : 0;
        }

        private static object FieldOf(object o, string name)
        {
            try
            {
                FieldInfo f = o.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return f == null ? null : f.GetValue(o);
            }
            catch (Exception) { return null; }
        }

        private static string PathOf(Transform t)
        {
            string p = t.name;
            int guard = 0;
            while (t.parent != null && guard < 40)
            {
                t = t.parent;
                p = t.name + "/" + p;
                guard++;
            }
            return p;
        }
    }
}
