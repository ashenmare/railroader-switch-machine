using System;
using System.Collections.Generic;

namespace SwitchMachine
{
    // The Switch Machine decisions, game-free (an offline test compiles this file and Homes.cs alone).
    internal static class Logic
    {
        // A switch's home. The numbers are only this mod's own; the file holds the words (HomeText), never the numbers.
        internal const int None = 0, Normal = 1, Reversed = 2;
        internal const string NormalText = "normal", ReversedText = "reversed";
        // A switch the player has said has no home, whatever the default (the file holds the word "none"; a word this code does not know reads the same, left alone).
        // An unknown word means no home, and is kept as it is when the file is rewritten (ParseHome, HomeBook.AddRaw, HomeBook.Save, Machine.OneBody).
        internal const int NoHome = 3;
        internal const string NoHomeText = "none";

        // The home a switch with none of its own is given (a setting, live; the file is never written for it). None is how every switch started and is the shipped
        // default: an update changes nothing until the player picks Normal. Changing the shipped default is this one constant.
        internal const string DefaultHomeKey = "defaultHome";
        internal const int DefaultHomeShipped = None;
        internal static readonly string[] DefaultHomeOptions = { "None", "Normal" };   // the dropdown, in order: the option's index is the home (None 0, Normal 1)
        // The choice's text as a home: Normal for "Normal" (any case), else None.
        internal static int ParseDefaultHome(string text) =>
            text != null && string.Equals(text.Trim(), "Normal", StringComparison.OrdinalIgnoreCase) ? Normal : None;
        internal static string DefaultHomeText(int home) => home == Normal ? "Normal" : "None";
        // A bulk change may send at most this many default-home switches home in one poll (the poll is once a second): turning the setting on with the whole map
        // standing reversed makes them all due on one pass, and the throws would be one burst. The rest stay due and go on the next passes, still by every rule.
        internal const int DefaultThrowsPerPass = 8;
        // The poll's list of the map's switches is read again after this many real seconds (a track piece added by another mod); also at a world load and a change of the setting.
        internal const double SwitchListSeconds = 300.0;

        // settings.json keys, defaults and the minutes range (the range is wide, today's value the default).
        internal const string EnabledKey = "enabled", ClearKey = "returnWhenClear", MinutesKey = "returnAfterMinutes", ReserveKey = "reserveSwitches", YieldKey = "yieldSeconds", LinesKey = "lineSwitches";
        internal const bool DefaultEnabled = true, DefaultClear = true, DefaultReserve = true, DefaultLines = true;
        internal const int DefaultMinutes = 10, MaxMinutes = 120, DefaultYield = 10, MaxYield = 600;

        // A train that is passing (a detour round a cut of cars that is about to clear the route). Settings: the three parts each on its own, and the wait's price.
        internal const string WaitKey = "waitForPassing", WaitCostKey = "passingWaitCost", FouledKey = "avoidFouled", ReplanKey = "replanOnRelease";
        internal const bool DefaultWait = true, DefaultFouled = true, DefaultReplan = true;
        // The wait's price in the route search's own unit (route meters; HeuristicCosts: DivergingRoute 20, ThrowSwitch 10, a standing car 5000): charged once for each passing train that a
        // stretch of the route runs over (Searcher.CheckForCars looks at it hop by hop; Passing.CheckPost counts a train once however many hops its cut spans), never for each car.
        // 60: worked out on the shipped map for a detour of that kind (a short route against a loop through five more switches): the loop is 98 m longer than the short route and tips the search at 120 in its own
        // cost; 60 is half of that, so a pass wins over a detour of that size and loses
        // only to one that is nearly free. A choice with that arithmetic behind it, not a measurement of how long a pass takes: a 16-car cut at yard speed (about 6.7 m/s) takes some
        // 35 s, which the detour would not, so the setting is there for a player who would rather go round.
        // Far under the 5000 a car that stands costs: a train that has stopped for PassingStopSeconds, or has no order, is not passing and keeps that price.
        internal const int DefaultWaitCost = 60, MaxWaitCost = 5000;
        internal static int ClampWaitCost(int c) => c < 0 ? 0 : c > MaxWaitCost ? MaxWaitCost : c;
        // Seconds a train may have stood and still count as passing (the game's own Car.IsStopped, which counts on its physics clock: seconds of play, stopped by a pause); one stopped
        // longer is standing, and its cars cost what the game charges. A train that has no waypoint order never passes.
        internal const float PassingStopSeconds = 15f;
        internal static bool IsPassing(bool waypointMove, bool stoppedLong) => waypointMove && !stoppedLong;
        // The wait's price for the trains a look found. 0 trains: nothing.
        internal static float PassingCharge(int perTrain, int trains) => trains <= 0 ? 0f : (float)perTrain * trains;
        // Two sets of ids share one: the passing train's route runs over the segment the searching train stands on (it is coming at us; the game's own price for its cars stays).
        internal static bool Overlap(ICollection<string> a, ICollection<string> b)
        {
            if (a == null || b == null) return false;
            foreach (string x in a) if (b.Contains(x)) return true;
            return false;
        }
        // A mover is coming at a route when its own route runs over one of that route's segments the other way. A segment is walked away from the end it is
        // entered from, so two routes meet head on where one enters a segment from end A and the other from end B. `fromA` and `fromB` are the mover's segments by the end it enters them
        // from; `segment` and `enteredFromA` are one step of the route asked about. Same way (one train behind the other) and a mere crossing are not against.
        internal static bool Against(ICollection<string> fromA, ICollection<string> fromB, string segment, bool enteredFromA)
        {
            ICollection<string> other = enteredFromA ? fromB : fromA;
            return segment != null && other != null && other.Contains(segment);
        }
        // How many times a search is run again for movers found coming at its route before every car is priced as the game prices it (the game's own plan, the mod out of it).
        internal const int OncomingRounds = 3;
        // What one train's search learned about which passing trains come at its route is kept this many real milliseconds, so the next plan of that
        // train starts with those trains priced as the game prices them and needs no search again to find them. After that it is found afresh (a train that has turned or arrived stops counting).
        internal const long OncomingKeepMs = 30000;
        // The searches run again for oncoming trains (every one is a whole game search) do not start closer together than this many real milliseconds; a plan asked inside the gap keeps
        // the first search's answer and only learns which trains were coming (the next plan of that train has them already). About three frames at 60 fps.
        internal const long ResearchGapMs = 50;
        internal static bool ResearchAllowed(long nowMs, long lastEndMs) => lastEndMs == long.MinValue || nowMs - lastEndMs >= ResearchGapMs;
        // The debug log's cost line: one summary this many real milliseconds apart, only when something was seen.
        internal const long CostLineMs = 30000;
        // A hold's end that means a train went over the switch and left it ("cleared" after a car was on it, "passed"); the others (route, replan, hand, far, stopped, deadlock...) are not a way going free.
        internal static bool ReplanReason(string why) => why == "cleared" || why == "passed";
        // A train is looked at again no sooner than this many game seconds after its last forced route update (the game's own off-route rebuild waits 10 real seconds).
        internal const double ReplanCooldown = 30.0;
        // A plan went round a held switch when the route the game finds with no cars in the way (its own first search) runs over that switch and through a car
        // of the train that holds it, and the route it took does neither. `onShort`: the switch is on the car-blind route; `holderMet`: the holder's cars were on that route and are not
        // on the one taken; `onRoute`: the route taken still uses the switch. Only such a switch earns the train a new route when it is let go.
        internal static bool WentRound(bool onShort, bool holderMet, bool onRoute) => onShort && holderMet && !onRoute;
        // The pick's memory of its last answer for a train and mark lasts this many game seconds from the last time it was asked (a Conductor stop never ends in the picker's commit or cancel).
        internal const double PickMemorySeconds = 300.0;
        internal static bool PickRemembered(double now, double at) => now >= at && now - at <= PickMemorySeconds;
        internal static bool ReplanDue(double now, double last) => last < 0 || now - last >= ReplanCooldown;

        // The file's word as a home: trimmed, any case. "none", and any word this version does not know, is NoHome (left alone, whatever the default; the file keeps the
        // word it had). None is a switch with no entry at all, which is where the default applies.
        internal static int ParseHome(string text)
        {
            if (text == null) return NoHome;
            string s = text.Trim();
            if (string.Equals(s, NormalText, StringComparison.OrdinalIgnoreCase)) return Normal;
            if (string.Equals(s, ReversedText, StringComparison.OrdinalIgnoreCase)) return Reversed;
            return NoHome;
        }

        // The word the file holds for a home (null for None: a switch with no home of its own and no exemption is not in the file).
        internal static string HomeText(int home) => home == Normal ? NormalText : home == Reversed ? ReversedText : home == NoHome ? NoHomeText : null;

        // The home a switch really has: its own (Normal or Reversed) wins; "none for this switch" is no home whatever the default; no entry follows the default.
        // Returns None, Normal or Reversed.
        internal static int Resolve(int stored, int defaultHome) =>
            stored == Normal || stored == Reversed ? stored : stored == NoHome ? None : (defaultHome == Normal ? Normal : None);
        // Where the resolved home comes from, for the debug log and the tooltip: "own", "default" (no entry, the setting gave it), "exempt" (stored none) or "none".
        internal static string Source(int stored, int defaultHome) =>
            stored == Normal || stored == Reversed ? "own" : stored == NoHome ? "exempt" : (Resolve(stored, defaultHome) != None ? "default" : "none");

        // The game's own position for a home: Normal is not thrown, Reversed is thrown (as SwitchStandClick does).
        internal static bool ThrownFor(int home) => home == Reversed;

        // The minutes setting as the poll uses it: 0 (off) to 120, a hand-edited value outside that is pulled in.
        internal static int ClampMinutes(int minutes) => minutes < 0 ? 0 : minutes > MaxMinutes ? MaxMinutes : minutes;

        // The route search's charge for a switch that has to be thrown (HeuristicCosts.ThrowSwitch, stock 10): none while the Auto Engineer lines switches, else the game's own.
        internal static int ThrowCost(int stock, bool lining) => lining ? 0 : stock;

        // Posed waypoints: which lining of the junctions under the train's body at a waypoint to plan to. The standing lining is the baseline. A candidate is eligible when it can be
        // planned, every switch it needs thrown can be thrown (feasible), and its route and goal body cross no more cars of other trains than the baseline's (a baseline the game refused is rescued only by a lining with no cars)
        // (The game's search counts a standing car as a soft cost, HeuristicCosts.CarBlockingRoute 5000 per car, Searcher.CheckForCars, but the length TryPlanRoute hands back
        // is the car-blind search's, so a lining through a parked train looked shortest). The cost compared is distance + hitCost * hits. A candidate wins over the baseline only by more than
        // PoseMargin of the baseline's distance (a tie keeps what the game would have done); the cheapest eligible one wins, the first on a tie.
        // Hysteresis: `prev` is the candidate the last answer for this train and mark was (-1: the baseline, or none). It is kept while it is still eligible and no plan, the baseline
        // included, is cheaper than it by more than its own margin. Returns the candidate's index, or -1 for the baseline.
        // Only a waypoint with a body side (posed) whose plan the game has not already laid along its own route is looked at.
        internal static bool PoseApplies(bool posed, bool followsRoute) => posed && !followsRoute;
        // The game's own refusal for a train already at the mark (TryAcceptPosedRoute: the route is under 1 m, "<name> Already positioned at waypoint."; Plan returns it unplanned). That
        // is the game's answer, not a route to improve: a candidate lining is a different goal and would plan a loop away from where the train stands.
        internal static bool AlreadyPositioned(bool planned, string message) =>
            !planned && message != null && message.IndexOf("Already positioned", StringComparison.OrdinalIgnoreCase) >= 0;
        // The least a lining must gain, in meters of route: 25 (about one long car, and a lining that saves less is not worth throwing switches for) or 5% of the route, whichever is more.
        // A choice, not a measurement; the old 1 m margin is inside it.
        internal const float PoseMinGainMeters = 25f, PoseGainFraction = 0.05f;
        internal const int PoseMaxCandidates = 8;
        internal static float PoseMargin(float distance) => Math.Max(PoseMinGainMeters, PoseGainFraction * distance);
        private static bool PoseEligible(bool baseOk, int baseHits, bool ok, bool feasible, int hits) => ok && feasible && hits <= (baseOk ? baseHits : 0);
        internal static int PickPose(bool baseOk, float baseDistance, int baseHits, int hitCost, bool[] ok, float[] distance, int[] hits, bool[] feasible, int prev)
        {
            float baseCost = baseDistance + (float)hitCost * baseHits;
            int best = -1; float bestCost = 0f;
            for (int i = 0; i < ok.Length; i++)
            {
                if (!PoseEligible(baseOk, baseHits, ok[i], feasible[i], hits[i])) continue;
                float cost = distance[i] + (float)hitCost * hits[i];
                if (best >= 0 && !(cost < bestCost)) continue;
                best = i; bestCost = cost;
            }
            if (best < 0) return -1;
            if (prev >= 0 && prev < ok.Length && PoseEligible(baseOk, baseHits, ok[prev], feasible[prev], hits[prev]))
            {
                float prevCost = distance[prev] + (float)hitCost * hits[prev];
                float lowest = baseOk ? Math.Min(baseCost, bestCost) : bestCost;
                if (prevCost <= lowest + PoseMargin(distance[prev])) return prev;   // nothing is clearly cheaper than the pick it already has: it stays
            }
            if (baseOk && !(bestCost < baseCost - PoseMargin(baseDistance))) return -1;
            return best;
        }

        // A switch the reservation holds for a train that is not one of this train's cars cannot be thrown by this train's Auto Engineer.
        internal static bool HeldByOther(string holder, IEnumerable<string> ownCarIds)
        {
            if (holder == null) return false;
            foreach (string id in ownCarIds) if (id == holder) return false;
            return true;
        }

        // One switch of the debug log's plan line: "<id>:<need><now>" (N normal, R reversed, ? not known), "c" after a CTC switch, "*" when the planner's wanted position is
        // known and is not the one the switch has.
        internal static string PlanToken(string id, int need, int now, bool ctc) =>
            id + ":" + PlanWord(need) + PlanWord(now) + (ctc ? "c" : "") + (need != None && need != now ? "*" : "");

        private static string PlanWord(int pos) => pos == Normal ? "N" : pos == Reversed ? "R" : "?";

        // The yield seconds as the reservation uses it: 0 (at once) to 600, a hand-edited value outside that is pulled in.
        internal static int ClampYield(int seconds) => seconds < 0 ? 0 : seconds > MaxYield ? MaxYield : seconds;

        // Consecutive clear polls a crossing must be followed by before the switch goes home (the game's occupancy test is a small zone
        // at the points; one clear sample could be a gap inside a long cut).
        internal const int ClearPolls = 2;

        // One switch's run-time state: where its away spell began (game seconds), whether a car has been on it since, how many clear
        // polls in a row it has had, whether the last due verdict was by a crossing, and when its last refusal and last "held" line
        // were logged (real seconds).
        internal sealed class Track
        {
            internal bool Away, Passed, ByClear;
            internal int Clears;
            internal double Since;
            internal double LastLog = double.NegativeInfinity, LastHeldLog = double.NegativeInfinity;
            internal void Reset() { Away = false; Passed = false; ByClear = false; Clears = 0; }
        }

        internal enum Verdict { Idle, Wait, Hold, Throw }

        // The poll's decision for one switch with a home, in the order set out below.
        //   away      the switch stands in the other position than its home
        //   occupied  the game's own test says it cannot go home: !CanSetSwitch(node, home, out car)
        //   now       game seconds (TimeWeather.Now.TotalSeconds)
        // At home: Idle, and the spell ends (the next time it is away it is a new one). Away with a car on it: Hold, and a car has
        // passed. Away and clear: Throw once a car has passed and ClearPolls polls in a row have been clear (when returnWhenClear) or the
        // minutes are up (when minutes is above 0), whichever is first; else Wait. A clock that went back restarts the spell's timer rather than expiring it.
        internal static Verdict Decide(Track t, bool away, bool occupied, double now, bool returnWhenClear, int minutes)
        {
            if (!away) { t.Reset(); return Verdict.Idle; }
            if (!t.Away) { t.Away = true; t.Since = now; }   // Passed is already false: Reset cleared it at home
            if (now < t.Since) t.Since = now;
            if (occupied) { t.Passed = true; t.Clears = 0; return Verdict.Hold; }
            if (t.Clears < ClearPolls) t.Clears++;
            bool byClear = returnWhenClear && t.Passed && t.Clears >= ClearPolls;
            t.ByClear = byClear;
            bool byTime = minutes > 0 && now - t.Since >= minutes * 60.0;
            return byClear || byTime ? Verdict.Throw : Verdict.Wait;
        }

        // The throw home is needed only while the switch is not already in the home's position. Asked at the poll (away) and again at the throw itself: the game's own
        // restore of an Auto Engineer's switch (AutoEngineerPlanner.RestoreSwitches) may have put it there since, and then there is nothing to send.
        internal static bool NeedsThrow(bool isThrown, bool wantThrown) => isThrown != wantThrown;

        // After a Throw verdict: never a CTC switch (the interlocking owns it), never one an Auto Engineer route still holds.
        internal static bool MayThrow(bool ctc, bool aeClaimed) => !ctc && !aeClaimed;

        // The home menu replaces the game's right-click toast on this stand: on the host, on a right click, on an ordinary switch.
        internal static bool MenuApplies(bool host, bool secondary, bool ctc) => host && secondary && !ctc;

        // A refusal is logged at most once a minute per switch (real seconds). True when this one may be.
        internal static bool MayLog(Track t, double realNow)
        {
            if (realNow - t.LastLog < 60.0) return false;
            t.LastLog = realNow;
            return true;
        }

        // A held-by-AE line is logged at most once a minute per switch (real seconds), on its own clock. True when this one may be.
        internal static bool MayLogHeld(Track t, double realNow)
        {
            if (realNow - t.LastHeldLog < 60.0) return false;
            t.LastHeldLog = realNow;
            return true;
        }

        // Why a switch went home, for its log line: by a crossing, or by the minutes setting.
        internal static string WhyHome(Track t, int minutes) =>
            t.ByClear ? "after the train cleared" : "after " + minutes + (minutes == 1 ? " minute" : " minutes");

        // The tooltip's added line: "Home: Normal" or "Home: Reversed"; null with no home. "(default)" after a home the setting gave, and with the setting on Normal a switch
        // that was told it has no home says so ("Home: None"), so the player can see why it stays where it is put.
        internal static string TooltipLine(int stored, int defaultHome)
        {
            if (stored == Normal) return "\nHome: Normal";
            if (stored == Reversed) return "\nHome: Reversed";
            if (stored == NoHome) return defaultHome == Normal ? "\nHome: None" : null;
            return defaultHome == Normal ? "\nHome: Normal (default)" : null;
        }
        internal static string TooltipLine(int home) => TooltipLine(home, None);

        // The menu's buttons, in order. With the default None: Normal, Reversed, None. With the default Normal: the default (None as an option stands for "no entry"),
        // Normal, Reversed, and NoHome ("none for this switch").
        internal static int[] MenuOptions(int defaultHome) =>
            defaultHome == Normal ? new[] { None, Normal, Reversed, NoHome } : new[] { Normal, Reversed, None };
        // The button that is marked: with the default None a switch that was told it has no home reads as None.
        internal static int MenuCurrent(int stored, int defaultHome) => defaultHome != Normal && stored == NoHome ? None : stored;
        // What a button stores. With the default None the third button clears the entry, but a switch that was told it has no home keeps that (so turning the setting to Normal later
        // does not lose it).
        internal static int MenuStores(int option, int stored, int defaultHome) => defaultHome != Normal && option == None && stored == NoHome ? NoHome : option;
        // The menu's labels, the current one marked. With the default None these are the three plain labels.
        internal static string MenuLabel(int option, int current, int defaultHome)
        {
            string name = option == Normal ? "Normal" : option == Reversed ? "Reversed"
                        : option == NoHome ? "None (stays where it is put)"
                        : defaultHome == Normal ? "Default (Normal)" : "None";
            return "Home: " + name + (option == current ? " (current)" : "");
        }
        internal static string MenuLabel(int option, int current) => MenuLabel(option, current, None);
        // The toast after a button.
        internal static string MenuToast(int option, int defaultHome) =>
            option == Normal ? "Home set: Normal" : option == Reversed ? "Home set: Reversed" : option == NoHome ? "Home set: None (stays where it is put)"
            : defaultHome == Normal ? "Home set: Default (Normal)" : "Home cleared";

        // Mono inlines a method whose IL is under 20 bytes, or any marked AggressiveInlining (mini's inline_limit, 20). A patched
        // method that could be inlined would never see its patch in the callers that inlined it.
        internal const int InlineLimitBytes = 20;
        internal static bool MayInline(int ilBytes, bool aggressive) => aggressive || ilBytes < InlineLimitBytes;
    }

    // What the hooks and the poll read: volatile values recomputed on an event (a settings load or save, a world load).
    // The passing trains each searching train's plan found coming at its route (Passing.Recheck), kept for Logic.OncomingKeepMs real milliseconds from when each was first found.
    // Game-free; the clock is the caller's.
    internal sealed class OncomingMemo
    {
        private readonly Dictionary<string, Dictionary<string, long>> _by = new Dictionary<string, Dictionary<string, long>>();
        private readonly List<string> _gone = new List<string>();
        internal int Trains => _by.Count;
        internal void Clear() { _by.Clear(); }
        // `mover` was found coming at the route of `searcher`'s plan. Its first time is kept: a train that stays oncoming is found again after the keep time, not renewed by being asked.
        internal void Learn(string searcher, string mover, long nowMs)
        {
            if (searcher == null || mover == null) return;
            Dictionary<string, long> d;
            if (!_by.TryGetValue(searcher, out d))
            {
                if (_by.Count >= 64) _by.Clear();
                d = new Dictionary<string, long>(); _by[searcher] = d;
            }
            if (!d.ContainsKey(mover)) d[mover] = nowMs;
        }
        // The route just planned still runs against `mover` (the caller checked): it is still coming, so its time starts again. Never makes an entry.
        internal void Renew(string searcher, string mover, long nowMs)
        {
            Dictionary<string, long> d;
            if (searcher != null && mover != null && _by.TryGetValue(searcher, out d) && d.ContainsKey(mover)) d[mover] = nowMs;
        }
        // Puts into `into` every train still kept for `searcher` that `alive` still knows (an expired or gone one is dropped here). Returns how many it put.
        internal int Seed(string searcher, long nowMs, Func<string, bool> alive, HashSet<string> into)
        {
            Dictionary<string, long> d;
            if (searcher == null || !_by.TryGetValue(searcher, out d)) return 0;
            _gone.Clear();
            int n = 0;
            foreach (KeyValuePair<string, long> kv in d)
            {
                if (nowMs - kv.Value >= Logic.OncomingKeepMs || (alive != null && !alive(kv.Key))) { _gone.Add(kv.Key); continue; }
                into.Add(kv.Key); n++;
            }
            for (int i = 0; i < _gone.Count; i++) d.Remove(_gone[i]);
            if (d.Count == 0) _by.Remove(searcher);
            return n;
        }
    }

    // The trains whose plan stood on a route through a train coming at it because a search run again fell inside the gap (Passing.Recheck). Each is owed ONE forced route
    // update at a later poll, one train a poll, in the order they were asked; a train asked twice before its turn is owed once. Game-free.
    internal sealed class ForceQueue
    {
        internal const int Max = 32;
        private readonly List<string> _ids = new List<string>();
        internal int Count => _ids.Count;
        internal bool Contains(string id) => id != null && _ids.Contains(id);
        internal bool Add(string id)
        {
            if (id == null || _ids.Count >= Max || _ids.Contains(id)) return false;
            _ids.Add(id);
            return true;
        }
        internal string TakeOne()
        {
            if (_ids.Count == 0) return null;
            string id = _ids[0]; _ids.RemoveAt(0);
            return id;
        }
        internal void Clear() { _ids.Clear(); }
    }

    // What the search hooks cost, for the debug log's one line every Logic.CostLineMs (game-free; the counters are plain ints, the times are added only while the debug log is on).
    internal sealed class SearchStats
    {
        internal int Searches, Again, Memo, Gap;   // plans seen, searches run again, plans that needed none because the memo had their trains, plans left as first priced (the gap): totals since the world loaded
        internal double AgainMs, HookMs, MaxMs;    // time inside the re-searches, inside all the hooks (a plan's Search hook includes its re-searches); MaxMs is the longest one plan since the last line
        private long _since = long.MinValue;
        private int _s0, _a0, _m0, _g0; private double _am0, _hm0;   // the totals at the last line
        internal long Since => _since;
        // What the line says: the change since the last line.
        internal int LineSearches => Searches - _s0;
        internal int LineAgain => Again - _a0;
        internal int LineMemo => Memo - _m0;
        internal int LineGap => Gap - _g0;
        internal double LineAgainMs => AgainMs - _am0;
        internal double LineHookMs => HookMs - _hm0;
        internal void Reset() { Searches = Again = Memo = Gap = 0; AgainMs = HookMs = MaxMs = 0; _s0 = _a0 = _m0 = _g0 = 0; _am0 = _hm0 = 0; _since = long.MinValue; }
        // True Logic.CostLineMs after the first thing seen (and again after each line), with something seen since the last line.
        internal bool Due(long nowMs)
        {
            if (_since == long.MinValue) _since = nowMs;
            return LineSearches > 0 && nowMs - _since >= Logic.CostLineMs;
        }
        // After a line: the next one counts from here.
        internal void Restart(long nowMs) { _s0 = Searches; _a0 = Again; _m0 = Memo; _g0 = Gap; _am0 = AgainMs; _hm0 = HookMs; MaxMs = 0; _since = nowMs; }
        internal void Plan(double ms) { if (ms > MaxMs) MaxMs = ms; }
    }

    internal static class Live
    {
        private static volatile bool _up, _enabled = Logic.DefaultEnabled, _clear = Logic.DefaultClear, _reserve = Logic.DefaultReserve;
        private static volatile bool _lines = Logic.DefaultLines;
        private static volatile bool _wait = Logic.DefaultWait, _fouled = Logic.DefaultFouled, _replan = Logic.DefaultReplan;
        private static volatile bool _searchLive;    // the search patches are in and wanted (AeReserve.SyncSearch sets it)
        private static volatile int _waitCost = Logic.DefaultWaitCost;
        private static volatile bool _linesLive;     // the lining patch is on and its setting is (AeReserve.SyncLines sets it)
        private static volatile bool _poseLive;      // the pose patches are in and the lining is on (AeReserve.SyncPose sets it)
        private static volatile bool _reserveLive;   // the throw-path patches are in and the reservation is wanted (AeReserve.Sync sets it) and have not stood down
        private static volatile bool _reserveDown;   // too many failures in the reservation code: it stands down until the next world load
        private static volatile int _minutes = Logic.DefaultMinutes, _yield = Logic.DefaultYield;
        private static volatile int _defaultHome = Logic.DefaultHomeShipped;   // the home of a switch with none of its own (None or Normal)
        private static volatile bool _down;   // too many failures in this world: the mod stands down until the next world load
        private static volatile bool _menuDown, _tipDown;   // one hook failed too many times in a row: that hook alone stands down until the next world load

        // The master gate: false from the start of OnModUnload and OnModLoad until the stand's hooks are in; every patch body tests it first, directly or through a *On property below.
        internal static bool Up => _up;
        internal static bool Enabled => _enabled;
        internal static bool Clear => _clear;
        internal static bool Reserve => _reserve;
        // The patch sets are in and wanted now (the feature flags the Sync methods in AeReserve set; Reset clears them all).
        internal static bool ReserveLive => _reserveLive;
        internal static bool LinesLive => _linesLive;
        // The reservation rules act only while the master switch, the setting and the patches are all on (a prefix that sees false runs the game's own method).
        internal static bool ReserveOn => _up && _reserveLive && _enabled && _reserve && !_reserveDown && !_down;
        internal static bool ReserveDown => _reserveDown;
        // The route search's switch charge is dropped only while the reservation is on (same switches, same stand-down) and its own setting and patch are on.
        internal static bool Lines => _lines;
        internal static bool LinesOn => _linesLive && _lines && ReserveOn;
        // Each part acts only while the reservation is on; the wait also needs its patches.
        internal static bool Wait => _wait;
        internal static bool Fouled => _fouled;
        internal static bool Replan => _replan;
        // The pose patches (the lining's second part) act only while the lining does and their own set is in.
        internal static bool PoseOn => _poseLive && LinesOn;
        // The picker's commit and cancel only end the remembered picks, while the pose set is in and wanted.
        internal static bool PoseLive => _up && _poseLive;
        // The search patches are in and wanted. Every search hook tests SearchOn (settings and reserve too), so with both settings off each returns at once.
        internal static bool SearchLive => _up && _searchLive;
        internal static bool WaitOn => _searchLive && _wait && ReserveOn;
        // The search patches have work to do: the wait prices a passing train, the re-plan needs to know which trains a plan went round.
        internal static bool SearchOn => _searchLive && (_wait || _replan) && ReserveOn;
        internal static bool FouledOn => _fouled && LinesOn;   // the pick it feeds is the lining's
        internal static bool ReplanOn => _replan && ReserveOn;
        internal static int WaitCost => _waitCost;
        internal static int Minutes => _minutes;
        internal static int YieldSeconds => _yield;
        internal static int DefaultHome => _defaultHome;
        internal static bool Down => _down;
        internal static bool MenuDown => _menuDown;
        internal static bool TipDown => _tipDown;

        internal static void Reset()
        {
            _up = false; _down = false; _menuDown = false; _tipDown = false;
            _enabled = Logic.DefaultEnabled; _clear = Logic.DefaultClear; _minutes = Logic.DefaultMinutes;
            _reserve = Logic.DefaultReserve; _reserveLive = false; _reserveDown = false; _yield = Logic.DefaultYield;
            _lines = Logic.DefaultLines; _linesLive = false; _poseLive = false; _defaultHome = Logic.DefaultHomeShipped;
            _wait = Logic.DefaultWait; _fouled = Logic.DefaultFouled; _replan = Logic.DefaultReplan; _searchLive = false; _waitCost = Logic.DefaultWaitCost;
        }
        internal static void SetUp(bool on) { _up = on; }
        internal static void SetSettings(bool enabled, bool clear, int minutes, bool reserve)
        {
            _enabled = enabled; _clear = clear; _minutes = Logic.ClampMinutes(minutes); _reserve = reserve;
        }
        internal static void SetDefaultHome(int home) { _defaultHome = home == Logic.Normal ? Logic.Normal : Logic.None; }
        internal static void SetYield(int seconds) { _yield = Logic.ClampYield(seconds); }
        internal static void SetLines(bool on) { _lines = on; }
        internal static void SetLinesLive(bool on) { _linesLive = on; }
        internal static void SetPoseLive(bool on) { _poseLive = on; }
        internal static void SetPassing(bool wait, int waitCost, bool fouled, bool replan) { _wait = wait; _waitCost = Logic.ClampWaitCost(waitCost); _fouled = fouled; _replan = replan; }
        internal static void SetSearchLive(bool on) { _searchLive = on; }
        internal static void SetReserveLive(bool on) { _reserveLive = on; }
        internal static void StandDownReserve() { _reserveDown = true; }
        internal static void StandDown() { _down = true; }
        internal static void StandDownMenu() { _menuDown = true; }
        internal static void StandDownTip() { _tipDown = true; }
        internal static void WorldLoaded() { _down = false; _menuDown = false; _tipDown = false; _reserveDown = false; }   // every "tried once" latch resets on a world load
    }
}
