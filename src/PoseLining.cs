using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Model;
using Model.AI;
using Model.AI.Waypoints;
using Track;
using Track.Search;

namespace SwitchMachine
{
    // Auto Engineer lines switches, the waypoint's body. A move to a waypoint the game poses (the waypoint tool, and the Conductor's stops, which both end in
    // PosedWaypoint.Order -> Plan) lays the train's body from the mark through the junctions under it, and the search must end with the body there. Plan lays it by how each
    // switch stands NOW (TrackPlacement.TryResolveByLining, `node.isThrown ? b : a`) and stores that in the order (RequiredTurns); the planner and the arrival check
    // (CheckArrivalPlacement) hold the train to it. So a switch standing the wrong way for the short route forces a long one (the Whittier run-around).
    //
    // The fix is a postfix on PosedWaypoint.Plan, the one place the standing lining becomes the order's turns. It tries the other linings of the junctions the body is entered
    // from the stem on (the only real choices), plans each with the game's own TryPlanRoute, and, when one is shorter and every switch it needs thrown can be thrown, returns
    // that plan with followsRoute true (the game's own flag for "the body lies the way the route does": the picker then commits those turns, and the arrival check agrees).
    // The mark, the arriving end and the body side are the player's and are not touched. Off (setting, host) is the game's own Plan. Unchanged: an order given pinned turns
    // (Order skips Plan), a body with no stem junction under it, a plan that already follows the route.
    //
    // Cars. The game treats a standing car as a soft cost in its car-aware search (HeuristicCosts.CarBlockingRoute, 5000 a car,
    // Searcher.CheckForCars) but TryPlanRoute hands back the length of its car-blind first search, so a lining whose route or body runs through a parked train looked shortest and
    // the Auto Engineer was sent through it. Each plan is now also scored by the distinct cars of other trains on its route and on the body it lays at the mark, counted by the
    // search's own sampling (CountCars); Logic.PickPose compares the length of the route each plan returned (RouteLength: the standing plan and every candidate measured the same way, so a route that runs around a car is not scored by the shorter car-blind length) + CarBlockingRoute * cars and never takes a lining with more cars than the game's own plan. The last answer for a train
    // and mark is remembered (one entry per train, cleared when the picker commits or cancels, on a world load and on unload, and forgotten Logic.PickMemorySeconds after it was last
    // asked: a Conductor stop never goes through the picker) so a cursor that stands still, or a switch thrown under the preview, does not make the pick flip between
    // near-equal linings (Logic.PickPose, `prev`).
    //
    // Checked at load: PosedWaypoint.Plan(BaseLocomotive, IGraphView, Location, string, WaypointEnd, BodyToward, IReadOnlyList<JunctionTurn>, Car.End?) returning the public struct PlacementPlan
    // (public ctor of seven, public readonly fields Waypoint, Placement, RouteDistance, IsPlanned, FollowsRoute); public, static, big enough not to be inlined. Its callers (Order, the
    // destination picker's preview, the Conductor's refuel) all go through it. Also PosedWaypoint.FromPlacement, TrackPlacement.Walk (public, static, the turns in and out),
    // GraphRouteWalkExtensions.WalkRoute with RouteWalkOptions.ResolveTurn (the game's own stem-entry rule, RouteWalker.CrossNodeByForkPolicy), AutoEngineerPlanner.TryPlanRoute
    // (public static, the parameter list with `out RouteSearch.Step arrival` and the three optional ones), AutoEngineerPlanner.CalculateTotalLength, AutoEngineerPersistence(KeyValueObject).Orders.Forward.
    internal static class PoseLining
    {
        internal sealed class Choice
        {
            internal IReadOnlyList<JunctionTurn> Turns;     // the whole crossed list, as the order stores it
            internal PlacementResult Placement;
            internal float Distance;                         // the route length the evaluation gave
            internal int Cars;                               // the cars of other trains its route and body cross (0 when they were not counted)
        }

        private static int _failures;
        internal static int Failures => _failures;   // the gate reads it: a guard that returned early leaves it at 0, a wrapper that tried and failed makes it 1
        internal static void ResetWorld() { _failures = 0; _picks.Clear(); }

        // The pure core, shared by the postfix and the route gate: the candidate linings of the body laid from `start` for `length`, the game's own walk for each, `evaluate` for the
        // plan of each, `carsOf` for the cars on the plans worth counting, and Logic.PickPose. Null for "keep the standing lining" (also when there is nothing to choose, or too much: more
        // than Logic.PoseMaxCandidates linings).
        // `evaluate` answers the route length of the plan for a candidate, NaN when it cannot be planned. `carsOf` answers the cars that plan crosses (called only for a plan that could win,
        // and not at all when carCost is 0, the game's own price list without a car cost). `baseTurns` is the turn list of the plan the game made (null or empty: none), `baseCars` its cars;
        // candidates equal to it are not tried. `previous` is the turn list this train's last answer for this mark ended on (null: none). `tried` counts the evaluations made.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static Choice Choose(IGraphView view, Location start, float length, IReadOnlyList<JunctionTurn> baseTurns, bool baseOk, float baseDistance, int baseCars, int carCost,
            Func<IReadOnlyList<JunctionTurn>, PlacementResult, float> evaluate, Func<IReadOnlyList<JunctionTurn>, int> carsOf, Func<TrackNode, bool, bool> canThrow,
            IReadOnlyList<JunctionTurn> previous, out int tried)
        {
            tried = 0;
            var leaves = new List<List<Decision>>();
            if (!Explore(view, start, length, new List<int>(), leaves) || leaves.Count < 2) return null;   // too many, or no stem junction under the body: nothing to choose
            var kept = new List<Choice>();
            var okList = new List<bool>(); var dist = new List<float>(); var feas = new List<bool>();
            foreach (List<Decision> leaf in leaves)
            {
                var decided = leaf.Select(d => d.Turn).ToList();
                var full = new List<JunctionTurn>();
                PlacementResult pr = TrackPlacement.Walk(view, start, length, decided, null, full);
                if (!pr.IsComplete) continue;
                if (SameTurns(full, baseTurns)) continue;
                bool feasible = true;
                foreach (Decision d in leaf)
                {
                    if (!d.IsSwitch || d.WantThrown == d.Node.isThrown) continue;   // already standing that way: nothing to throw
                    if (!canThrow(d.Node, d.WantThrown)) { feasible = false; break; }
                }
                float ev = float.NaN;
                if (feasible) { tried++; ev = evaluate(full, pr); }
                kept.Add(new Choice { Turns = full, Placement = pr, Distance = ev });
                okList.Add(feasible && !float.IsNaN(ev)); dist.Add(ev); feas.Add(feasible);
            }
            int n = kept.Count, prevIdx = -1;
            for (int i = 0; i < n; i++) if (previous != null && SameTurns(kept[i].Turns, previous)) prevIdx = i;
            var okA = okList.ToArray(); var distA = dist.ToArray(); var cars = new int[n];
            float baseCost = baseDistance + (float)carCost * baseCars;
            if (carCost > 0)
                for (int i = 0; i < n; i++)
                {
                    if (!okA[i]) continue;
                    if (baseOk && i != prevIdx && !(distA[i] < baseCost)) { okA[i] = false; continue; }   // costs more than the standing plan with its cars whatever it crosses: not counted
                    cars[i] = carsOf(kept[i].Turns);
                }
            int pick = Logic.PickPose(baseOk, baseDistance, baseCars, carCost, okA, distA, cars, feas.ToArray(), prevIdx);
            if (pick < 0) return null;
            kept[pick].Cars = cars[pick];
            return kept[pick];
        }

        private struct Decision
        {
            internal TrackNode Node; internal JunctionTurn Turn; internal bool IsSwitch, WantThrown;
        }

        // Every way the body can lie, from the game's own walk: a stem entry is a choice (RouteWalker calls ResolveTurn only when a node has two ways on), an entry from a leg is not.
        // Depth first over the choices; false when there are more than Logic.PoseMaxCandidates of them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Explore(IGraphView view, Location start, float length, List<int> prefix, List<List<Decision>> leaves)
        {
            var decisions = new List<Decision>();
            var counts = new List<int>();
            int k = 0;
            var options = default(RouteWalkOptions);
            options.ResolveTurn = (TrackNode node, TrackSegment from, IReadOnlyList<TrackSegment> continuations, out TrackSegment chosen) =>
            {
                int pick = k < prefix.Count ? prefix[k] : 0;
                k++;
                counts.Add(continuations.Count);
                chosen = continuations[pick];
                TrackSegment enter, a, b;
                bool sw = view.DecodeSwitchAt(node, out enter, out a, out b);
                decisions.Add(new Decision { Node = node, Turn = new JunctionTurn(node.id, from.id, chosen.id), IsSwitch = sw && from == enter, WantThrown = sw && chosen == b });
                return true;
            };
            RouteWalker walker = view.WalkRoute(start, length, options);
            WalkSegment seg;
            while (walker.TryNext(out seg)) { }
            if (counts.Count <= prefix.Count)
            {
                leaves.Add(decisions);
                return leaves.Count <= Logic.PoseMaxCandidates;
            }
            int n = counts[prefix.Count];
            for (int c = 0; c < n; c++)
            {
                prefix.Add(c);
                bool ok = Explore(view, start, length, prefix, leaves);
                prefix.RemoveAt(prefix.Count - 1);
                if (!ok) return false;
            }
            return true;
        }

        private static bool SameTurns(IReadOnlyList<JunctionTurn> a, IReadOnlyList<JunctionTurn> b)
        {
            int na = a == null ? 0 : a.Count, nb = b == null ? 0 : b.Count;
            if (na != nb) return false;
            for (int i = 0; i < na; i++) if (!a[i].Equals(b[i])) return false;
            return true;
        }

        // ---- the postfix ----

        // Harmony matches the game's own parameter names: locomotive, graphView, mark, coupleToCarId, arrivingEnd, bodyToward, coupleToCarEnd (naturalTurns is not needed).
        internal static void PlanPostfix(BaseLocomotive locomotive, IGraphView graphView, Location mark, string coupleToCarId, WaypointEnd arrivingEnd, BodyToward bodyToward,
            Car.End? coupleToCarEnd, ref PlacementPlan __result)
        {
            if (!Live.PoseOn) return;
            try
            {
                if (!Machine.IsHost()) return;
                PlacementPlan better;
                if (Improve(locomotive, graphView, mark, coupleToCarId, arrivingEnd, bodyToward, coupleToCarEnd, __result, out better)) __result = better;
                if (_failures != 0) _failures = 0;
            }
            catch (Exception e) { AeReserve.PoseFailed(e.GetType().Name, ref _failures); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Improve(BaseLocomotive loco, IGraphView view, Location mark, string coupleToCarId, WaypointEnd arrivingEnd, BodyToward bodyToward,
            Car.End? coupleToCarEnd, PlacementPlan baseline, out PlacementPlan better)
        {
            better = baseline;
            if (!Logic.PoseApplies(bodyToward != BodyToward.Unspecified, baseline.FollowsRoute)) return false;   // no body side, or the game already laid the body along its own route
            if (Logic.AlreadyPositioned(baseline.IsPlanned, baseline.Message)) return false;   // the train already stands at the mark: the game's answer stands (the Conductor reads it too)
            List<Car> coupled = loco.EnumerateCoupled().ToList();
            float length = AutoEngineerPlanner.CalculateTotalLength(coupled);
            bool forward = new AutoEngineerPersistence(loco.KeyValueObject).Orders.Forward;
            Location start = WaypointPose.IntoBody(mark, bodyToward);
            IReadOnlyList<JunctionTurn> baseTurns = baseline.Waypoint.HasValue ? baseline.Waypoint.Value.RequiredTurns : null;
            var own = new HashSet<Car>(coupled);
            int carCost = HeuristicCosts.AutoEngineer.CarBlockingRoute;   // the price the game's own search puts on a car (5000); 0 there means it does not look
            int baseCars = carCost > 0 && baseline.IsPlanned ? CountCars(view, baseline.Route, baseTurns, start, length, own, coupleToCarId) : 0;
            float baseLength = RouteLength(baseline.Route, baseline.RouteDistance);   // measured like every candidate: along the route the plan returned
            IReadOnlyList<JunctionTurn> previous = Previous(loco.id, mark, bodyToward, arrivingEnd);
            int tried;
            var plans = new Dictionary<IReadOnlyList<JunctionTurn>, PlacementPlan>();
            Choice pick = Choose(view, start, length, baseTurns, baseline.IsPlanned, baseLength, baseCars, carCost,
                (turns, placement) =>
                {
                    OrderWaypoint w = PosedWaypoint.FromPlacement(mark, arrivingEnd, bodyToward, placement, turns, coupleToCarId, coupleToCarEnd);
                    Location? wl; List<RouteSearch.Step> route; string message; float distance; RouteSearch.Step arrival;
                    bool ok = AutoEngineerPlanner.TryPlanRoute(loco, coupled, length, forward, w, view, out wl, out route, out message, out distance, out arrival);
                    if (!ok) return float.NaN;
                    float along = RouteLength(route, distance);
                    plans[turns] = new PlacementPlan(true, w, placement, true, route, message, along);
                    return along;
                },
                turns => CountCars(view, plans[turns].Route, turns, start, length, own, coupleToCarId),
                (node, wantThrown) => CanThrow(loco, own, node, wantThrown), previous, out tried);
            Remember(loco.id, mark, bodyToward, arrivingEnd, pick != null ? pick.Turns : baseline.IsPlanned ? baseTurns : null);
            if (pick == null) return false;
            better = plans[pick.Turns];
            if (DebugLog.On) AeReserve.PoseEvent(loco.id, mark, new PlacementPlan(baseline.IsPlanned, baseline.Waypoint, baseline.Placement, baseline.FollowsRoute, baseline.Route, baseline.Message, baseLength), better, tried, baseCars, pick.Cars);
            return true;
        }

        // The length of the route a plan actually returned: the sum of its steps' lengths (Step.Distance is the length of one step, and the game's own route metrics add them the same
        // way). TryPlanRoute returns the route from its car-aware search but the length of its first, car-blind one, so a route that runs around a parked car looks as short as the
        // direct one; every plan is measured here instead, the standing plan and each candidate alike. A route that is missing or empty keeps the length the game gave.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static float RouteLength(List<RouteSearch.Step> route, float given)
        {
            if (route == null || route.Count == 0) return given;
            float sum = 0f;
            for (int i = 0; i < route.Count; i++) sum += route[i].Distance;
            return sum;
        }

        // ---- cars ----

        // The seam for the one question asked of the world: the cars overlapping the body at a point (the search's own, TrainController.FindCarsOverlappingBodyAt; it clears the set first).
        // The route gate swaps it for its table.
        internal static Action<Location, float, HashSet<Car>> Probe = ProbeGame;
        private static void ProbeGame(Location at, float radius, HashSet<Car> into)
        {
            TrainController tc = TrainController.Shared;
            if ((object)tc == null) { into.Clear(); return; }
            tc.FindCarsOverlappingBodyAt(at, radius, into);
        }

        private static readonly HashSet<Car> _probe = new HashSet<Car>();
        private static readonly HashSet<string> _hit = new HashSet<string>();
        private static readonly List<WalkSegment> _spans = new List<WalkSegment>();

        // The distinct cars, not this train's own and not the one it is to couple to, that a plan crosses: along its route (between each two steps, as the game's search samples it) and
        // along the body it lays at the mark (TrackPlacement.Walk's spans, the body's own geometry, however the switches stand now). Static buffers, nothing allocated per call.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static int CountCars(IGraphView view, List<RouteSearch.Step> route, IReadOnlyList<JunctionTurn> turns, Location bodyStart, float bodyLength, HashSet<Car> own, string coupleToCarId)
        {
            _hit.Clear();
            _counting = route;
            try { return CountBody(view, route, turns, bodyStart, bodyLength, own, coupleToCarId); }
            finally { _counting = null; }
        }

        private static List<RouteSearch.Step> _counting;   // the route being counted: a passing car is asked about against it (PassingCar)

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int CountBody(IGraphView view, List<RouteSearch.Step> route, IReadOnlyList<JunctionTurn> turns, Location bodyStart, float bodyLength, HashSet<Car> own, string coupleToCarId)
        {
            if (route != null)
                for (int i = 1; i < route.Count; i++) Sample(view, route[i - 1].Location, route[i].Location, own, coupleToCarId);
            _spans.Clear();
            TrackPlacement.Walk(view, bodyStart, bodyLength, turns, _spans, null);
            for (int i = 0; i < _spans.Count; i++) Sample(view, _spans[i].EntryLocation, _spans[i].ExitLocation, own, coupleToCarId);
            _spans.Clear();
            if (route != null && Live.FouledOn) Fouled(view, route, own, coupleToCarId);
            return _hit.Count;
        }

        // ---- switches fouled by standing cars (part 2) ----

        // The seam for the one question asked of the world: the car (not this train's) that keeps the planner from throwing this switch to this position, or null.
        // TrainController.CanSetSwitch (public, `:2244`) is the planner's own test (TrySetSwitch calls it); it answers true for a switch that already stands that way, so only a switch
        // that has to be thrown is ever refused. The route gate swaps it for its table.
        internal static Func<TrackNode, bool, Car> Foul = FoulGame;
        private static Car FoulGame(TrackNode node, bool wantThrown)
        {
            TrainController tc = TrainController.Shared;
            if ((object)tc == null) return null;
            Car found;
            return tc.CanSetSwitch(node, wantThrown, out found) ? null : found;
        }

        // The position the route wants route[i]'s switch in, from the step's own two segments (the planner's TryGetDesiredSwitchSetting does the same from DecodeSwitchAt and the next
        // step): reached on the stem it takes the leg the next step is on, reached on a leg it takes that leg. False when the route does not say (the last step, or a step on neither leg).
        internal static bool Wanted(IGraphView view, List<RouteSearch.Step> route, int i, out bool thrown)
        {
            thrown = false;
            TrackNode node = route[i].Node;
            TrackSegment enter, a, b;
            if ((object)node == null || !view.DecodeSwitchAt(node, out enter, out a, out b)) return false;
            TrackSegment arrived = route[i].Location.segment;
            if ((object)arrived == (object)enter)
            {
                if (i + 1 >= route.Count) return false;
                TrackSegment exit = route[i + 1].Location.segment;
                if ((object)exit == (object)b) { thrown = true; return true; }
                return (object)exit == (object)a;
            }
            if ((object)arrived == (object)b) { thrown = true; return true; }
            return (object)arrived == (object)a;
        }

        // The cars of other trains, not passing ones, that stand on a switch this route has to throw: each counts as a car on the route (the planner will stop at it, "Switch Fouled", and the
        // game's own search never saw it unless a sample landed on it). Only the pick sees this; the game's search does not.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Fouled(IGraphView view, List<RouteSearch.Step> route, HashSet<Car> own, string coupleToCarId)
        {
            for (int i = 1; i < route.Count; i++)
            {
                TrackNode node = route[i].Node;
                bool thrown;
                if ((object)node == null || !Wanted(view, route, i, out thrown) || thrown == node.isThrown) continue;
                Car car = Foul(node, thrown);
                if ((object)car == null || own.Contains(car) || car.id == coupleToCarId || PassingCar(car, own)) continue;
                if (_hit.Add(car.id) && DebugLog.On) AeReserve.FouledEvent(node.id, car.id, node.isThrown, thrown, _hit.Count);
            }
        }

        // Searcher.CheckForCars without the impasse: under 2 m one look at the middle with radius half the gap; else a look every ~5 m (1 + max(1, floor((d - 2) / 5)) of
        // them, the first and last 1 m in from the ends) with radius 1. The game reads the first car each look finds; this keeps every one (two cars in one look are rare), by id. Ends of
        // track clamp where the game throws, so a count never fails on a mark by a buffer stop.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Sample(IGraphView view, Location from, Location to, HashSet<Car> own, string coupleToCarId)
        {
            Location matched;
            if (Location.TryMatchSegment(from, to.segment, out matched)) from = matched;
            float gap = view.GetDistanceBetweenClose(from, to);
            if (gap < 2f)
            {
                Look(view.LocationByMoving(from, gap / 2f, false, true), gap / 2f, own, coupleToCarId);
                return;
            }
            Location at = view.LocationByMoving(from, 1f, false, true);
            float run = gap - 2f;
            int looks = 1 + Math.Max(1, (int)Math.Floor(run / 5f));
            float step = run / (looks - 1);
            for (int i = 0; i < looks; i++)
            {
                Look(at, 1f, own, coupleToCarId);
                if (i < looks - 1) at = view.LocationByMoving(at, step, false, true);
            }
        }

        private static void Look(Location at, float radius, HashSet<Car> own, string coupleToCarId)
        {
            Probe(at, radius, _probe);
            foreach (Car c in _probe)
                if (!own.Contains(c) && c.id != coupleToCarId && !PassingCar(c, own)) _hit.Add(c.id);
        }

        // A car of a moving Auto Engineer train costs the search a wait, not 5000 (Passing.cs): the pick leaves it out of the count the same way, or its "no more cars than the game's plan"
        // would fight the search. Not while the wait is off, and not a train that is coming at the route being counted (the search prices that one as the game does).
        private static bool PassingCar(Car c, HashSet<Car> own)
        {
            string t;
            return Live.WaitOn && Passing.Taken(null, own, c, out t) && Passing.Against(t, _counting) == null;
        }

        // ---- the last answer, per train (the hysteresis) ----

        private sealed class Pick { internal Location Mark; internal BodyToward Toward; internal WaypointEnd Arriving; internal IReadOnlyList<JunctionTurn> Turns; internal double At; }
        private static readonly Dictionary<string, Pick> _picks = new Dictionary<string, Pick>();
        internal static int Remembered => _picks.Count;
        // The picker has committed or been cancelled (the postfix on its OnLocationSelected and OnCancelled), a world loaded, or the mod unloaded: no train's last answer is kept.
        internal static void ForgetPicks() { _picks.Clear(); }
        // The picker's commit and cancel (patched on the game's picker, AeReserve.SyncPose): the same, but only while the pose set is on.
        internal static void PickEndPostfix() { if (!Live.PoseLive) return; _picks.Clear(); }

        // What the last answer for this train ended on, when it was for this same mark (the picker's own 1 m), body side and arriving end, and was asked within
        // Logic.PickMemorySeconds game seconds (a Conductor stop never reaches the picker's commit or cancel, so its entry would otherwise last the session); else none.
        private static IReadOnlyList<JunctionTurn> Previous(string loco, Location mark, BodyToward toward, WaypointEnd arriving)
        {
            Pick p;
            if (loco == null || !_picks.TryGetValue(loco, out p)) return null;
            if (!Logic.PickRemembered(Machine.NowSeconds(), p.At)) { _picks.Remove(loco); return null; }
            return p.Toward == toward && p.Arriving == arriving && p.Mark.Equals(mark, 1f) ? p.Turns : null;
        }

        private static void Remember(string loco, Location mark, BodyToward toward, WaypointEnd arriving, IReadOnlyList<JunctionTurn> turns)
        {
            if (loco == null) return;
            if (turns == null) { _picks.Remove(loco); return; }
            Pick p;
            if (!_picks.TryGetValue(loco, out p)) { p = new Pick(); _picks[loco] = p; }
            p.Mark = mark; p.Toward = toward; p.Arriving = arriving; p.At = Machine.NowSeconds();
            if (!SameTurns(p.Turns, turns)) p.Turns = new List<JunctionTurn>(turns);   // the plan's own list is the order's: a copy, once per change
        }

        // The planner's own test for a switch it is about to throw (CheckThrowable): a car of another train on it, a locked CTC switch, and the
        // reservation's: held by another train.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool CanThrow(BaseLocomotive loco, HashSet<Car> own, TrackNode node, bool wantThrown)
        {
            TrainController tc = TrainController.Shared;
            if ((object)tc == null) return false;   // Unity's == on a destroyed object: the planner's own code asks the same way
            Car found;
            if (!tc.CanSetSwitch(node, wantThrown, out found) && !(found != null && own.Contains(found))) return false;
            if (node.IsCTCSwitch && !node.IsCTCSwitchUnlocked) return false;
            if (Logic.HeldByOther(AeReserve.Book.HolderOf(node.id), own.Select(c => c.id))) return false;
            return true;
        }
    }
}
