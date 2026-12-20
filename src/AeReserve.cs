using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Game.Messages;
using Game.Notices;
using HarmonyLib;
using KeyValue.Runtime;
using Model;
using Model.AI;
using Track;
using Track.Search;
using UnityEngine;

namespace SwitchMachine
{
    // The Auto Engineer reservation, game side. The rules are Reserve.cs; this file is the three places the planner is told no, the
    // world the rules ask about, and the poll that keeps the holds honest. Host only (the planners exist only there).
    //
    // The planner (AutoEngineerPlanner) throws a switch in three ways, and all of them end in one of two private methods:
    //   TrySetSwitch(node, thrown)    the route loop and the fouling flip; returns Occupied, CTC or Success
    //   SetSwitchThrown(node, thrown) TrySetSwitch's last step, and the one restore after a train has passed (RestoreSwitches)
    // and its speed side walks past a switch set against it only while CheckThrowable (static) says the switch can be thrown
    // (the walk's TryAdvancePastSwitch); when it says no, the train stops short of the fouling distance with the reason it gives (from the StopAnnounce enum alone: a mod hold answers SwitchAgainst, "Switch Against"; a car on the switch is the game's own SwitchFouled).
    // Two different refusals, two different words. A refused TrySetSwitch is read by the route loop as "something is on it" (Occupied) and
    // ends that pass of the loop; it says nothing to the speed side, so a train held at a FACING switch (its route enters through the stem) keeps the status
    // of its waypoint, "Running to waypoint", and stands there with no stop reason of its own. Only the look-ahead's refusal (CheckThrowable, a
    // trailing move over a switch set against it) reads "Switch Against". (Worked out from the game's code, not observed in play.)
    // Three prefixes, each a plain "run the game's own method" while the setting is off, the patches are not on, or anything is unbound:
    //   TrySetSwitch     a switch held by another train answers Occupied, which the route loop reads as "something is on it"
    //   SetSwitchThrown  the same refusal for a restore (a train that has passed puts a switch back; a held switch stays)
    //   CheckThrowable   a switch held by another train answers "can't": the second train stops short of it with "Switch Against", and the Conductor mod
    //                    reads that as waiting on traffic, never a stall (its StallLogic.TrafficHold). A train stood by TrySetSwitch alone does not say it: Conductor
    //                    reads this mod's feed (FEEDS.md) for that case.
    // The patches go on only while the setting is on (Sync) and come off when it is turned off.
    // A fourth patch, its own setting (lineSwitches): a postfix on the getter HeuristicCosts.AutoEngineer (Track.Search.HeuristicCosts, one caller,
    // TryPlanRoute) that sets ThrowSwitch to 0. The route search charges 10 for every switch not already set the way the route
    // needs it (Searcher.GetCostToTraverseSegment), so with the switch machine homing switches a plan favored whatever happened to be
    // lined; with the charge gone the plan is the least-cost route whatever the alignment, the planner throws as it goes (the route loop), and the three
    // prefixes above make it wait its turn at a held switch. DivergingRoute 20, CarBlockingRoute 5000 and ThrowSwitchCTCLocked 1000 are left as they are.
    // It acts only while the reservation is live (same on/off, same stand-down) on the host, and a getter that can't be patched costs only this fix.
    //
    // Checked at load: the three planner methods, their parameter lists, the IL size of each (a method mono inlines never sees a patch), the nested
    // enum SetSwitchResult with Occupied (the refusal), the private field _locomotive (BaseLocomotive), StopAnnounce.SwitchAgainst, and that
    // the route fields (see AeClaims) bound. Anything missing: the three patches are not applied, one log line, the game runs as it does without the mod.
    // Checked at load: HeuristicCosts.AutoEngineer (a public static getter on the public struct Track.Search.HeuristicCosts, returning the struct; its public int field
    // ThrowSwitch) with its IL size (a getter mono inlines never sees a patch: 4 fields set from a local, far over 20 bytes in the game as shipped); the stock values 20, 10, 1000, 5000.
    // Checked at load: AutoEngineerPlanner.TryGetDesiredSwitchSetting(int, out TrackNode, out bool) (private, instance, bool): the position the route loop wants a route
    // step's switch in; the debug log's "plan" line asks it, so the log says what the planner itself will throw. Optional: without it the line says "?".
    // Checked at load: NoticeExtensions.PostNotice (the waiting notice), Car.DisplayName, the route walk (Step.Node, TrackNode.Position, the _route list as a replan identity).
    // Checked at load: Graph.DecodeSwitchAt(TrackNode, out TrackSegment enter, out a, out b): `enter` is the switch's stem (the single-track side); public, bool, four parameters, the last three out TrackSegment.
    // Checked at load: a route step's Location (a public field of RouteSearch.Step, a Track.Location struct) with the public field `segment`: the segment a node step was reached on (Searcher.AddNodeFromSegment); it is the stem for a facing move.
    // Checked at load: IGraphView.CalculateFoulingDistance(TrackNode) (GraphFoulingExtension, public static, float): the planner's own measure of a switch's fouling point, with its +10 m.
    // Checked at load: Car.id, TrainController.TryGetCarForId and Cars, IntegrationSet.Cars (first and last car of a train), Car.IsStopped(float),
    // Car.GetCenterPosition(), Graph.IsSwitch(TrackNode), BaseLocomotive.set (the cars of the train), TrainController.CanSetSwitch against the other
    // position as the "a car of this train is on it" test.
    internal static class AeReserve
    {
        private const int StandDownAfter = 5;
        private const string WaitKey = "sm-wait";

        private static FieldInfo _loco;
        private static MethodInfo _trySet, _setThrown, _check;
        private static MethodInfo _costs, _desired;   // the getter HeuristicCosts.AutoEngineer; TryGetDesiredSwitchSetting (the plan line only)
        private static MethodInfo _plan;                  // PosedWaypoint.Plan (PoseLining.cs)
        private static MethodInfo _pickDone, _pickCancel;   // the destination picker's commit and cancel (they end the remembered picks)
        private static MethodInfo _enemy, _checkCars, _search;   // Searcher.EnemyCarAt and CheckForCars (Passing.cs) and Search
        private static bool _linesOk, _poseOk, _searchOk;
        private static object _occupied;     // SetSwitchResult.Occupied, boxed once
        private static bool _resolved, _logged;
        // The four groups of patches, each latched once per process in PatchOnce; nothing is ever taken off. Whether a group is wanted is the Live flag.
        private const string KeyReserve = "reserve", KeyLines = "lines", KeyPose = "pose", KeySearch = "search";
        private static readonly HashSet<string> _held = new HashSet<string>();   // groups whose refusal has been said (once each per process)
        private static int _failures;
        private static int _costFailures;   // the price-list postfix's own count (see Failed)
        private static readonly World W = new World();
        internal static readonly Reservations Book = new Reservations();
        internal static Action<string> Warn;

        // OnModUnload: the patches stay in the game (see PatchOnce) and Live.Reset has switched them off; this empties what they kept. Statics survive a mod-set change.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Unloaded() { Book.Clear("world"); Book.Event = null; Book.Notice = null; World.Forget(); _planned.Clear(); Moves.Clear(); PoseLining.ForgetPicks(); Live.SetSearchLive(false); Live.SetPoseLive(false); Passing.Clear(); Replan.Clear(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ResetWorld() { Book.Clear("world"); _failures = 0; _costFailures = 0; PoseLining.ResetWorld(); _logged = false; World.Forget(); _planned.Clear(); Moves.Clear(); Passing.Clear(); Replan.Clear(); }

        // Resolved at mod load. Null when everything the three prefixes need is there; else what is missing (for the one log line). Never throws.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string Resolve()
        {
            _resolved = false; _loco = null; _trySet = null; _setThrown = null; _check = null; _occupied = null;
            _costs = null; _desired = null; _linesOk = false; _plan = null; _poseOk = false;
            _enemy = null; _checkCars = null; _search = null; _searchOk = false; Replan.Force = null; Passing.IgnoredField = null; Passing.ImpasseField = null; Passing.SearchMethod = null;
            string lines = ResolveLines();
            if (lines != null) Warn?.Invoke("Auto Engineer lines switches isn't available on this game version (not found: " + lines + "); the game plans routes as it does without the mod.");
            string pose = ResolvePose();
            if (pose != null) Warn?.Invoke("Auto Engineer lines switches can't lay the train's body either way at a waypoint on this game version (not found: " + pose + "); the game lays it as it does without the mod.");
            string search = ResolveSearch();
            if (search != null) Warn?.Invoke("Auto Engineer waits for a passing train, and the re-plan when a switch is let go, aren't available on this game version (not found: " + search + "); the game prices every car on the route the same.");
            if (!AeClaims.Precise) return "the planner's route fields";
            const BindingFlags inst = BindingFlags.NonPublic | BindingFlags.Instance, stat = BindingFlags.NonPublic | BindingFlags.Static;
            Type pt = typeof(AutoEngineerPlanner);
            FieldInfo lf = pt.GetField("_locomotive", inst);
            if (lf == null || lf.FieldType != typeof(BaseLocomotive)) return "AutoEngineerPlanner._locomotive";
            Type res = pt.GetNestedType("SetSwitchResult", BindingFlags.NonPublic);
            if (res == null || !res.IsEnum) return "AutoEngineerPlanner.SetSwitchResult";
            object occupied;
            try { occupied = Enum.Parse(res, "Occupied"); } catch (Exception) { return "SetSwitchResult.Occupied"; }
            MethodInfo ts = pt.GetMethod("TrySetSwitch", inst, null, new[] { typeof(TrackNode), typeof(bool) }, null);
            if (ts == null || ts.ReturnType != res) return "AutoEngineerPlanner.TrySetSwitch(TrackNode, bool)";
            MethodInfo st = pt.GetMethod("SetSwitchThrown", inst, null, new[] { typeof(TrackNode), typeof(bool) }, null);
            if (st == null || st.ReturnType != typeof(void)) return "AutoEngineerPlanner.SetSwitchThrown(TrackNode, bool)";
            MethodInfo ck = pt.GetMethod("CheckThrowable", stat);
            if (ck == null || ck.ReturnType != typeof(bool)) return "AutoEngineerPlanner.CheckThrowable";
            ParameterInfo[] cp = ck.GetParameters();
            if (cp.Length != 4 || cp[0].ParameterType != typeof(TrackNode) || cp[1].ParameterType != typeof(TrainController)
                || cp[2].ParameterType != typeof(ICollection<Car>) || cp[3].ParameterType != typeof(StopAnnounce).MakeByRefType() || !cp[3].IsOut)
                return "AutoEngineerPlanner.CheckThrowable(TrackNode, TrainController, ICollection<Car>, out StopAnnounce)";
            Type seg = typeof(TrackSegment), segRef = seg.MakeByRefType();
            MethodInfo dsa = typeof(Graph).GetMethod("DecodeSwitchAt", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(TrackNode), segRef, segRef, segRef }, null);
            if (dsa == null || dsa.ReturnType != typeof(bool)) return "Graph.DecodeSwitchAt(TrackNode, out TrackSegment, out TrackSegment, out TrackSegment)";
            FieldInfo stepLoc = typeof(RouteSearch.Step).GetField("Location", BindingFlags.Public | BindingFlags.Instance);
            if (stepLoc == null || stepLoc.FieldType != typeof(Location)) return "RouteSearch.Step.Location";
            FieldInfo locSeg = typeof(Location).GetField("segment", BindingFlags.Public | BindingFlags.Instance);
            if (locSeg == null || locSeg.FieldType != seg) return "Location.segment";
            MethodInfo fd = typeof(GraphFoulingExtension).GetMethod("CalculateFoulingDistance", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(IGraphView), typeof(TrackNode) }, null);
            if (fd == null || fd.ReturnType != typeof(float)) return "GraphFoulingExtension.CalculateFoulingDistance(IGraphView, TrackNode)";
            string small = Hooks.TooSmall(ts, "AutoEngineerPlanner.TrySetSwitch") ?? Hooks.TooSmall(st, "AutoEngineerPlanner.SetSwitchThrown") ?? Hooks.TooSmall(ck, "AutoEngineerPlanner.CheckThrowable");
            if (small != null) return small;
            _loco = lf; _trySet = ts; _setThrown = st; _check = ck; _occupied = occupied; _resolved = true;
            return null;
        }

        // The getter the lining patch rides on, and the field it sets; null when both are there and the getter is too big to be inlined. Else what is missing.
        // The planner's own question for the plan line is optional (no plan line needs it to be there). Never throws.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ResolveLines()
        {
            MethodInfo get = typeof(HeuristicCosts).GetMethod("get_AutoEngineer", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (get == null || get.ReturnType != typeof(HeuristicCosts)) return "HeuristicCosts.AutoEngineer";
            FieldInfo f = typeof(HeuristicCosts).GetField("ThrowSwitch", BindingFlags.Public | BindingFlags.Instance);
            if (f == null || f.FieldType != typeof(int)) return "HeuristicCosts.ThrowSwitch";
            string small = Hooks.TooSmall(get, "HeuristicCosts.AutoEngineer");
            if (small != null) return small;
            _costs = get; _linesOk = true;
            MethodInfo d = typeof(AutoEngineerPlanner).GetMethod("TryGetDesiredSwitchSetting", BindingFlags.NonPublic | BindingFlags.Instance, null,
                new[] { typeof(int), typeof(TrackNode).MakeByRefType(), typeof(bool).MakeByRefType() }, null);
            if (d != null && d.ReturnType == typeof(bool)) _desired = d;
            return null;
        }

        // The route search's car look (Searcher.EnemyCarAt and CheckForCars, internal class, found by name), its Search, and the planner's forced route update; the search patches need
        // the three methods and both fields, and the re-plan needs them too (they tell it what a plan went round) besides its own method. Null when all of it is there. Never throws.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ResolveSearch()
        {
            Type st = typeof(Graph).Assembly.GetType("Track.Search.Searcher", false);
            MethodInfo upd = typeof(AutoEngineerPlanner).GetMethod("UpdateWaypointRouteIfNeeded", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(bool), typeof(float) }, null);
            if (upd != null && upd.ReturnType == typeof(void)) Replan.Force = upd;
            if (st == null) return "Track.Search.Searcher";
            const BindingFlags inst = BindingFlags.NonPublic | BindingFlags.Instance;
            MethodInfo enemy = st.GetMethod("EnemyCarAt", inst, null, new[] { typeof(Location), typeof(float), typeof(Car).MakeByRefType() }, null);
            if (enemy == null || enemy.ReturnType != typeof(bool)) return "Searcher.EnemyCarAt";
            MethodInfo check = st.GetMethod("CheckForCars", inst, null, new[] { typeof(Location), typeof(Location), typeof(Location).MakeByRefType(), typeof(float).MakeByRefType() }, null);
            if (check == null || check.ReturnType != typeof(bool)) return "Searcher.CheckForCars";
            FieldInfo ign = st.GetField("_checkForCarsIgnored", inst), imp = st.GetField("_checkForCarsImpasse", inst);
            if (ign == null || ign.FieldType != typeof(HashSet<Car>)) return "Searcher._checkForCarsIgnored";
            if (imp == null || imp.FieldType != typeof(HashSet<Car>)) return "Searcher._checkForCarsImpasse";
            MethodInfo find = st.GetMethod("Search", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(List<RouteSearch.Step>), typeof(int), typeof(int).MakeByRefType() }, null);
            if (find == null || find.ReturnType != typeof(bool)) return "Searcher.Search";
            string small = Hooks.TooSmall(enemy, "Searcher.EnemyCarAt") ?? Hooks.TooSmall(check, "Searcher.CheckForCars") ?? Hooks.TooSmall(find, "Searcher.Search");
            if (small != null) return small;
            _enemy = enemy; _checkCars = check; _search = find; Passing.IgnoredField = ign; Passing.ImpasseField = imp; Passing.SearchMethod = find; _searchOk = true;
            return null;
        }

        // PosedWaypoint.Plan and the members PoseLining calls; null when all are there and Plan is too big to be inlined, else what is missing. Never throws.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ResolvePose()
        {
            MethodInfo plan = typeof(Model.AI.Waypoints.PosedWaypoint).GetMethod("Plan", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(BaseLocomotive), typeof(IGraphView), typeof(Location), typeof(string), typeof(WaypointEnd), typeof(BodyToward), typeof(IReadOnlyList<JunctionTurn>), typeof(Car.End?) }, null);
            if (plan == null || plan.ReturnType != typeof(Model.AI.Waypoints.PlacementPlan)) return "PosedWaypoint.Plan";
            if (typeof(Model.AI.Waypoints.PosedWaypoint).GetMethod("FromPlacement", BindingFlags.Public | BindingFlags.Static) == null) return "PosedWaypoint.FromPlacement";
            Type tp = typeof(TrackPlacement);
            if (tp.GetMethod("Walk", BindingFlags.Public | BindingFlags.Static) == null) return "TrackPlacement.Walk";
            if (typeof(AutoEngineerPlanner).GetMethod("TryPlanRoute", BindingFlags.Public | BindingFlags.Static) == null) return "AutoEngineerPlanner.TryPlanRoute";
            string small = Hooks.TooSmall(plan, "PosedWaypoint.Plan");
            if (small != null) return small;
            if (typeof(Track.Search.HeuristicCosts).GetField("CarBlockingRoute", BindingFlags.Public | BindingFlags.Instance)?.FieldType != typeof(int)) return "HeuristicCosts.CarBlockingRoute";
            Type pk = typeof(UI.Waypoints.AutoEngineerDestinationPicker);
            MethodInfo done = pk.GetMethod("OnLocationSelected", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(Location) }, null);
            if (done == null || done.ReturnType != typeof(void)) return "AutoEngineerDestinationPicker.OnLocationSelected";
            MethodInfo cancel = pk.GetMethod("OnCancelled", BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (cancel == null || cancel.ReturnType != typeof(void)) return "AutoEngineerDestinationPicker.OnCancelled";
            if (typeof(TrainController).GetMethod("FindCarsOverlappingBodyAt", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(Location), typeof(float), typeof(HashSet<Car>) }, null) == null) return "TrainController.FindCarsOverlappingBodyAt";
            if (typeof(Location).GetMethod("TryMatchSegment", BindingFlags.Public | BindingFlags.Static) == null) return "Location.TryMatchSegment";
            if (typeof(IGraphView).GetMethod("GetDistanceBetweenClose") == null || typeof(IGraphView).GetMethod("LocationByMoving", new[] { typeof(Location), typeof(float), typeof(bool), typeof(bool) }) == null) return "IGraphView.LocationByMoving";
            _plan = plan; _pickDone = done; _pickCancel = cancel; _poseOk = true;
            return null;
        }

        // The three patches on, or off: the setting and the master switch decide whether they act, and nothing of the game is touched either way after the first time they went on.
        // The group goes on the first time the reservation is wanted (never when the setting is saved off), once per game process; turning it off or unloading only switches it off
        // (nothing is ever taken off, the hooks stay and pass through). A throw part way leaves the group failed (PatchOnce.Failed) and its flag off for good.
        // Called at load and on every save of the settings.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Sync(Harmony harmony, bool want)
        {
            bool inReserve = PatchOnce.IsIn(KeyReserve);
            if (want && !inReserve)
            {
                if (!_resolved) return;   // load said once that it isn't available
                string why;
                if (!PatchOnce.Begin(KeyReserve, out why, harmony.Id)) { if (why != null) Held(KeyReserve, why, "the Auto Engineer throws switches as the game does"); return; }
                try
                {
                    harmony.Patch(_trySet, prefix: new HarmonyMethod(typeof(AeReserve), nameof(TrySetPrefix)));
                    harmony.Patch(_setThrown, prefix: new HarmonyMethod(typeof(AeReserve), nameof(ThrownPrefix)));
                    harmony.Patch(_check, prefix: new HarmonyMethod(typeof(AeReserve), nameof(CheckPrefix)));
                }
                catch (Exception) { PatchOnce.Failed(KeyReserve, harmony.Id); throw; }   // what went on stays, inert: Live.ReserveLive is never set
                PatchOnce.Done(KeyReserve, harmony.Id);
                inReserve = true;
            }
            if (want && inReserve && !Live.ReserveLive)
            {
                Book.Event = LogEvent;
                Book.Notice = PostWaiting;
                Live.SetReserveLive(true);
            }
            else if (!want && Live.ReserveLive)
            {
                Live.SetReserveLive(false);
                Book.Clear("setting");
            }
            SyncLines(harmony, want && inReserve && Live.Lines);
            SyncSearch(harmony, want && inReserve && (Live.Wait || Live.Replan));
        }

        // A group that can't go on now (a half set from a failed try, or hooks this process's latch doesn't know of): one line per group, then it stays off until the game restarts.
        private static void Held(string key, string why, string effect)
        {
            if (_held.Add(key)) Warn?.Invoke("couldn't turn on " + (key == KeyReserve ? "switch reservation" : key == KeyLines ? "Auto Engineer lines switches" : key == KeyPose ? "the waypoint lining of the train's body" : "the wait for a passing train") + " (" + why + "); " + effect + ".");
        }

        // The sixth patch set, failing alone: Searcher.EnemyCarAt (postfix), CheckForCars (prefix and postfix) and Search (postfix), Passing.cs. On while the wait
        // or the re-plan is on: the wait prices a passing train, the re-plan reads what a plan went round (with the wait off the patches only note, and every price is the game's).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SyncSearch(Harmony harmony, bool want)
        {
            bool inSearch = PatchOnce.IsIn(KeySearch);
            if (want && !inSearch)
            {
                if (!_searchOk) return;   // load said once that it isn't available
                string why;
                if (!PatchOnce.Begin(KeySearch, out why, harmony.Id)) { if (why != null) Held(KeySearch, why, "the game prices every car on the route the same"); return; }
                try
                {
                    harmony.Patch(_enemy, postfix: new HarmonyMethod(typeof(Passing), nameof(Passing.EnemyPost)));
                    harmony.Patch(_checkCars, prefix: new HarmonyMethod(typeof(Passing), nameof(Passing.CheckPre)), postfix: new HarmonyMethod(typeof(Passing), nameof(Passing.CheckPost)));
                    harmony.Patch(_search, postfix: new HarmonyMethod(typeof(Passing), nameof(Passing.SearchPost)));
                }
                catch (Exception e)
                {
                    PatchOnce.Failed(KeySearch, harmony.Id);   // nothing is taken off: Live.SearchLive is never set, so what went on does nothing
                    Warn?.Invoke("Auto Engineer waits for a passing train, and the re-plan when a switch is let go, couldn't be turned on (" + e.GetType().Name + "); the game prices every car on the route the same.");
                    return;
                }
                PatchOnce.Done(KeySearch, harmony.Id);
                inSearch = true;
            }
            if (want && inSearch && !Live.SearchLive) Live.SetSearchLive(true);
            else if (!want && Live.SearchLive) { Live.SetSearchLive(false); Passing.Clear(); }
        }

        // The fourth patch, on while the reservation is on and its own setting is on. Not all-or-nothing with the other three: a failure here fails only this one.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SyncLines(Harmony harmony, bool want)
        {
            bool inLines = PatchOnce.IsIn(KeyLines);
            if (want && !inLines)
            {
                if (!_linesOk) return;   // load said once that it isn't available
                string why;
                if (!PatchOnce.Begin(KeyLines, out why, harmony.Id)) { if (why != null) Held(KeyLines, why, "the game plans routes as it does without the mod"); return; }
                try { harmony.Patch(_costs, postfix: new HarmonyMethod(typeof(AeReserve), nameof(CostsPostfix))); }
                catch (Exception e)
                {
                    PatchOnce.Failed(KeyLines, harmony.Id);
                    Warn?.Invoke("Auto Engineer lines switches couldn't be turned on (" + e.GetType().Name + "); the game plans routes as it does without the mod.");
                    return;
                }
                PatchOnce.Done(KeyLines, harmony.Id);
                inLines = true;
            }
            if (want && inLines && !Live.LinesLive) Live.SetLinesLive(true);
            else if (!want && Live.LinesLive) Live.SetLinesLive(false);
            SyncPose(harmony, want && inLines);
        }

        // The fifth patch, with the lining and failing alone: a postfix on PosedWaypoint.Plan (PoseLining.cs), and the picker's commit and cancel.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SyncPose(Harmony harmony, bool want)
        {
            bool inPose = PatchOnce.IsIn(KeyPose);
            if (want && !inPose)
            {
                if (!_poseOk) return;   // load said once that it isn't available
                string why;
                if (!PatchOnce.Begin(KeyPose, out why, harmony.Id)) { if (why != null) Held(KeyPose, why, "the game lays it as it does without the mod"); return; }
                try
                {
                    harmony.Patch(_plan, postfix: new HarmonyMethod(typeof(PoseLining), nameof(PoseLining.PlanPostfix)));
                    harmony.Patch(_pickDone, postfix: new HarmonyMethod(typeof(PoseLining), nameof(PoseLining.PickEndPostfix)));
                    harmony.Patch(_pickCancel, postfix: new HarmonyMethod(typeof(PoseLining), nameof(PoseLining.PickEndPostfix)));
                }
                catch (Exception e)
                {
                    PatchOnce.Failed(KeyPose, harmony.Id);   // Live.PoseLive is never set: what went on does nothing
                    Warn?.Invoke("Auto Engineer lines switches can't lay the train's body either way at a waypoint (" + e.GetType().Name + "); the game lays it as it does without the mod.");
                    return;
                }
                PatchOnce.Done(KeyPose, harmony.Id);
                inPose = true;
            }
            if (want && inPose && !Live.PoseLive) Live.SetPoseLive(true);
            else if (!want && Live.PoseLive) { Live.SetPoseLive(false); PoseLining.ForgetPicks(); }
        }

        // ---- the three prefixes (parameter positions, not names: the originals are private) ----

        // Route loop and fouling flip: a switch held by another train answers Occupied (the game's own word for "can't now").
        internal static bool TrySetPrefix(AutoEngineerPlanner __instance, TrackNode __0, bool __1, ref object __result)
        {
            if (!Live.ReserveOn) return true;
            try
            {
                if (__0.IsCTCSwitch) return true;   // the interlocking owns it
                string who = Who(__instance);
                if (who == null || Book.Request(W, __0.id, who, __1, Now(), true, out _)) { Ok(); return true; }
                __result = _occupied;
                Ok();
                return false;
            }
            catch (Exception e) { Failed(e.GetType().Name); return true; }
        }

        // The last step of every throw, and the restore of a switch the train has passed: refused while another train holds it. A restore
        // never takes a hold of its own.
        internal static bool ThrownPrefix(AutoEngineerPlanner __instance, TrackNode __0, bool __1)
        {
            if (!Live.ReserveOn) return true;
            try
            {
                string who = Who(__instance);
                bool ok = who == null || Book.Request(W, __0.id, who, __1, Now(), false, out _);
                Ok();
                return ok;
            }
            catch (Exception e) { Failed(e.GetType().Name); return true; }
        }

        // The look-ahead meets a switch set against its way: when another train holds it, it can't be thrown, and the train stops short.
        internal static bool CheckPrefix(TrackNode __0, ICollection<Car> __2, out StopAnnounce __3, ref bool __result)
        {
            if (!Live.ReserveOn) { __3 = StopAnnounce.SwitchAgainst; return true; }   // the out parameter is given before any return
            __3 = StopAnnounce.SwitchAgainst;
            try
            {
                string holder = Book.HolderOf(__0.id);
                if (holder == null) return true;
                string waiter = null;
                List<Car> cars = __2 as List<Car>;
                if (cars != null)
                {
                    for (int i = 0; i < cars.Count; i++)
                    {
                        Car c = cars[i];
                        if (c.id == holder) { waiter = holder; break; }
                        if (waiter == null && c is BaseLocomotive && IsWaypointMove((BaseLocomotive)c)) waiter = c.id;   // the train's own Auto Engineer locomotive, not whatever is at the head
                    }
                }
                if (waiter == null || waiter == holder) return true;
                if (!Book.Blocked(W, __0.id, waiter, Now(), out _)) return true;
                __result = false; __3 = StopAnnounce.SwitchAgainst;
                Ok();
                return false;
            }
            catch (Exception e) { Failed(e.GetType().Name); return true; }
        }

        // The route search's price list: the charge for a switch that has to be thrown is dropped, so a plan no longer prefers whatever is already lined. A plain
        // copy of the struct comes back (the getter makes a new one each call), so only this call's copy changes. Host only: the planner exists only there.
        internal static void CostsPostfix(ref HeuristicCosts __result)
        {
            if (!Live.LinesOn) return;
            try
            {
                if (!Machine.IsHost()) return;
                __result.ThrowSwitch = Logic.ThrowCost(__result.ThrowSwitch, true);
                if (_costFailures != 0) _costFailures = 0;
            }
            catch (Exception e) { Failed(e.GetType().Name, ref _costFailures); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Who(AutoEngineerPlanner planner)
        {
            BaseLocomotive loco = _loco.GetValue(planner) as BaseLocomotive;
            return (object)loco == null ? null : loco.id;
        }

        private static double Now() => Machine.NowSeconds();

        private static void Ok() { if (_failures != 0) _failures = 0; }

        // A failure runs the game's own method (the prefix returns true). Five in a row stand the reservation down until the next world load.
        private static void Failed(string why) { Failed(why, ref _failures); }

        // The price list counts its own failures: a good price list does not clear the prefixes' count, and a good prefix does not clear the price list's.
        private static void Failed(string why, ref int count)
        {
            if (!_logged) { _logged = true; Warn?.Invoke("a switch reservation failed (" + why + "); the game's own behavior ran"); }
            if (++count != StandDownAfter) return;
            Live.StandDownReserve();
            Book.Clear("down");
            Warn?.Invoke("switch reservation stood down after " + StandDownAfter + " failures; loading a save tries again");
        }

        // ---- the poll ----

        // WHY A POLL: the throws are caught where they happen (the prefixes), but the game says nothing when a route is set or
        // cleared, when Auto Engineer is turned off, when a train comes within reach of a switch already set right, or when its last car
        // leaves a switch; those holds are made and ended here, once a second, over the few trains on a waypoint move. The reservation walks the car list
        // itself (Candidates); the passing set, the re-plan and the plan line share one more walk (CollectMoves), made only while one of them wants it, and
        // keep their sets from poll to poll (cleared, not made again). Nothing runs while the setting is off.
        // Once a pass (about a second), when the reservation is on. A failure counts toward the stand-down; the poll goes on.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Pass(double now)
        {
            if (!Live.ReserveOn) return;
            try
            {
                Book.YieldSeconds = Live.YieldSeconds; Book.Tick(W, now);
                bool search = Live.WaitOn || Live.ReplanOn;   // the fouled-switch count reads the passing set only while the wait is on
                if (search || DebugLog.On) CollectMoves();
                else if (Moves.Count > 0) Moves.Clear();   // nobody reads them: no locomotive is kept from a poll that did not look
                if (search) Passing.Refresh();
                Replan.Run(now);
                if (DebugLog.On) LogPlans();
                Ok();
            }
            catch (Exception e) { Failed(e.GetType().Name); }
        }

        // ---- the trains on a waypoint move, one walk a poll ----

        internal struct Move { internal BaseLocomotive Loco; internal AutoEngineerPlanner Planner; internal List<RouteSearch.Step> Route; internal int Start; }
        internal static readonly List<Move> Moves = new List<Move>();

        // Every locomotive on a waypoint move whose planner's route can be read, with that route (a route that can't be read is no move here: nothing is decided on a guess).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void CollectMoves()
        {
            Moves.Clear();
            TrainController tc = TrainController.Shared;
            List<Car> cars = (object)tc == null ? null : tc.Cars as List<Car>;
            if (cars == null) return;
            for (int i = 0; i < cars.Count; i++)
            {
                BaseLocomotive l = cars[i] as BaseLocomotive;
                if ((object)l == null) continue;
                if (!IsWaypointMove(l)) continue;   // only a waypoint move is collected
                AutoEngineerPlanner p = l.AutoEngineerPlanner;
                List<RouteSearch.Step> route; int start;
                if ((object)p == null || !AeClaims.RouteOf(p, out route, out start)) continue;
                Moves.Add(new Move { Loco = l, Planner = p, Route = route, Start = start });
            }
        }

        // ---- the plan line (debug log) ----

        private static readonly Dictionary<string, object> _planned = new Dictionary<string, object>();   // locomotive id -> the route list last logged for it
        private static readonly HashSet<string> _seen = new HashSet<string>();
        private static readonly List<string> _gone = new List<string>();
        private static readonly List<string> _tokens = new List<string>();
        internal const int PlanPerLine = 12;

        // One line per new plan: the poll sees a route list it has not seen for a train in a waypoint move (the planner makes a new list for every plan) and says where the train
        // is going and, for each switch on the route from the planner's start step, the position the route loop wants (the planner's own TryGetDesiredSwitchSetting) against the
        // position it has when the poll looks, up to a second after the plan: the planner may have thrown a near switch in between. A plan replaced within a second is not seen.
        // The setting for lining switches changes the plan and nothing here, so a log with it on and one with it off can be told apart by the lines alone.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LogPlans()
        {
            _seen.Clear();
            for (int i = 0; i < Moves.Count; i++)
            {
                BaseLocomotive l = Moves[i].Loco;
                List<RouteSearch.Step> route = Moves[i].Route;
                _seen.Add(l.id);
                object old;
                if (_planned.TryGetValue(l.id, out old) && ReferenceEquals(old, route)) continue;
                _planned[l.id] = route;
                if (DebugLog.On) PlanEvent(l, Moves[i].Planner, route, Moves[i].Start);
            }
            _gone.Clear();
            foreach (string id in _planned.Keys) if (!_seen.Contains(id)) _gone.Add(id);
            for (int i = 0; i < _gone.Count; i++) _planned.Remove(_gone[i]);
        }

        private static void PlanEvent(BaseLocomotive l, AutoEngineerPlanner p, List<RouteSearch.Step> route, int start)
        {
            string to = "?";
            try
            {
                Orders? o = Orders.FromPropertyValue(l.KeyValueObject["aiOrders"]);
                if (o != null && o.Value.Waypoint.HasValue) to = o.Value.Waypoint.Value.WantsCouple ? "couple " + o.Value.Waypoint.Value.CoupleToCarId : o.Value.Waypoint.Value.LocationString;
            }
            catch (Exception) { }
            _tokens.Clear();
            int mis = PlanTokens(p, route, start, _tokens);
            int total = _tokens.Count;
            int part = 1;
            for (int at = 0; at < total || part == 1; at += PlanPerLine, part++)
            {
                int n = Math.Min(PlanPerLine, total - at);
                string joined = n > 0 ? string.Join(" ", _tokens.GetRange(at, n).ToArray()) : "";
                if (part == 1) DebugLog.Event(Main.Id, "plan", "train", l.id, "to", to, "switches", total, "mismatch", mis, "part", part, "list", joined, "throw", ThrowPrice(), "meters", Passing.Meters(route));
                else DebugLog.Event(Main.Id, "plan", "train", l.id, "part", part, "list", joined);
                if (total == 0) break;
            }
        }

        // What the route search charges for a switch that has to be thrown, as the planner reads it now (the game's 10, or 0 while the Auto Engineer lines switches): the plan line says it,
        // so one line shows the lining at work (throw=0 with switches to throw on the route).
        private static object ThrowPrice() { try { return HeuristicCosts.AutoEngineer.ThrowSwitch; } catch (Exception) { return "?"; } }

        // The route's switches from the planner's start step on, as Logic.PlanToken words them: "<id>:<need><now>", need and now N (normal), R (reversed) or ? (not known), c after a CTC
        // switch, * when the two differ. Returns how many differ. Never throws: a switch the planner can't answer for is "?".
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static int PlanTokens(AutoEngineerPlanner p, List<RouteSearch.Step> route, int start, List<string> into)
        {
            int mis = 0;
            Graph graph = Graph.Shared;
            for (int i = (start < 0 ? 0 : start) + 1; i < route.Count; i++)
            {
                TrackNode node = route[i].Node;
                if (node == null || graph == null || !graph.IsSwitch(node)) continue;
                int need = Logic.None;
                if (_desired != null)
                {
                    try
                    {
                        object[] a = { i, null, false };
                        if ((bool)_desired.Invoke(p, a)) need = (bool)a[2] ? Logic.Reversed : Logic.Normal;
                    }
                    catch (Exception) { }
                }
                string t = Logic.PlanToken(node.id, need, node.isThrown ? Logic.Reversed : Logic.Normal, node.IsCTCSwitch);
                if (need != Logic.None && (need == Logic.Reversed) != node.isThrown) mis++;
                into.Add(t);
            }
            return mis;
        }

        // What the player sees at a held switch: a notice on the waiting locomotive, with the holder's name; null clears it. The game's own
        // "Stopped for Fouled Switch" says another train is ON the switch, which is not the case. Host only, like the planners.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PostWaiting(string waiter, string holder)
        {
            try
            {
                BaseLocomotive w = World.Find(waiter);
                if ((object)w == null) return;
                string text = null;
                if (holder != null)
                {
                    BaseLocomotive h = World.Find(holder);
                    string name = (object)h == null ? holder : h.DisplayName;
                    text = Book.YieldsTo(waiter) ? "Waiting: " + name + " has the single track" : "Waiting for switch held by " + name;
                }
                w.PostNotice(WaitKey, text);
            }
            catch (Exception) { }
        }

        private static void LogEvent(string name, string sw, string who, string detail)
        {
            if (name == "release") Replan.Note(sw, detail);   // queued, acted on in the poll (not tied to the debug log)
            if (DebugLog.On) DebugLog.Event(Main.Id, name, "switch", sw, "train", who, "detail", detail, "meters", MetersTo(who, sw));
        }

        // For a reservation line: the meters along the train's route from the train to the switch, the number the reach (300), the far release (450) and the turns are judged by;
        // "-" when its route has no such switch ahead (a hold that ended because the train is past it) or the train is gone.
        private static object MetersTo(string train, string sw)
        {
            try { float m = W.RouteDistance(train, sw); return m < 0f ? (object)"-" : (int)Math.Round(m); }
            catch (Exception) { return "-"; }
        }

        // PoseLining's own failure count: a failure leaves the game's own plan; five in a row stand the reservation down like the price list's.
        internal static void PoseFailed(string why, ref int count) { Failed(why, ref count); }

        // The debug log's pose line: a waypoint's body was laid the other way, with the two route lengths in whole meters.
        internal static void PoseEvent(string train, Location mark, Model.AI.Waypoints.PlacementPlan was, Model.AI.Waypoints.PlacementPlan now, int tried, int wasCars, int nowCars)
        {
            if (DebugLog.On) DebugLog.Event(Main.Id, "pose", "train", train, "mark", Graph.LocationToString(mark), "was", was.IsPlanned ? (object)(int)Math.Round(was.RouteDistance) : "none", "now", (int)Math.Round(now.RouteDistance), "tried", tried, "cars", wasCars + ">" + nowCars);
        }

        // The debug log's fouled line: the pick counted a standing car on a switch the route has to throw (PoseLining.Fouled): the switch, the car on it, how it stands and how the
        // route wants it, and the cars this plan has counted so far with this one.
        internal static void FouledEvent(string sw, string car, bool stands, bool wanted, int counted)
        {
            if (DebugLog.On) DebugLog.Event(Main.Id, "fouled", "switch", sw, "car", car, "stands", stands ? "reversed" : "normal", "wanted", wanted ? "reversed" : "normal", "cars", counted);
        }

        // ---- the world the rules ask about ----

        internal sealed class World : IReserveWorld
        {
            internal static BaseLocomotive Find(string id) => Loco(id);

            private static BaseLocomotive Loco(string id)
            {
                TrainController tc = TrainController.Shared;
                Car car;
                if ((object)tc == null || !tc.TryGetCarForId(id, out car)) return null;
                BaseLocomotive loco = car as BaseLocomotive;
                return (object)loco == null ? null : loco;
            }

            public bool Exists(string train) => Loco(train) != null;

            // the route loop's own condition: Waypoint mode with a waypoint
            public bool Active(string train) => IsWaypointMove(Loco(train));

            public bool Stopped(string train)
            {
                BaseLocomotive l = Loco(train);
                return l != null && l.IsStopped(1f);
            }

            public bool Uses(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                TrackNode node = Graph.Shared.GetNode(sw);
                if (l == null || node == null) return false;
                AutoEngineerPlanner p = l.AutoEngineerPlanner;
                return (object)p != null && AeClaims.PlannerHolds(p, node);
            }

            // the train has gone by the switch: it is only the planner's start step (AeClaims.OnlyAtStart)
            public bool Behind(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                TrackNode node = Graph.Shared.GetNode(sw);
                if (l == null || node == null) return false;
                AutoEngineerPlanner p = l.AutoEngineerPlanner;
                return (object)p != null && AeClaims.Precise && AeClaims.OnlyAtStart(p, node);
            }

            // CanSetSwitch against the other position is false while a car stands on the points; the car it names is this train's when it is
            // in the train's own set
            public bool OnSwitch(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                TrackNode node = Graph.Shared.GetNode(sw);
                TrainController tc = TrainController.Shared;
                if (l == null || node == null || (object)tc == null) return false;
                Car car;
                if (tc.CanSetSwitch(node, !node.isThrown, out car) || (object)car == null) return false;
                return car.set != null && car.set == l.set;
            }

            // Short of the fouling point: the train's nearer end is farther from the switch, in a straight line, than the switch's fouling distance (where the
            // two legs are 4.27 m apart, at most 61 m) and 10 m more, the planner's own test for a fouling switch. A switch's
            // fouling distance does not change in play, so it is asked of the game once.
            public bool FoulingClear(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                Graph graph = Graph.Shared;
                TrackNode node = graph == null ? null : graph.GetNode(sw);
                if (l == null || node == null) return false;
                float fouling;
                if (!_fouling.TryGetValue(sw, out fouling)) { fouling = graph.Current.CalculateFoulingDistance(node); _fouling[sw] = fouling; }
                return EndDistance(l, node.Position) > fouling + 10f;
            }

            private static readonly Dictionary<string, float> _fouling = new Dictionary<string, float>();
            internal static void Forget() { _fouling.Clear(); }

            public bool IsThrown(string sw)
            {
                TrackNode node = Graph.Shared.GetNode(sw);
                return node != null && node.isThrown;
            }

            public float Distance(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                TrackNode node = Graph.Shared.GetNode(sw);
                return l == null || node == null ? float.MaxValue : EndDistance(l, node.Position);
            }

            // the switches of each waypoint-move train's route ahead, nearest first, with the metres along the route to each (until Reach is passed)
            public void Candidates(List<ReserveCandidate> into)
            {
                TrainController tc = TrainController.Shared;
                Graph graph = Graph.Shared;
                if ((object)tc == null || graph == null || tc.Cars == null) return;
                List<Car> cars = tc.Cars as List<Car>;
                if (cars == null) return;
                for (int i = 0; i < cars.Count; i++)
                {
                    BaseLocomotive l = cars[i] as BaseLocomotive;
                    if ((object)l == null || !IsWaypointMove(l)) continue;
                    bool facing;
                    Walk(l, graph, null, into, out facing);
                }
            }

            // Does the train's route enter the switch through its stem (a facing move)? False for a leg, and when its route has no such step ahead.
            public bool Facing(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                Graph graph = Graph.Shared;
                bool facing = false;
                if (l != null && graph != null) Walk(l, graph, sw, null, out facing);
                return facing;
            }

            // Metres along the route from the train to the switch; negative when the route has no such switch ahead of the train.
            public float RouteDistance(string train, string sw)
            {
                BaseLocomotive l = Loco(train);
                Graph graph = Graph.Shared;
                bool facing;
                return l == null || graph == null ? -1f : Walk(l, graph, sw, null, out facing);
            }

            // The planner's route steps AHEAD of the train, as its own loop reads them (from _startStepIndex + 1, the
            // step the leading end has passed is the start): the length of the polyline of their nodes added up from the end of the train nearer the
            // first of them (the leading end) to each. With only == null, every switch within Reach goes into the list (never a CTC switch); with only set, the
            // distance to that switch (a CTC one too) is the answer.
            // facing (only set): whether the route's step into that switch arrives on the switch's stem segment. The game's own test for a move into a
            // switch through its stem is the same (Searcher.FlagsForNode: DecodeSwitchAt's `enter` against the segment of the step that reaches the node);
            // a node step's Location.segment is the segment it was reached on (Searcher.AddNodeFromSegment: Location(segment, length, ...)).
            private static float Walk(BaseLocomotive l, Graph graph, string only, List<ReserveCandidate> into, out bool facing)
            {
                facing = false;
                AutoEngineerPlanner p = l.AutoEngineerPlanner;
                if ((object)p == null) return -1f;
                List<RouteSearch.Step> route; int start;
                if (!AeClaims.RouteOf(p, out route, out start)) return -1f;
                Vector3 a, b;
                Ends(l, out a, out b);
                Vector3 prev = a;
                float acc = 0f;
                bool first = true;
                int order = 0;
                for (int s = (start < 0 ? 0 : start) + 1; s < route.Count; s++)
                {
                    TrackNode node = route[s].Node;
                    if (node == null) continue;
                    Vector3 pos = node.Position;
                    if (first) { acc = Mathf.Min(Vector3.Distance(a, pos), Vector3.Distance(b, pos)); first = false; }
                    else acc += Vector3.Distance(prev, pos);
                    prev = pos;
                    if (!graph.IsSwitch(node)) continue;
                    if (only != null && node.id != only) continue;
                    if (only == null && node.IsCTCSwitch) continue;
                    if (only == null && acc > Reservations.Reach) break;
                    bool f = EntersByStem(graph, node, route[s].Location.segment);
                    if (only != null) { facing = f; return acc; }
                    into.Add(new ReserveCandidate(node.id, l.id, acc, order++, f));
                }
                return -1f;
            }

            // the switch's stem segment (DecodeSwitchAt's `enter`) is the segment the step arrived on; reference compare, a Unity object's == is a native call
            private static bool EntersByStem(Graph graph, TrackNode node, TrackSegment arrived)
            {
                TrackSegment enter, a, b;
                return graph.DecodeSwitchAt(node, out enter, out a, out b) && (object)arrived != null && (object)enter == (object)arrived;
            }

            // the route list itself: a replan makes a new list
            public object Route(string train)
            {
                BaseLocomotive l = Loco(train);
                AutoEngineerPlanner p = l == null ? null : l.AutoEngineerPlanner;
                List<RouteSearch.Step> route; int start;
                return (object)p != null && AeClaims.RouteOf(p, out route, out start) ? route : null;
            }

            private static float EndDistance(BaseLocomotive l, Vector3 pos)
            {
                Vector3 a, b;
                Ends(l, out a, out b);
                return Mathf.Min(Vector3.Distance(a, pos), Vector3.Distance(b, pos));
            }

            // the two ends of the train: the first and last car of its set (the loco alone when it has none); a car's centre, so up to half a car off
            private static void Ends(BaseLocomotive l, out Vector3 a, out Vector3 b)
            {
                a = b = l.GetCenterPosition();
                IReadOnlyList<Car> cars = l.set == null ? null : l.set.Cars;
                if (cars == null || cars.Count == 0) return;
                a = cars[0].GetCenterPosition();
                b = cars[cars.Count - 1].GetCenterPosition();
            }
        }

        // Waypoint mode with a waypoint set: the condition under which the route loop runs. Unreadable orders count as no (a hold is never made on a guess).
        internal static bool IsWaypointMove(BaseLocomotive loco)
        {
            if ((object)loco == null) return false;
            try
            {
                Orders? o = Orders.FromPropertyValue(loco.KeyValueObject["aiOrders"]);
                return o != null && o.Value.Mode == AutoEngineerMode.Waypoint && o.Value.Waypoint.HasValue;
            }
            catch (Exception) { return false; }
        }
    }
}
