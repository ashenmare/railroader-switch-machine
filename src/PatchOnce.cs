using System;
using System.Collections.Generic;
using HarmonyLib;

namespace SwitchMachine
{
    // The patch-once rule. The game reloads every mod's pack when a mod is ticked or unticked in game (OnModUnload, then OnModLoad again on the SAME assembly: statics
    // survive), and a Harmony unpatch and re-patch of a detoured method left a stub that jumps to address 0 (a crash seen in play). So nothing here is ever unpatched: each group of
    // patches goes on once per game process, and a load, an unload or a change of a setting only turns the work on or off.
    //   Live.Up      the master gate (Logic): OnModUnload sets it false first, OnModLoad sets it true once the stand's hooks are in; every patch body starts with a test of it
    //                (or of a Live.*On property that includes it), so an unticked mod's patches do the game's own thing until the game restarts.
    //   the feature flags (Live.ReserveOn, LinesOn, PoseOn, SearchOn): a group that is in but whose setting is off is inert the same way.
    //   PatchOnce    the per-group latch (game-free): Begin says whether to patch now, Done latches it, Failed leaves the group off for good.
    internal static class PatchOnce
    {
        private static readonly Dictionary<string, string> In = new Dictionary<string, string>();    // group key -> Harmony id, for the groups that went on whole
        private static readonly Dictionary<string, string> Bad = new Dictionary<string, string>();   // group key -> Harmony id, for the groups that threw part way
        internal const string Restart = "the hooks of an earlier load are still on, so restart the game";

        // True: patch now (then call Done, or Failed on a throw). False: don't. `why` is null when the group is already in (patched earlier this process: the caller carries on),
        // else the reason the group stays off (a half set from a failed try, or hooks this process's latch doesn't know of). The groups share one Harmony id, so each has its own
        // key. Belt and braces: with no group of the id known yet, hooks of the id that are already on mean the latch was lost, and the group is left off.
        internal static bool Begin(string key, out string why, string id)
        {
            why = null;
            if (In.ContainsKey(key)) return false;
            if (Bad.ContainsKey(key)) { why = Restart; return false; }
            bool known = In.ContainsValue(id) || Bad.ContainsValue(id), any = false;
            if (!known) { try { any = Harmony.HasAnyPatches(id); } catch (Exception) { } }
            if (any) { Bad[key] = id; why = Restart; return false; }
            return true;
        }

        internal static void Done(string key, string id) { In[key] = id; }
        internal static void Failed(string key, string id) { Bad[key] = id; }
        internal static bool IsIn(string key) { return In.ContainsKey(key); }
    }
}
