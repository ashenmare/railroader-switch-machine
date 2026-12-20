using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Model;
using Model.AI;
using Track;
using Track.Search;

namespace SwitchMachine
{
    // A train that is passing. Parts 1 and 3 of the passing-train handling; part 2 is PoseLining.CountCars.
    //
    // The game's route search prices every car on the route the same: HeuristicCosts.CarBlockingRoute (5000 for the Auto Engineer) for each distinct car one look finds, at the moment
    // of the plan (Searcher.CheckForCars samples the route's own hops, EnemyCarAt asks the world). A 16-car cut of another Auto Engineer train rolling over a switch cost 80000, so
    // the plan went 10 switches the long way round instead of waiting for the 5-switch route; and nothing ever asked again, the route stands until a new order, an off-route rebuild or a
    // search limit step (AutoEngineerPlanner.UpdateWaypointRouteIfNeeded is called from those only).
    //
    // PART 1. The cars of a moving Auto Engineer train (a waypoint move, not stopped for PassingStopSeconds) are "passing": a postfix on Searcher.EnemyCarAt hands the search the next car
    // of that look that is not passing (or none), and a prefix and postfix on Searcher.CheckForCars add PassingWaitCost once per passing train that look found (Logic.PassingCharge).
    // The set is built once a poll (Refresh), so the search does a dictionary look and no more. A car stays at the game's price when its train is stopped (long), has no waypoint order
    // (a player's train, a siding), is the couple target (the search's impasse set) or is coming at the searching train. Coming at it is two tests:
    //   the mover's route runs over a segment a car of the searcher's own train stands on, and
    //   the mover's route runs over a segment of the route the search FOUND, the other way (a mover that ran toward the searcher along its planned track and left
    //   it at a crossover between them was priced as passing, the searcher planned through it, and the two could end nose to nose with nothing to plan them again).
    // The second can only be asked of a finished route, so a postfix on Searcher.Search asks it: each passing train the route was priced through (the hop memo) whose own route runs
    // against it (Logic.Against, by the end each segment is entered from) is marked coming for that search, and the game's search is run again on the same Searcher, where that train's
    // cars now cost what the game charges. At most Logic.OncomingRounds times; after that, or when a run finds no route, every car is priced as the game prices it and that answer stands
    // (the game's own plan). One train behind another and a train merely crossing are still waited for. On single track a meet wants a siding and not a wait (the poll's single-track
    // priority only works at switches).
    //
    // COST (another mod may re-plan a long route every few seconds, and the oncoming test would run the whole game search again each time). The trains a train's
    // plans found coming are kept (Logic.OncomingKeepMs, OncomingMemo, by the searching train) and priced at the game's price from the first look of the train's next search (Begin), so
    // that search needs no second one to find them; each plan whose route still runs against a kept train starts its time again (Confirm), a changed set is looked at again (Recheck finds
    // the new one); a search run again is never started within Logic.ResearchGapMs of the last (the plan keeps its first answer and only learns the trains). The debug line search-cost
    // says what it cost. Traded: a kept train that has since turned away keeps the game's price for up to the keep time, and a plan inside the gap can stand on a route through a coming train
    // until the owed update at the next poll (Replan.Owe).
    //
    // PART 3. When the reservation lets go of a switch because a train went over it ("cleared", "passed": Logic.ReplanReason) and nobody has it a poll later, each other train whose plan
    // went round that switch is asked once for a route update (the game's own UpdateWaypointRouteIfNeeded(force: true), the call its off-route rebuild and its search limit step make),
    // so a detour chosen round a cut collapses back to the short route. "Went round" means the game plans twice, a car-blind search and then the car-aware one whose route it takes (TryPlanRoute); the Searcher.Search postfix keeps
    // the first route and, for the second, which Auto Engineer trains its looks found on each hop. A train whose cars were on the car-blind route and are not on the route taken was gone
    // round; the note is kept with the route list itself (the planner's _route is that very list). A switch held by such a train that is on the car-blind route and not on the route
    // taken is marked (Logic.WentRound). Queued from the reservation's event (it fires inside a planner's tick) and acted on in the poll; at most one per train per ReplanCooldown game
    // seconds; the new route's own note (the next poll) starts a fresh set, so the update does not feed itself.
    //
    // The wait changes the plan only; what the train does at the cut is the game's own: the planner's speed side limits the available distance to a car on the route (the car limiter,
    // "Approaching <car>", with OtherCarHandling.Avoid), recomputed each tick, so it brakes for the cut and goes on when it has passed. Worked out from the game's code; only the game shows it.
    //
    // Checked at load: Track.Search.Searcher (internal, Track.Search namespace, in the game's own assembly): the private instance methods EnemyCarAt(Location, float, out Car) returning bool and
    // CheckForCars(Location, Location, out Location, out float) returning bool, the public instance Search(List<RouteSearch.Step>, int, out int) returning bool, all big enough not to be
    // inlined, and the private readonly fields _checkForCarsIgnored and _checkForCarsImpasse (HashSet<Car>). Anything missing: the wait and the re-plan are not applied (one log line),
    // the game prices cars as it does without the mod.
    // Checked at load: AutoEngineerPlanner.UpdateWaypointRouteIfNeeded(bool force, float baseMomentum) (private instance, void): rebuilds the route from the train's own place (RebuildRoute) when forced. Missing: no re-plan on release.
    // Checked at load: a route step's Location says which way its segment is walked (away from Location.end), in the search's hops and in the planner's route alike; TryPlanRoute's two searches
    // (car-blind, then car-aware, whose stepsOut list becomes the planner's _route); a Searcher can be searched again (Search keeps nothing between calls).
    internal static class Passing
    {
        // One moving train's route ahead of it, by the end each segment is entered from.
        internal sealed class Way
        {
            internal readonly HashSet<string> FromA = new HashSet<string>(), FromB = new HashSet<string>();
            internal bool Live;
        }

        // What one plan went round: the Auto Engineer trains whose cars were on the car-blind route and are not on the route taken, and the nodes of the car-blind route.
        internal sealed class Round
        {
            internal readonly HashSet<string> Trains = new HashSet<string>(), Nodes = new HashSet<string>();
            internal int Short, Took;   // whole meters: the car-blind route and the route taken
        }

        private static readonly Dictionary<string, string> _carTrain = new Dictionary<string, string>();   // car id -> the Auto Engineer locomotive of its moving train (passing)
        private static readonly Dictionary<string, string> _trainOf = new Dictionary<string, string>();    // car id -> the locomotive of its waypoint-move train, moving or not (the re-plan's note)
        private static readonly Dictionary<string, Way> _ways = new Dictionary<string, Way>();             // passing train -> its route ahead
        private static readonly Stack<Way> _spareWays = new Stack<Way>();
        private static readonly List<string> _dropWays = new List<string>();
        private static readonly HashSet<string> _hits = new HashSet<string>();      // the passing trains the look in progress found
        private static readonly HashSet<string> _met = new HashSet<string>();       // every Auto Engineer train the look in progress found
        private static readonly HashSet<string> _hitCars = new HashSet<string>();   // the passing cars of that look (the debug line's count)
        private static readonly HashSet<Car> _look = new HashSet<Car>();
        private static readonly HashSet<string> _own = new HashSet<string>();       // the segments the searching train's cars stand on, for the searcher in _ownFor
        private static object _ownFor; private static int _ownCount;
        private static object _memoFor; private static Location _start, _end;
        private static readonly Dictionary<LocKey, HashSet<string>> _memo = new Dictionary<LocKey, HashSet<string>>();    // hop end -> the passing trains that hop found
        private static readonly Dictionary<LocKey, HashSet<string>> _metAt = new Dictionary<LocKey, HashSet<string>>();   // hop end -> every Auto Engineer train that hop found
        private static readonly Stack<HashSet<string>> _spare = new Stack<HashSet<string>>();
        private static readonly HashSet<string> _coming = new HashSet<string>();    // for the search in _memoFor: the trains found coming at its route (the game's price)
        private static bool _allComing;                                             // for that search: every car at the game's price
        private static bool _again;                                                 // the search is being run again from its own postfix
        private static List<RouteSearch.Step> _blind;                               // the last car-blind route (TryPlanRoute's first search), for the car-aware search that follows it
        private static ConditionalWeakTable<List<RouteSearch.Step>, Round> _round = new ConditionalWeakTable<List<RouteSearch.Step>, Round>();
        private static readonly HashSet<string> _on = new HashSet<string>(), _off = new HashSet<string>();
        private static readonly HashSet<string> _empty = new HashSet<string>();
        private static readonly Dictionary<string, long> _said = new Dictionary<string, long>();
        private static int _failures;
        // The passing trains found coming at each searching train's plans, kept for a few seconds (Logic.OncomingKeepMs), the gap between searches run again, the debug line's counters
        private static readonly OncomingMemo _oncoming = new OncomingMemo();
        private static readonly SearchStats _stats = new SearchStats();
        private static readonly Func<string, bool> _alive = t => _ways.ContainsKey(t);
        private static string _searchTrain;                       // the searching train of the search in _memoFor (null: not known, nothing remembered or learned)
        private static int _seeded, _ran;                         // for that search: trains started with from the memo, searches run again
        private static bool _gapHit;                           // for that search: left as first priced because another was run again a moment ago
        private static long _lastResearchEnd = long.MinValue;     // when the last search run again ended (real ms)
        internal static Func<long> Clock = DefaultClock;          // real milliseconds; the offline test swaps it
        private static long DefaultClock() { return Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency; }

        internal static FieldInfo IgnoredField, ImpasseField;   // set by AeReserve.ResolveSearch
        internal static MethodInfo SearchMethod;                // Searcher.Search, set by AeReserve.ResolveSearch

        internal static int Count => _carTrain.Count;
        internal static int Failures => _failures;
        internal static void Clear()
        {
            _carTrain.Clear(); _trainOf.Clear(); _ways.Clear(); _spareWays.Clear(); _hits.Clear(); _met.Clear(); _hitCars.Clear(); _own.Clear(); _ownFor = null;
            _memo.Clear(); _metAt.Clear(); _spare.Clear(); _memoFor = null; _coming.Clear(); _allComing = false; _again = false; _blind = null;
            _round = new ConditionalWeakTable<List<RouteSearch.Step>, Round>(); _said.Clear(); _failures = 0;
            _oncoming.Clear(); _searchTrain = null; _seeded = 0; _ran = 0; _gapHit = false; _lastResearchEnd = long.MinValue;
        }
        // The remembered oncoming trains alone (the offline test's way of asking a search as if it were the first for its train).
        internal static void ForgetOncoming() { _oncoming.Clear(); _lastResearchEnd = long.MinValue; }
        internal static SearchStats Stats => _stats;

        // The sets as the offline test fills them: this car belongs to the waypoint-move train `train` (passing: it moves), and the train's route is `route` from `start` (the poll's own reading).
        internal static void Seed(string carId, string train, bool passing)
        {
            _trainOf[carId] = train;
            if (passing) _carTrain[carId] = train; else _carTrain.Remove(carId);
        }
        internal static void SeedRoute(string train, List<RouteSearch.Step> route, int start) { Fill(train, route, start); }
        internal static void SeedRound(List<RouteSearch.Step> route, ICollection<string> trains, ICollection<string> nodes)
        {
            var r = new Round();
            foreach (string t in trains) r.Trains.Add(t);
            foreach (string n in nodes) r.Nodes.Add(n);
            _round.Remove(route); _round.Add(route, r);
        }

        // ---- the sets, once a poll ----

        // From the poll's one walk of the waypoint-move trains (AeReserve.Moves): every such train's cars (whose a car is), and for each that has not stood for PassingStopSeconds its
        // cars as passing and the segments of its route ahead of its start step. The sets and the ways are kept and cleared, not made again (a poll allocates nothing here once every
        // train has been seen).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Refresh()
        {
            _carTrain.Clear(); _trainOf.Clear();
            foreach (Way w in _ways.Values) w.Live = false;
            List<AeReserve.Move> moves = AeReserve.Moves;
            for (int i = 0; i < moves.Count; i++)
            {
                BaseLocomotive l = moves[i].Loco;
                Cars(_trainOf, l);
                if (!Logic.IsPassing(true, l.IsStopped(Logic.PassingStopSeconds))) continue;
                Fill(l.id, moves[i].Route, moves[i].Start);
                Cars(_carTrain, l);
            }
            _dropWays.Clear();
            foreach (KeyValuePair<string, Way> kv in _ways) if (!kv.Value.Live) _dropWays.Add(kv.Key);
            for (int i = 0; i < _dropWays.Count; i++)
            {
                Way w = _ways[_dropWays[i]];
                _ways.Remove(_dropWays[i]);
                w.FromA.Clear(); w.FromB.Clear();
                if (_spareWays.Count < 32) _spareWays.Push(w);
            }
        }

        private static void Cars(Dictionary<string, string> into, BaseLocomotive l)
        {
            into[l.id] = l.id;
            IReadOnlyList<Car> set = l.set == null ? null : l.set.Cars;
            if (set != null) for (int k = 0; k < set.Count; k++) into[set[k].id] = l.id;
        }

        // The route ahead of the start step, each segment under the end it is entered from: a step's Location is walked away from its `end`.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Fill(string train, List<RouteSearch.Step> route, int start)
        {
            Way w;
            if (!_ways.TryGetValue(train, out w)) { w = _spareWays.Count > 0 ? _spareWays.Pop() : new Way(); _ways[train] = w; }
            w.FromA.Clear(); w.FromB.Clear(); w.Live = true;
            for (int s = (start < 0 ? 0 : start) + 1; s < route.Count; s++)
            {
                Location at = route[s].Location;
                TrackSegment sg = at.segment;
                if ((object)sg == null) continue;
                if (at.end == TrackSegment.End.A) w.FromA.Add(sg.id); else w.FromB.Add(sg.id);
            }
        }

        // Is this car, for the searcher that asks, passing: its train moves, it is not the search's couple target, the search has not found the train coming at its route, and the
        // train is not coming at the searcher's own cars.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Taken(object searcher, HashSet<Car> ignored, Car car, out string train)
        {
            train = null;
            if (!_carTrain.TryGetValue(car.id, out train)) return false;
            var impasse = searcher == null || ImpasseField == null ? null : ImpasseField.GetValue(searcher) as HashSet<Car>;
            if (impasse != null && impasse.Contains(car)) return false;
            if (searcher != null && ReferenceEquals(searcher, _memoFor) && (_allComing || _coming.Contains(train))) return false;
            Way way;
            if (_ways.TryGetValue(train, out way) && OverOwn(way, OwnSegments(ignored))) return false;
            return true;
        }

        private static bool OverOwn(Way way, HashSet<string> own) => Logic.Overlap(way.FromA, own) || Logic.Overlap(way.FromB, own);

        // The first segment of `steps` that the train's own route runs over the other way, or null: the train is coming at that route.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string Against(string train, List<RouteSearch.Step> steps)
        {
            Way way;
            if (train == null || steps == null || !_ways.TryGetValue(train, out way)) return null;
            for (int i = 0; i < steps.Count; i++)
            {
                Location at = steps[i].Location;
                TrackSegment sg = at.segment;
                if ((object)sg != null && Logic.Against(way.FromA, way.FromB, sg.id, at.end == TrackSegment.End.A)) return sg.id;
            }
            return null;
        }

        // The segments under the searching train's own cars (the search's ignored set), worked out once for each search.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static HashSet<string> OwnSegments(HashSet<Car> ign)
        {
            if (ign == null) return _empty;
            if (ReferenceEquals(_ownFor, ign) && _ownCount == ign.Count) return _own;
            _ownFor = ign; _ownCount = ign.Count; _own.Clear();
            foreach (Car c in ign)
            {
                TrackSegment a = c.LocationA.segment, b = c.LocationB.segment;
                if ((object)a != null) _own.Add(a.id);
                if ((object)b != null) _own.Add(b.id);
            }
            return _own;
        }

        // ---- the search patches (Searcher is internal: the methods are patched by reflection, the parameters named by position and by the game's own names) ----

        // EnemyCarAt(loc, r, out foundCar): a passing car found is dropped; the look's next car that is neither ignored nor passing stands in. Whose car the look ends on is noted for
        // the re-plan either way (with the wait off that is all this does).
        internal static void EnemyPost(object __instance, Location loc, float r, ref Car foundCar, ref bool __result)
        {
            if (!Live.SearchOn || !__result) return;
            long t0 = _again ? 0 : Ticks();
            EnemyBody(__instance, loc, r, ref foundCar, ref __result);
            if (t0 != 0) _stats.HookMs += MsSince(t0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EnemyBody(object __instance, Location loc, float r, ref Car foundCar, ref bool __result)
        {
            try
            {
                if (!Machine.IsHost()) return;
                string train;
                var ign = IgnoredField == null ? null : IgnoredField.GetValue(__instance) as HashSet<Car>;
                if (!Live.WaitOn || !Taken(__instance, ign, foundCar, out train)) { Met(foundCar); Ok(); return; }
                _hits.Add(train); _met.Add(train); _hitCars.Add(foundCar.id);
                Car next = null;
                PoseLining.Probe(loc, r, _look);
                foreach (Car c in _look)
                {
                    string t2;
                    if ((ign != null && ign.Contains(c)) || Taken(__instance, ign, c, out t2)) continue;
                    next = c; break;
                }
                if ((object)next != null) Met(next);
                foundCar = next; __result = next != null;
                Ok();
            }
            catch (Exception e) { AeReserve.PoseFailed(e.GetType().Name, ref _failures); }
        }

        private static void Met(Car car)
        {
            string of;
            if (_trainOf.TryGetValue(car.id, out of)) _met.Add(of);
        }

        // CheckForCars(start, end, out clearUntil, out extraCost): the look begins with no train found, and ends charging the wait once for each train it found that the hop before it
        // (the one that reached `start`, the search's step location) had not: a cut lying over several hops of a route is one pass, not one for each segment it spans. What each hop
        // found is kept by its end point for the rest of that search (a new Searcher starts it again): the step the search makes of a hop carries that point (clearUntil when the hop
        // stopped at the couple target).
        internal static void CheckPre(object __instance, Location start, Location end)
        {
            if (!Live.SearchOn) return;   // both settings off, the reserve off or unloaded: the game's own search, nothing done
            _hits.Clear(); _met.Clear(); _hitCars.Clear();
            if (!ReferenceEquals(_memoFor, __instance))
            {
                _memoFor = __instance; Forget(_memo); Forget(_metAt); _coming.Clear(); _allComing = false;
                _searchTrain = null; _seeded = 0; _ran = 0; _gapHit = false;
                if (Live.WaitOn) Begin(__instance);
            }
            _start = start; _end = end;   // two structs; the struct keys are made only for a look that found a train
        }

        // The trains remembered for this search whose own route still runs against the route just planned are still coming: their time starts again, with no search. A plan that
        // was long and unchanged, asked every few seconds by another mod, then finds its coming trains once, not every keep time.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Confirm(List<RouteSearch.Step> steps)
        {
            long now = Clock();
            foreach (string t in _coming) if (Against(t, steps) != null) _oncoming.Renew(_searchTrain, t, now);
        }

        // A new search: whose it is, and the trains its last plans found coming at their routes (still kept) priced as the game prices them from the first look, so the plan needs no
        // search again to find them. Inside a try of its own: the lookup of the searching train reads the search's ignored set.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Begin(object searcher)
        {
            try
            {
                string by = By(searcher);
                if (by == "?") return;
                _searchTrain = by;
                _seeded = _oncoming.Seed(by, Clock(), _alive, _coming);
            }
            catch (Exception e) { AeReserve.PoseFailed(e.GetType().Name, ref _failures); }
        }

        internal static void CheckPost(ref float extraCost, ref Location clearUntil, bool __result)
        {
            if (!Live.SearchOn) { _hits.Clear(); _met.Clear(); return; }
            if (_hits.Count == 0 && _met.Count == 0) return;
            long t0 = _again ? 0 : Ticks();
            CheckBody(ref extraCost, ref clearUntil, __result);
            if (t0 != 0) _stats.HookMs += MsSince(t0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckBody(ref float extraCost, ref Location clearUntil, bool __result)
        {
            try
            {
                LocKey at = Key(__result ? clearUntil : _end);
                if (_met.Count > 0) Keep(_metAt, at, _met);
                if (_hits.Count > 0)
                {
                    HashSet<string> before;
                    _memo.TryGetValue(Key(_start), out before);
                    int fresh = 0;
                    foreach (string t in _hits) if (before == null || !before.Contains(t)) fresh++;
                    float charge = Logic.PassingCharge(Live.WaitCost, fresh);
                    extraCost += charge;
                    Keep(_memo, at, _hits);
                    if (DebugLog.On) LogPassing(_memoFor, _hits, _hitCars.Count, (int)charge);
                }
                _hits.Clear(); _met.Clear();
                Ok();
            }
            catch (Exception e) { AeReserve.PoseFailed(e.GetType().Name, ref _failures); }
        }

        // Searcher.Search(stepsOut, maxIterations, out iterationCount), once the game's search has its answer. A search that never looked for cars is TryPlanRoute's car-blind one: its
        // route is kept for the car-aware search that follows it. For a car-aware search with a route: the oncoming test (the wait), then the note of what the plan went round (the re-plan).
        internal static void SearchPost(object __instance, List<RouteSearch.Step> stepsOut, int maxIterations, ref int iterationCount, ref bool __result)
        {
            if (!Live.SearchOn || _again) return;
            long t0 = Ticks();
            SearchBody(__instance, stepsOut, maxIterations, ref iterationCount, ref __result);
            if (t0 != 0) { double ms = MsSince(t0); _stats.HookMs += ms; _stats.Plan(ms); Summary(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SearchBody(object __instance, List<RouteSearch.Step> stepsOut, int maxIterations, ref int iterationCount, ref bool __result)
        {
            try
            {
                if (!Machine.IsHost()) return;   // a client's search is not the host's plan: nothing kept, nothing searched again
                if (!ReferenceEquals(_memoFor, __instance)) { _blind = __result ? stepsOut : null; return; }
                List<RouteSearch.Step> blind = _blind;
                _blind = null;
                if (!__result || stepsOut == null) return;
                _stats.Searches++;
                if (_seeded > 0 && Live.WaitOn) Confirm(stepsOut);
                if (Live.WaitOn && _memo.Count > 0) Recheck(__instance, stepsOut, maxIterations, ref iterationCount, ref __result);
                if (_seeded > 0 && _ran == 0 && !_gapHit) _stats.Memo++;
                if (__result && Live.ReplanOn && blind != null && _metAt.Count > 0) NoteRound(__instance, blind, stepsOut);
                Ok();
            }
            catch (Exception e) { _again = false; AeReserve.PoseFailed(e.GetType().Name, ref _failures); }
        }

        // The oncoming test of a finished route: each passing train the route was priced through whose own route runs against it is marked coming, and the search is run again.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Recheck(object searcher, List<RouteSearch.Step> steps, int maxIterations, ref int iterations, ref bool found)
        {
            long entered = Clock();
            bool gap = Replan.Forcing || Logic.ResearchAllowed(entered, _lastResearchEnd);   // asked once for the whole test: its own rounds follow each other; the forced update a gap hit is owed is not held back by it
            try
            {
            for (int round = 1; found; round++)
            {
                string mover = null, where = null;
                _on.Clear();
                Gather(_memo, steps, _on);
                foreach (string t in _on)
                {
                    if (_coming.Contains(t)) continue;
                    string at = Against(t, steps);
                    if (at == null) continue;
                    _coming.Add(t);
                    _oncoming.Learn(_searchTrain, t, entered);
                    if (mover == null) { mover = t; where = at; }
                }
                if (mover == null) return;
                if (!gap) { _gapHit = true; _stats.Gap++; bool owed = Replan.Owe(_searchTrain); if (DebugLog.On) DebugLog.Event(Main.Id, "replan-owe", "train", _searchTrain ?? "?", "detail", "gap", "owed", owed); return; }   // left as first priced; the trains are remembered, and the train is owed one forced route update at the next poll, whose search has them priced from its first look
                if (round > Logic.OncomingRounds) _allComing = true;
                int was = Meters(steps);
                found = Again(searcher, steps, maxIterations, ref iterations);
                if (!found && !_allComing) { _allComing = true; found = Again(searcher, steps, maxIterations, ref iterations); }   // the game's own prices: its own answer, whatever it is
                if (DebugLog.On) DebugLog.Event(Main.Id, "oncoming", "by", By(searcher), "train", mover, "at", where, "was", was, "now", found ? (object)Meters(steps) : "none", "round", round, "all", _allComing);
                if (_allComing) return;
            }
            }
            finally { if (_ran > 0) _lastResearchEnd = Clock(); }
        }

        // The same Searcher, searched again into the same list (Search keeps nothing between calls but its answer); what the first run's hops found is forgotten first.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Again(object searcher, List<RouteSearch.Step> steps, int maxIterations, ref int iterations)
        {
            Forget(_memo); Forget(_metAt); _hits.Clear(); _met.Clear();
            _again = true; _ran++; _stats.Again++;
            long t0 = Ticks();
            try
            {
                object[] a = { steps, maxIterations, 0 };
                bool ok = (bool)SearchMethod.Invoke(searcher, a);
                iterations = (int)a[2];
                return ok;
            }
            finally { _again = false; if (t0 != 0) _stats.AgainMs += MsSince(t0); }
        }

        // What the plan went round: the Auto Engineer trains the looks found on the hops of the car-blind route, less those found on the hops of the route taken.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteRound(object searcher, List<RouteSearch.Step> blind, List<RouteSearch.Step> steps)
        {
            _on.Clear(); _off.Clear();
            Gather(_metAt, blind, _on);
            if (_on.Count == 0) return;
            Gather(_metAt, steps, _off);
            Round r = null;
            foreach (string t in _on)
            {
                if (_off.Contains(t)) continue;
                if (r == null) r = new Round();
                r.Trains.Add(t);
            }
            if (r == null) return;
            for (int i = 0; i < blind.Count; i++)
            {
                TrackNode n = blind[i].Node;
                if ((object)n != null) r.Nodes.Add(n.id);
            }
            r.Short = Meters(blind); r.Took = Meters(steps);
            _round.Remove(steps); _round.Add(steps, r);
            if (DebugLog.On) DebugLog.Event(Main.Id, "round", "by", By(searcher), "trains", string.Join(" ", r.Trains), "short", r.Short, "took", r.Took);
        }

        // The note for a route list (the planner's own), or null: that plan went round nothing.
        internal static Round RoundOf(List<RouteSearch.Step> route)
        {
            Round r;
            return route != null && _round.TryGetValue(route, out r) ? r : null;
        }

        // The trains kept for the hops that end on the steps of a route.
        private static void Gather(Dictionary<LocKey, HashSet<string>> kept, List<RouteSearch.Step> steps, HashSet<string> into)
        {
            if (kept.Count == 0) return;
            for (int i = 0; i < steps.Count; i++)
            {
                HashSet<string> h;
                if (kept.TryGetValue(Key(steps[i].Location), out h)) foreach (string t in h) into.Add(t);
            }
        }

        private static void Keep(Dictionary<LocKey, HashSet<string>> kept, LocKey key, HashSet<string> found)
        {
            HashSet<string> s;
            if (kept.TryGetValue(key, out s)) s.Clear();
            else { s = _spare.Count > 0 ? _spare.Pop() : new HashSet<string>(); kept[key] = s; }
            foreach (string t in found) s.Add(t);
        }

        private static void Forget(Dictionary<LocKey, HashSet<string>> kept)
        {
            foreach (HashSet<string> s in kept.Values) { s.Clear(); if (_spare.Count < 64) _spare.Push(s); }
            kept.Clear();
        }

        internal static int Meters(List<RouteSearch.Step> steps)
        {
            float m = 0f;
            for (int i = 0; i < steps.Count; i++) m += steps[i].Distance;
            return (int)Math.Round(m);
        }

        // The searching train, for a debug line: the locomotive of the search's own cars (its ignored set).
        private static string By(object searcher)
        {
            var ign = searcher == null || IgnoredField == null ? null : IgnoredField.GetValue(searcher) as HashSet<Car>;
            if (ign == null) return "?";
            string first = null;
            foreach (Car c in ign)
            {
                string t;
                if (_trainOf.TryGetValue(c.id, out t)) return t;
                if (first == null && c is BaseLocomotive) first = c.id;
            }
            return first ?? "?";
        }

        // A search location as text: segment, a quarter meter, the end it counts from. The step that reaches a hop's end and the hop that starts there carry the same Location.
        private static LocKey Key(Location l)
        {
            return (object)l.segment == null ? default(LocKey) : new LocKey(l.segment.id, (int)Math.Round(l.distance * 4f), (int)l.end);
        }

        // The key as a struct (segment id, quarter meters, end): a string key would be built for every step of every route the oncoming test and the note walk.
        internal struct LocKey : IEquatable<LocKey>
        {
            private readonly string _seg; private readonly int _q, _end;
            internal LocKey(string seg, int q, int end) { _seg = seg; _q = q; _end = end; }
            public bool Equals(LocKey o) => _q == o._q && _end == o._end && string.Equals(_seg, o._seg, StringComparison.Ordinal);
            public override bool Equals(object o) => o is LocKey && Equals((LocKey)o);
            public override int GetHashCode() { unchecked { return ((_seg == null ? 0 : _seg.GetHashCode()) * 397 ^ _q) * 397 ^ _end; } }
        }

        private static void Ok() { if (_failures != 0) _failures = 0; }

        // Debug log: one line per train per 5 real seconds (the search looks hundreds of times in a plan): who searched, the passing cars this look found, what the game would have
        // charged for them and what was charged instead (0 when the hop before had already paid for that train).
        private static void LogPassing(object searcher, HashSet<string> trains, int cars, int charge)
        {
            long now = Environment.TickCount;
            foreach (string t in trains)
            {
                long last;
                if (_said.TryGetValue(t, out last) && now - last < 5000) continue;
                _said[t] = now;
                DebugLog.Event(Main.Id, "passing", "train", t, "by", By(searcher), "cars", cars, "was", cars * CarPrice(), "charged", charge, "cost", Live.WaitCost);
            }
        }

        // Time for the debug line only: the clock is read while the debug log is on (0: not timing).
        private static long Ticks() { return DebugLog.On ? Stopwatch.GetTimestamp() : 0; }
        private static double MsSince(long t0) { return (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency; }

        // One line every 30 real seconds with what the search hooks cost: plans seen, searches run again, plans that needed none because the remembered trains were enough, plans left
        // as first priced for the gap, the time inside the re-searches, inside all the hooks (a plan's Search hook includes its re-searches) and the longest single plan.
        private static void Summary()
        {
            long now = Clock();
            if (!_stats.Due(now)) return;
            if (DebugLog.On) DebugLog.Event(Main.Id, "search-cost", "secs", (int)((now - _stats.Since) / 1000), "plans", _stats.LineSearches, "again", _stats.LineAgain, "memo", _stats.LineMemo, "gap", _stats.LineGap,
                "again_ms", (int)_stats.LineAgainMs, "hook_ms", (int)_stats.LineHookMs, "max_ms", (int)_stats.MaxMs);
            _stats.Restart(now);
        }

        private static int CarPrice() { try { return HeuristicCosts.AutoEngineer.CarBlockingRoute; } catch (Exception) { return 0; } }
    }

    // PART 3: one fresh route for a train that planned round a switch that has since gone free (the decision is ReplanTracker's; this is what it sees and does in the game).
    internal static class Replan
    {
        private static readonly ReplanTracker T = new ReplanTracker();
        private static readonly Dictionary<string, object> _seenRoute = new Dictionary<string, object>();       // train -> the route list last looked at
        private static readonly HashSet<string> _alive = new HashSet<string>();
        private static readonly List<string> _drop = new List<string>();
        private static readonly List<string> _trains = new List<string>();
        internal static MethodInfo Force;   // AutoEngineerPlanner.UpdateWaypointRouteIfNeeded, set by AeReserve.ResolveSearch (null: no re-plan)
        internal static Action<string> ForceHook = null;   // the offline test swaps the call for its own
        private static int _failures;
        private static readonly ForceQueue _owed = new ForceQueue();   // Trains whose plan was left as first priced inside the gap, each owed one forced update
        internal static bool Forcing;                                  // the owed update is being made: its search is not held back by the gap, so it cannot be owed again

        internal static int Pending => T.Pending;
        internal static int OwedCount => _owed.Count;
        internal static bool IsOwed(string train) => _owed.Contains(train);
        internal static void Clear() { T.Clear(); _seenRoute.Clear(); _alive.Clear(); _failures = 0; _owed.Clear(); Forcing = false; }

        // From Passing.Recheck, inside a plan: only queued (the update is made in the poll, never inside a search).
        internal static bool Owe(string train)
        {
            return train != null && !Forcing && _owed.Add(train);
        }

        // From the reservation's event. Inside a planner's tick: only queued.
        internal static void Note(string sw, string why)
        {
            if (Live.ReplanOn) T.Queue(sw, why);
        }

        // Once a poll, after the reservation's own tick.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Run(double now)
        {
            if (!Live.ReplanOn) T.Drop();
            if (!Live.WaitOn) _owed.Clear();   // nothing is owed once the wait is off (the update is for a plan priced by it)
            if (!Live.ReplanOn && _owed.Count == 0) return;
            try { if (Live.ReplanOn) RunBody(now); Owed(); if (_failures != 0) _failures = 0; }
            catch (Exception e) { Forcing = false; AeReserve.PoseFailed(e.GetType().Name, ref _failures); }
        }

        // One owed train a poll: its route is updated by the game's own forced update (not held by ReplanCooldown: it is owed, not a release), and its search starts with the coming trains the
        // gap hit learned priced at the game's price, so it needs no second search.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Owed()
        {
            string id = _owed.TakeOne();
            if (id == null) return;
            Forcing = true;
            try { Do(id, "replan-gap", null, "gap"); }
            finally { Forcing = false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunBody(double now)
        {
            List<AeReserve.Move> moves = AeReserve.Moves;
            _alive.Clear(); _trains.Clear();
            for (int i = 0; i < moves.Count; i++)
            {
                string id = moves[i].Loco.id;
                List<RouteSearch.Step> route = moves[i].Route;
                _alive.Add(id); _trains.Add(id);
                object old;
                if (_seenRoute.TryGetValue(id, out old) && ReferenceEquals(old, route)) continue;
                _seenRoute[id] = route;
                T.Planned(id, Marks(id, route, moves[i].Start));
            }
            _drop.Clear();
            foreach (string id in _seenRoute.Keys) if (!_alive.Contains(id)) _drop.Add(id);
            for (int i = 0; i < _drop.Count; i++) { _seenRoute.Remove(_drop[i]); T.Gone(_drop[i]); }
            if (T.Pending == 0) return;
            T.Run(now, _trains, (sw, train) => { string h = AeReserve.Book.HolderOf(sw); return h != null && h != train; }, Update, Skipped);
        }

        private static void Skipped(string train, string sw)
        {
            if (DebugLog.On) DebugLog.Event(Main.Id, "replan-skip", "switch", sw, "train", train, "detail", "cooling");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Update(string id, string sw) { Do(id, "replan", sw, "released"); }

        // The train's planner, or null (no such locomotive, or the game's lookup is not there).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static AutoEngineerPlanner PlannerOf(string id)
        {
            try
            {
                BaseLocomotive loco = AeReserve.World.Find(id);
                return (object)loco == null ? null : loco.AutoEngineerPlanner;
            }
            catch (Exception) { return null; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Do(string id, string ev, string sw, string detail)
        {
            AutoEngineerPlanner p = PlannerOf(id);
            int was = DebugLog.On ? RouteMeters(p) : -1;
            if (ForceHook != null) ForceHook(id);
            else if (Force != null && (object)p != null)
            {
                try { Force.Invoke(p, new object[] { true, 0f }); }
                catch (Exception ex)
                {
                    // the game's own update catches what it can; a rebuild that throws is the game's, and costs the reservation nothing
                    if (DebugLog.On) DebugLog.Event(Main.Id, "replan-failed", "train", id, "detail", ex.GetType().Name);
                }
            }
            if (DebugLog.On && sw != null) DebugLog.Event(Main.Id, ev, "switch", sw, "train", id, "detail", detail, "was", was < 0 ? (object)"none" : was, "now", Shown(RouteMeters(p)));
            else if (DebugLog.On) DebugLog.Event(Main.Id, ev, "train", id, "detail", detail, "was", was < 0 ? (object)"none" : was, "now", Shown(RouteMeters(p)));
        }

        private static object Shown(int meters) => meters < 0 ? (object)"none" : meters;

        // The route the planner holds now, in whole meters from its start step; -1 with none.
        private static int RouteMeters(AutoEngineerPlanner p)
        {
            List<RouteSearch.Step> route; int start;
            if ((object)p == null || !AeClaims.RouteOf(p, out route, out start)) return -1;
            float m = 0f;
            for (int s = (start < 0 ? 0 : start) + 1; s < route.Count; s++) m += route[s].Distance;
            return (int)Math.Round(m);
        }

        // The switches this plan went round: held now by a train the plan went round (Passing.RoundOf: its cars were on the car-blind route and are not on the route taken), on the
        // car-blind route, and not on the route taken (Logic.WentRound). Null: none, which is every plan that took the route the game finds with no cars in the way.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static HashSet<string> Marks(string train, List<RouteSearch.Step> route, int start)
        {
            Passing.Round note = Passing.RoundOf(route);
            if (note == null) return null;
            HashSet<string> set = null;
            foreach (Reservations.Entry held in AeReserve.Book.Entries)
            {
                bool on = false;   // (a switch the train itself holds is never marked: its own cars are the search's ignored set, so it is never among the trains gone round)
                for (int s = (start < 0 ? 0 : start) + 1; s < route.Count && !on; s++)
                {
                    TrackNode n = route[s].Node;
                    if ((object)n != null && n.id == held.Switch) on = true;
                }
                if (!Logic.WentRound(note.Nodes.Contains(held.Switch), note.Trains.Contains(held.Holder), on)) continue;
                if (set == null) set = new HashSet<string>();
                set.Add(held.Switch);
                if (DebugLog.On) DebugLog.Event(Main.Id, "replan-mark", "switch", held.Switch, "train", train, "detail", held.Holder, "short", note.Short, "took", note.Took);
            }
            return set;
        }
    }
}
