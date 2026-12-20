using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Game;
using Game.State;
using Model;
using Track;
using UnityEngine;

namespace SwitchMachine
{
    // The poll: about once a second, over the switches that have a home, put each one that has been left away from it back, by the
    // game's own TrySetSwitch (host only; it checks, syncs, animates and audits). Game types are named only here, in AeClaims and in
    // Hooks; this class is reached only through NoInlining helpers inside a try (the class-load rule, see Main).
    //
    // WHY A POLL: the game says when a switch is thrown (SwitchThrownDidChange) but never when a car has left it, and "a
    // car has passed" and "a car is on it" are exactly what the return needs, so the occupancy test is asked about each switch that is
    // away from its home, once a second. A switch at home costs a field read; none away costs a loop over the homes and nothing else.
    // The Auto Engineer scan (a walk of the car list) runs only for a switch that is otherwise due, last.
    //
    // Checked at load: TrackNode.id, isThrown (public bool), IsCTCSwitch; Normal is not thrown, Reversed is thrown.
    // Checked at load: TrainController.Shared, CanSetSwitch(TrackNode, bool, out Car) and TrySetSwitch(string, bool, string, out string).
    // Checked at load: Graph.Shared.GetNode(string): null for an id the map does not have (TrySetSwitch itself would throw on one).
    // Checked at load: TimeWeather.Now.TotalSeconds is game seconds (it follows the speed of play and a pause; a time skip jumps it).
    // Checked at load: SaveManager.Shared.RailroadPath is the railroad's .railroad FILE, not a folder.
    // Checked at load: StateManager.IsHost.
    // Checked at load: Graph.Nodes and Graph.IsSwitch(TrackNode): the map's switches, for the default home.
    internal static class Machine
    {
        internal const float PollSeconds = 1f, IdleSeconds = 5f;
        private const int StandDownAfter = 5;
        private const string Requester = "Switch Machine";

        internal static HomeBook Book;
        private static GameObject _host;
        private static int _failures;
        private static bool _wasEnabled = true, _announced;
        private static bool _aeScanned;   // this pass has read the Auto Engineer trains (once, for every due switch)
        // The default home. A switch with no entry in the book gets the setting's home when the poll looks at it: nothing is written to the file. Each such switch has its own
        // spell state (a HomeEntry that is never in the book), made when the poll first looks at it and dropped when the setting changes (so a switch standing reversed when the
        // setting is turned on starts its minutes then) and when the player gives the switch an entry. The map's switches are listed once (Graph.IsSwitch is three segments at a node).
        private static readonly Dictionary<string, HomeEntry> _defEntries = new Dictionary<string, HomeEntry>(StringComparer.Ordinal);
        private static readonly List<TrackNode> _switches = new List<TrackNode>();
        private static Graph _switchesOf;
        private static double _switchesAt;
        private static int _throwsLeft;       // default-home throws this pass may still make (Logic.DefaultThrowsPerPass)
        internal const int MenuHook = 0, TipHook = 1;
        private static readonly int[] _hookFails = new int[2];     // consecutive failures per hook, reset only by that hook's own good call
        private static readonly bool[] _hookLogged = new bool[2];  // the first failure of each hook is logged, once per world

        // Test seams, set only by the in-game test harness (Application.isPlaying and Time.time are native, so a plain-mono run has no host and
        // no clock): null in the game, which then asks the game.
        private static Func<bool> HostProbe;
        private static Func<double> ClockProbe;
        private static Action<string> BeforeThrowProbe;   // runs just before the last look at the switch (the game's restore landing between the decision and the throw)
        internal static void SetProbes(Func<bool> host, Func<double> clock, Action<string> beforeThrow = null) { HostProbe = host; ClockProbe = clock; BeforeThrowProbe = beforeThrow; }

        // OnModLoad: the book and the logger. No game call.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Init(string modDir, Action<string> warn)
        {
            Warn = warn;
            Book = new HomeBook(modDir, ReadRailroadPath, m => warn?.Invoke(m));
        }

        internal static Action<string> Warn;   // Player.log gets warnings only; the play-by-play is the debug log's

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool IsHost() => HostProbe != null ? HostProbe() : StateManager.IsHost;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static double NowSeconds() => ClockProbe != null ? ClockProbe() : TimeWeather.Now.TotalSeconds;

        // The railroad's file, or null before the game has one (a new game before its first save). SaveManager.Shared is
        // StateManager.Shared.SaveManager, so a missing link answers null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string ReadRailroadPath()
        {
            StateManager sm = StateManager.Shared;
            if (sm == null) return null;
            SaveManager save = sm.SaveManager;
            return save == null ? null : save.RailroadPath;
        }

        // OnWorldLoad, every player: a fresh start; the host also gets the driver. A client does nothing here (the file, the poll and
        // the throw are the host's).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Start()
        {
            Stop();
            Live.WorldLoaded();
            _failures = 0; _announced = false; _wasEnabled = true; _aeScanned = false;
            _defEntries.Clear(); _switches.Clear(); _switchesOf = null;
            _hookFails[0] = 0; _hookFails[1] = 0; _hookLogged[0] = false; _hookLogged[1] = false;
            Book?.Reset();
            AeReserve.ResetWorld();
            if (!IsHost()) return;
            _host = new GameObject("SwitchMachine");
            UnityEngine.Object.DontDestroyOnLoad(_host);
            _host.AddComponent<SwitchDriver>().Begin();
        }

        // OnWorldUnload and OnModUnload: the driver goes, the book is dropped from memory (its file stays).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Stop()
        {
            GameObject host = _host;
            _host = null;
            if (host != null) { try { UnityEngine.Object.Destroy(host); } catch (Exception) { } }
            Book?.Reset();
            _defEntries.Clear(); _switches.Clear(); _switchesOf = null;
            AeReserve.ResetWorld();
        }

        // A hook or the poll failed. After StandDownAfter in a row (a success resets the count) the mod stands down until the next world
        // load, and says so once.
        internal static void Failed(string why)
        {
            _failures++;
            if (_failures == StandDownAfter)
            {
                Live.StandDown();
                Warn?.Invoke("stood down after " + StandDownAfter + " failures (" + why + "); loading a save tries again");
            }
        }

        // A hook (the menu's click, the tooltip's line) failed: the game's own behavior ran. The first failure of each hook is logged; five in a
        // row stand THAT hook down until the next world load (the poll keeps running: a cosmetic failure never stops the returns).
        internal static void HookFailed(int hook, string why)
        {
            string name = hook == MenuHook ? "right-click menu" : "tooltip line";
            if (!_hookLogged[hook]) { _hookLogged[hook] = true; Warn?.Invoke("the " + name + " failed (" + why + "); the game's own behavior ran"); }
            if (++_hookFails[hook] != StandDownAfter) return;
            if (hook == MenuHook) Live.StandDownMenu(); else Live.StandDownTip();
            Warn?.Invoke("the " + name + " stood down after " + StandDownAfter + " failures; loading a save tries again");
        }

        // A hook ran well: its own run of failures ends.
        internal static void HookOk(int hook) { if (_hookFails[hook] != 0) _hookFails[hook] = 0; }

        // The driver's step: one pass over the homes, then the seconds to wait before the next; negative ends the driver. A step that
        // arrives after Stop (the host is destroyed at the end of the frame, so a wake already due still runs) does nothing.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static float Tick()
        {
            if (Live.Down || _host == null && HostProbe == null) return -1f;
            try
            {
                float wait = Pass();
                _failures = 0;   // a good step
                return wait;
            }
            catch (Exception e)
            {
                Failed(e.GetType().Name);
                return Live.Down ? -1f : IdleSeconds;
            }
        }

        // One pass (also what the test harness runs, with the clock and the host given). Returns the wait.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static float Pass()
        {
            HomeBook book = Book;
            if (book == null || !IsHost()) return IdleSeconds;   // TrySetSwitch throws off the host: a client never gets this far
            if (!Live.Enabled)
            {
                if (_wasEnabled) { book.ResetTracks(); _defEntries.Clear(); _wasEnabled = false; }
                return IdleSeconds;
            }
            _wasEnabled = true;
            // The reservation's poll comes first and does not depend on the homes: with none (or a homes file that won't read) it still runs.
            double now = NowSeconds();
            float idle = Live.ReserveOn ? PollSeconds : IdleSeconds;
            if (Live.ReserveOn) AeReserve.Pass(now);
            if (!book.Refresh()) return idle;
            int def = Live.DefaultHome;
            if (!_announced) { _announced = true; if (DebugLog.On) LogHomes(book, def); }
            book.Flush();
            if (book.Map.Count == 0 && def == Logic.None) return idle;
            TrainController tc = TrainController.Shared;
            Graph graph = Graph.Shared;
            if ((object)tc == null || graph == null) return PollSeconds;
            bool clear = Live.Clear;
            int minutes = Live.Minutes;
            _aeScanned = false;
            _throwsLeft = Logic.DefaultThrowsPerPass;
            int looked = 0, skipped = 0;
            try
            {
                foreach (KeyValuePair<string, HomeEntry> kv in book.Map)
                {
                    int r = One(tc, graph, kv.Key, kv.Value, now, clear, minutes, false);
                    if (r > 0) looked++; else if (r < 0) skipped++;
                }
                if (def != Logic.None)
                {
                    // the switches with no entry of their own: the default is their home. A switch that has an entry (a home, or "none") is the loop above's.
                    List<TrackNode> sw = Switches(graph, false);
                    for (int i = 0; i < sw.Count; i++)
                    {
                        string id = sw[i].id;
                        if (book.Map.ContainsKey(id)) continue;
                        HomeEntry own;
                        if (!_defEntries.TryGetValue(id, out own)) { own = new HomeEntry(); _defEntries[id] = own; }
                        own.Home = def;
                        int r = One(tc, graph, id, own, now, clear, minutes, true);
                        if (r > 0) looked++; else if (r < 0) skipped++;
                    }
                }
            }
            finally { if (_aeScanned) AeClaims.Release(); }
            // A switch that fails is skipped and the rest go on; only when every switch that was looked at failed is the pass a failure
            // (which counts toward the stand-down, as before).
            if (skipped > 0 && looked == 0) throw new InvalidOperationException("every switch looked at failed");
            return PollSeconds;
        }

        // One switch with a home, on its own: a failure here (an id on the map that is no switch, say, a hand edit or a file from another
        // map) skips this switch, keeps it in the file and goes on to the next. 1: the game was asked about it, -1: it failed, 0: left alone.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int One(TrainController tc, Graph graph, string id, HomeEntry entry, double now, bool clear, int minutes, bool isDefault)
        {
            try { return OneBody(tc, graph, id, entry, now, clear, minutes, isDefault); }
            catch (Exception e)
            {
                bool say = Logic.MayLog(entry.Track, RealSeconds());
                if (say) Warn?.Invoke("switch " + id + " skipped (" + e.GetType().Name + ")");
                return -1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int OneBody(TrainController tc, Graph graph, string id, HomeEntry entry, double now, bool clear, int minutes, bool isDefault)
        {
            if (entry.Home != Logic.Normal && entry.Home != Logic.Reversed) return 0;   // "none" or a word this version does not know: left alone, whatever the default
            string source = isDefault ? "default" : "own";   // whose home it is: the switch's own entry, or the setting's
            TrackNode node = graph.GetNode(id);
            if (node == null) { entry.Track.Reset(); return 0; }   // not on this map: kept in the file, ignored here
            if (isDefault && node.IsCTCSwitch) { entry.Track.Reset(); return 0; }   // the interlocking owns it and this mod never throws it: not even looked at (an own home keeps its look, and its held line)
            bool wantThrown = Logic.ThrownFor(entry.Home);
            bool away = Logic.NeedsThrow(node.isThrown, wantThrown);
            bool occupied = false;
            if (away)
            {
                Car car;
                occupied = !tc.CanSetSwitch(node, wantThrown, out car);   // the game's own answer: can it go home with what is on it
            }
            Logic.Verdict v = Logic.Decide(entry.Track, away, occupied, now, clear, minutes);
            if (v != Logic.Verdict.Throw) return away ? 1 : 0;
            // A default home may be sent only a few at a time: the rest stay due (Decide keeps saying Throw) and go on the next passes, so a big railroad does not throw in one burst.
            if (isDefault && _throwsLeft <= 0) return 1;
            bool ctc = node.IsCTCSwitch;   // the interlocking owns a CTC switch: never thrown from here
            bool held = false;
            if (!ctc)
            {
                if (!_aeScanned) { AeClaims.Scan(tc.Cars); _aeScanned = true; }   // one scan a pass, shared by every due switch
                held = AeClaims.Holds(node);
            }
            if (!Logic.MayThrow(ctc, held))
            {
                // an AE route still holds it: next poll. Said once a minute per switch, in the debug log.
                if (held && Logic.MayLogHeld(entry.Track, RealSeconds()))
                {
                    if (DebugLog.On) DebugLog.Event(Main.Id, "home-held", "switch", node.id, "home", entry.Home == Logic.Reversed ? "reversed" : "normal", "source", source, "away", (int)Math.Round(now - entry.Track.Since));
                }
                return 1;
            }
            // The game's own restore of an Auto Engineer's switch may have put this one home already: look once more, send nothing if so
            BeforeThrowProbe?.Invoke(node.id);
            if (!Logic.NeedsThrow(node.isThrown, wantThrown))
            {
                entry.Track.Reset();   // home: the next time it is away is a new spell
                if (DebugLog.On) DebugLog.Event(Main.Id, "home-skip", "switch", node.id, "why", "already home", "source", source);
                return 1;
            }
            string err;
            if (isDefault) _throwsLeft--;
            if (tc.TrySetSwitch(node.id, wantThrown, Requester, out err))
            {
                string why = Logic.WhyHome(entry.Track, minutes);   // before Reset clears how it came due
                double since = entry.Track.Since;
                entry.Track.Reset();   // at home now: the next time it is away is a new spell, whatever the next look sees
                if (DebugLog.On) DebugLog.Event(Main.Id, "home-return", "switch", node.id, "home", entry.Home == Logic.Reversed ? "reversed" : "normal", "source", source, "why", why, "away", (int)Math.Round(now - since), "was", wantThrown ? "normal" : "reversed");
                return 1;
            }
            // A refusal (a car got on it, the game said no): the next poll tries again. One log line a minute per switch.
            if (Logic.MayLog(entry.Track, RealSeconds()))
                Warn?.Invoke("couldn't send switch " + node.id + " home: " + PathClean.CleanText(err));
            return 1;
        }

        private static double RealSeconds() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        // The menu's choice.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void SetHome(string id, int home)
        {
            HomeBook book = Book;
            if (book == null) return;
            book.Refresh();
            book.Set(id, home);
            _defEntries.Remove(id);   // an entry of its own now (or none again): the default's spell for it, if any, is over
        }

        // The map's switches (three segments at a node, the game's own Graph.IsSwitch), listed once and again after SwitchListSeconds, for another graph, or when asked.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<TrackNode> Switches(Graph graph, bool fresh)
        {
            double t = RealSeconds();
            if (!fresh && _switches.Count > 0 && ReferenceEquals(_switchesOf, graph) && t - _switchesAt < Logic.SwitchListSeconds) return _switches;
            _switches.Clear();
            foreach (TrackNode n in graph.Nodes)
            {
                try { if (n != null && graph.IsSwitch(n)) _switches.Add(n); }
                catch (Exception) { }   // one node the game cannot answer for is not in the list
            }
            _switchesOf = graph; _switchesAt = t;
            return _switches;
        }

        // How many switches the default covers (no entry in the book), how many of those stand away from it and how many are CTC (covered, never thrown from here).
        // 0 for a default of None. For the debug log only.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int CountCovered(Graph graph, HomeBook book, int def, out int away, out int ctc)
        {
            away = 0; ctc = 0;
            if (def == Logic.None || graph == null) return 0;
            int covers = 0;
            bool thrown = Logic.ThrownFor(def);
            foreach (TrackNode n in Switches(graph, true))
            {
                if (book != null && book.Map.ContainsKey(n.id)) continue;
                covers++;
                if (n.IsCTCSwitch) ctc++;
                else if (Logic.NeedsThrow(n.isThrown, thrown)) away++;
            }
            return covers;
        }

        // The homes line, once per railroad load: how many switches have an entry, the default in force, how many switches it covers and how many are exempt.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogHomes(HomeBook book, int def)
        {
            int away, ctc, covers = CountCovered(Graph.Shared, book, def, out away, out ctc);
            DebugLog.Event(Main.Id, "homes", "count", book.Map.Count, "default", Logic.DefaultHomeText(def).ToLowerInvariant(), "covers", covers, "exempt", CountExempt(book));
        }

        private static int CountExempt(HomeBook book)
        {
            int n = 0;
            foreach (KeyValuePair<string, HomeEntry> kv in book.Map) if (kv.Value.Home == Logic.NoHome) n++;
            return n;
        }

        // The setting changed (Main.Applied, live): every default-home switch starts a new spell, and the debug log says what the change reaches.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void DefaultChanged(int was, int now)
        {
            _defEntries.Clear();   // a change of the setting starts every default switch's spell again
            if (DebugLog.On) LogDefaultChange(was, now);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogDefaultChange(int was, int now)
        {
            HomeBook book = Book;
            try { book?.Refresh(); } catch (Exception) { }
            int away, ctc, covers = CountCovered(Graph.Shared, book, now, out away, out ctc);
            DebugLog.Event(Main.Id, "default-home", "was", Logic.DefaultHomeText(was).ToLowerInvariant(), "now", Logic.DefaultHomeText(now).ToLowerInvariant(), "covers", covers, "away", away, "ctc", ctc);
        }
    }

    // The driver: a plain MonoBehaviour that runs Machine's one coroutine. No Update, so nothing runs per frame. The waits are made
    // once (a new WaitForSeconds each step would allocate). They are scaled time: a pause stops the poll, fast-forward speeds it.
    // Checked at load: new GameObject(string), Object.DontDestroyOnLoad, AddComponent<T>(), StartCoroutine(IEnumerator), WaitForSeconds (the weed sprayer's driver, in game).
    internal sealed class SwitchDriver : MonoBehaviour
    {
        private static readonly WaitForSeconds PollWait = new WaitForSeconds(Machine.PollSeconds);
        private static readonly WaitForSeconds IdleWait = new WaitForSeconds(Machine.IdleSeconds);

        internal void Begin() => StartCoroutine(Loop());

        private IEnumerator Loop()
        {
            while (true)
            {
                float wait;
                try { wait = Machine.Tick(); }
                catch (Exception) { wait = -1f; }
                if (wait < 0f) yield break;
                if (wait <= Machine.PollSeconds) yield return PollWait;
                else yield return IdleWait;
            }
        }
    }
}
