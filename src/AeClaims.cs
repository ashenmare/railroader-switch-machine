using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Core;
using Game.Messages;
using KeyValue.Runtime;
using Model;
using Model.AI;
using Track;
using Track.Search;

namespace SwitchMachine
{
    // Does an Auto Engineer train still want this switch? Never throw a switch a planned route goes through, or the planner throws it
    // straight back (it throws just in time, within 150 m, once a second).
    //
    // The planner's own question is IsInFutureStep (AutoEngineerPlanner): for every route step from _startStepIndex, is the
    // step's Node this switch, or does _routeExtraSwitches hold it for that step index. The three fields are private, so they are read
    // by reflection, resolved once at mod load and typed (an exact FieldType each, or the binding fails). Only Waypoint mode with a
    // waypoint set routes (the route loop runs while exactly that holds; the Road and Yard modes stop
    // short of a switch instead), and a route can outlive that, so the planner's route counts only while the loco's orders say Waypoint
    // and carry a waypoint.
    //
    // FAIL CLOSED (deliberately: a hook that cannot read its input holds back rather than lets go): when the three fields do not bind, the exact route
    // cannot be read, so a loco in Waypoint mode with a waypoint set holds every switch (the public orders say that much), and the
    // mod logs one line. When the orders cannot be read at all, nothing is thrown (a loco whose orders fail to read holds every switch).
    //
    // Checked at load: the three private fields, their exact types, and the game's IsInFutureStep these mirror.
    // Checked at load: the loco's orders: Car.KeyValueObject["aiOrders"] read with the game's own Orders.FromPropertyValue; BaseLocomotive.AutoEngineerPlanner.
    // Checked at load: the car list is a List<Car> behind TrainController.Cars (a foreach over the interface boxes an enumerator).
    internal static class AeClaims
    {
        private static FieldInfo _route, _start, _extra;
        private static bool _precise;

        // True when the route fields are bound: claims are exact. False: claims are the wider fail-closed rule.
        internal static bool Precise => _precise;

        // Resolved at mod load. Returns null when all three bind; else what is wrong (for the one log line). Never throws.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string Bind()
        {
            _route = null; _start = null; _extra = null; _precise = false;
            const BindingFlags f = BindingFlags.NonPublic | BindingFlags.Instance;
            FieldInfo r = typeof(AutoEngineerPlanner).GetField("_route", f);
            if (r == null || r.FieldType != typeof(List<RouteSearch.Step>)) return "AutoEngineerPlanner._route";
            FieldInfo s = typeof(AutoEngineerPlanner).GetField("_startStepIndex", f);
            if (s == null || s.FieldType != typeof(int)) return "AutoEngineerPlanner._startStepIndex";
            FieldInfo x = typeof(AutoEngineerPlanner).GetField("_routeExtraSwitches", f);
            if (x == null || x.FieldType != typeof(DictionarySet<int, string>)) return "AutoEngineerPlanner._routeExtraSwitches";
            _route = r; _start = s; _extra = x;
            _precise = true;
            return null;
        }

        // The planners of the locomotives in Waypoint mode with a waypoint, found by one walk of the car list (Scan), and whether the
        // walk could not tell (_holdAll: no car list, orders that could not be read, or route fields that did not bind).
        private static readonly List<AutoEngineerPlanner> _held = new List<AutoEngineerPlanner>();
        private static bool _holdAll;
        internal static int Scans;   // how many walks have been made (a test reads it: one a pass)

        // One walk: which trains have a waypoint move running. A pass makes it once for every due switch (Holds then asks each switch).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Scan(IReadOnlyCollection<Car> cars)
        {
            _held.Clear(); _holdAll = false; Scans++;
            if (cars == null) { _holdAll = true; return; }   // fail closed: no car list, no throw
            List<Car> list = cars as List<Car>;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++) Collect(list[i]);
                return;
            }
            foreach (Car c in cars) Collect(c);   // not a List: the interface's enumerator, which allocates
        }

        // The pass is over: let go of the planners.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Release() { _held.Clear(); _holdAll = false; }

        // One car: a locomotive with a planner (host only), in Waypoint mode with a waypoint, is kept for Holds.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Collect(Car car)
        {
            BaseLocomotive loco = car as BaseLocomotive;
            if (loco == null) return;
            AutoEngineerPlanner planner = loco.AutoEngineerPlanner;
            if ((object)planner == null) return;   // (object): Unity's == on a MonoBehaviour is a native call
            try
            {
                Orders? o = Orders.FromPropertyValue(loco.KeyValueObject["aiOrders"]);
                if (o == null || o.Value.Mode != AutoEngineerMode.Waypoint || !o.Value.Waypoint.HasValue) return;   // the route loop's own condition
                if (!_precise) { _holdAll = true; return; }   // fail closed: a waypoint move is running, so a route may hold it
                _held.Add(planner);
            }
            catch (Exception) { _holdAll = true; }   // fail closed: orders that cannot be read hold every switch
        }

        // After a Scan: does any of those trains want this switch?
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Holds(TrackNode node)
        {
            if (_holdAll) return true;
            try
            {
                for (int i = 0; i < _held.Count; i++)
                    if (PlannerHolds(_held[i], node)) return true;
                return false;
            }
            catch (Exception) { return true; }   // fail closed
        }

        // Scan and Holds in one call (the walk is the whole cost, so a pass shares one Scan across its switches instead).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Claimed(TrackNode node, IReadOnlyCollection<Car> cars)
        {
            Scan(cars);
            bool r = Holds(node);
            Release();
            return r;
        }

        // The planner's route and where it stands in it (the claim poll reads every step from there). False: no route, or the fields did not bind.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool RouteOf(AutoEngineerPlanner planner, out List<RouteSearch.Step> route, out int start)
        {
            route = null; start = 0;
            if (!_precise) return false;
            route = (List<RouteSearch.Step>)_route.GetValue(planner);
            if (route == null) { return false; }
            start = (int)_start.GetValue(planner);
            return true;
        }

        // The switch is in use only through the planner's start step (IsInFutureStep counts the step the leading end has already passed): the route has no
        // later step at that node and no extra throw (the fouling flips) for it at or after the start. The train is done with it, so the reservation may end.
        // No route, or a route that does not stand on the node at its start: false (never a guess).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool OnlyAtStart(AutoEngineerPlanner planner, TrackNode node)
        {
            var route = (List<RouteSearch.Step>)_route.GetValue(planner);
            if (route == null) return false;
            int start = (int)_start.GetValue(planner);
            var extra = (DictionarySet<int, string>)_extra.GetValue(planner);
            if (start < 0) start = 0;
            if (start >= route.Count || route[start].Node != node) return false;
            for (int i = start; i < route.Count; i++)
            {
                if (i > start && route[i].Node == node) return false;
                if (extra != null && extra.Contains(i, node.id)) return false;
            }
            return true;
        }

        // The planner's own IsInFutureStep, from outside: a route from _startStepIndex that has this node as a step, or in
        // _routeExtraSwitches for a step index. No route: nothing held.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool PlannerHolds(AutoEngineerPlanner planner, TrackNode node)
        {
            var route = (List<RouteSearch.Step>)_route.GetValue(planner);
            if (route == null) return false;
            int start = (int)_start.GetValue(planner);
            var extra = (DictionarySet<int, string>)_extra.GetValue(planner);
            if (start < 0) start = 0;
            for (int i = start; i < route.Count; i++)
            {
                if (route[i].Node == node) return true;
                if (extra != null && extra.Contains(i, node.id)) return true;
            }
            return false;
        }
    }
}
