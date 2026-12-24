using System;
using System.Collections.Generic;

namespace SwitchMachine
{
    // What the reservation rules ask of the world. The game's side (AeReserve) answers from the cars, the planners and the switches; the
    // offline checks answer from a model of their own. Nothing here names a game type, so an offline test compiles this file.
    internal interface IReserveWorld
    {
        bool Exists(string train);                   // the locomotive is still in the game
        bool Active(string train);                   // the Auto Engineer is in Waypoint mode with a waypoint set
        bool Stopped(string train);                  // standing still (the planner's own IsStopped)
        bool Uses(string train, string sw);          // its planned route (or a fouling flip) still needs the switch
        bool OnSwitch(string train, string sw);      // one of its cars is on the switch (the game's own test for "can't throw it now")
        bool FoulingClear(string train, string sw);  // its nearer end is short of the switch's fouling distance plus 10 m (the planner's own measure); false when it can't tell
        bool Facing(string train, string sw);        // its route enters the switch through the stem (a facing move); false for a leg (a trailing move) and when its route has no such step ahead
        bool IsThrown(string sw);                    // the switch's position now
        float Distance(string train, string sw);     // metres from the train's nearer end to the switch (straight line)
        float RouteDistance(string train, string sw);   // metres along its planned route from the train to the switch; negative when the route has no such step ahead
        bool Behind(string train, string sw);        // the switch is only the step its leading end has already passed (the planner's start step), with no other step of the route and no extra throw for it: the train is done with it
        object Route(string train);                  // the planned route as an identity: a new route (a replan) is a different object; null when there is none
        void Candidates(List<ReserveCandidate> into);  // every (switch, train, metres) a route needs within reach, never a CTC switch
    }

    internal struct ReserveCandidate
    {
        internal string Switch, Train;
        internal float Dist;   // metres along the route from the train
        internal int Order;    // 0 for the first switch the route needs ahead of the train, 1 for the next, and so on
        internal bool Facing;  // the route enters this switch through its stem
        internal ReserveCandidate(string sw, string train, float dist, int order = 0, bool facing = false) { Switch = sw; Train = train; Dist = dist; Order = order; Facing = facing; }
    }

    // Who holds which switch for the Auto Engineer. One train holds a switch from when its planner throws it (or finds it set and it is one
    // of the next AheadMax switches of its route, within Reach metres along the route) until it has no more use for it and none of its cars stands on it; while it is held, another
    // train's planner is not allowed to throw it and its look-ahead stops short of it. A hold never outlasts a train that is standing
    // (StopSeconds), and a ring of trains each holding what the next one needs is broken at its youngest hold. A hand throw ends the hold.
    //
    // The rules, in the order Validate applies them to one hold:
    //   position   a hold expects the switch where it was claimed or where its holder last put it; any other position, with no throw of
    //              the holder's pending, was somebody else's hand (a player's, or a car running through): released "hand"
    //   gone       the locomotive is no longer in the game; "off" the Auto Engineer left Waypoint mode (or the waypoint was cleared)
    //   route      the route no longer needs the switch and none of the holder's cars is on it: "cleared" (it was on it) or "route" (it never was)
    //   replan     the holder's route was replaced by one that no longer needs the switch, and the holder is not on it (a new route that needs it keeps the hold)
    //   far        the route still needs it but it is more than FarRelease metres along the route and none of the holder's cars is on it
    //   passed     the route's start step is the switch itself (the leading end has gone by: the planner counts that step as still in use), a car of
    //              the train has been on it, none is now, and no other step of the route needs it: the same two clear polls end it, "cleared" (a train
    //              that stops at a station just beyond a switch would otherwise keep it until "stopped")
    //   beyond     a train held back at a switch (a fresh block) holds nothing farther along its own route than that switch, unless a car of its is
    //              on it or a throw of its own is in flight: "beyond", handed to the train waiting on it (the poll also takes no hold past a
    //              switch another train holds or wins ahead of it: "withheld")
    //   stopped    the holder has stood still StopSeconds and still wants it: "stopped"; the hold passes to the nearest train waiting on it
    //   priority   a train whose route enters the switch through its stem (a facing move) goes before one entering through a leg (a trailing
    //              move): the facing train takes the hold from a trailing holder that has no car on the switch and has not entered it, at once
    //              when the holder is moving and after YieldSeconds of standing when it is not ("priority", or "yield" when the poll hands it
    //              over to a facing train that is waiting); a trailing holder that has entered or stands on the switch, or is inside the switch's
    //              fouling distance, is never displaced, and a facing train farther than FarRelease along its route (its hold would go at the next poll) does not displace
    // A holder that is moving never loses a hold to a timeout; a ring of trains each waiting on the next is broken at the hold of the one
    // farthest from its switch (never one with a car on it).
    internal sealed class Reservations
    {
        internal const double StopSeconds = 120, BlockFresh = 5, PendingSeconds = 5;   // game seconds
        // The look-ahead of a hold taken by the poll (the planner throws a switch within 150 m, straight line, of either end of the train, and a
        // train's route to a switch can be much longer than that line, so reach is measured along the route): the next two switches of the route
        // within 300 m, twice the planner's own reach for the stopping distance of a slow freight. A hold farther than FarRelease is let go.
        internal const float Reach = 300f, FarRelease = 450f;
        internal const int AheadMax = 2;
        // Game seconds a stopped trailing holder keeps a switch from a facing train waiting for it (the yieldSeconds setting; 0 is at once).
        internal int YieldSeconds = Logic.DefaultYield;
        private const int RingMax = 8;

        internal sealed class Entry
        {
            internal string Switch, Holder;
            internal bool Thrown;            // the position the hold expects
            internal int Pending = -1;       // 0 or 1: the holder's own throw not yet seen; -1 none
            internal double PendingAt, Since, StoppedSince = -1;
            internal bool Entered;
            internal bool Throwing;          // the holder's own route throw is between its two prefixes (TrySetSwitch, then SetSwitchThrown)
            internal int ClearPolls;         // polls in a row that found the route past the switch and no car of the train on it
            internal object Route;           // the holder's route when last looked at (a different one is a replan)
        }

        // One train refused a switch. At is when it last asked (the block lives while it keeps asking, BlockFresh); Since is when this wait began (the same
        // waiter, holder and switch asked again within BlockFresh is the same wait); Ring is set by the poll while the wait is part of a closed ring it could not break.
        private sealed class Block { internal string Waiter, Holder, Switch; internal double At, Since; internal bool Yield, Ring; }

        // One wait, as the feed says it (Snapshot). Seconds: game seconds since the wait began; AskedAgo: since the train last asked. Why is one of the Why* words.
        internal struct Held
        {
            internal string Waiter, Holder, Switch, Why;
            internal double Seconds, AskedAgo;
        }
        internal const string WhySwitch = "switch", WhyYield = "yield", WhyRing = "ring";

        private readonly Dictionary<string, Entry> _by = new Dictionary<string, Entry>();
        private readonly Dictionary<string, Block> _blocks = new Dictionary<string, Block>();   // by waiter
        private readonly HashSet<string> _cool = new HashSet<string>();                         // stopped too long: no new hold from the poll until it moves
        private readonly List<Entry> _tmp = new List<Entry>();
        private readonly List<string> _tmpKeys = new List<string>();
        private readonly List<ReserveCandidate> _cands = new List<ReserveCandidate>();
        private readonly Dictionary<string, int> _best = new Dictionary<string, int>();
        private readonly List<Block> _ring = new List<Block>();
        private readonly Dictionary<string, ReserveCandidate> _refused = new Dictionary<string, ReserveCandidate>();   // train -> its first (nearest) switch another train has
        private readonly HashSet<string> _withheld = new HashSet<string>(), _seen = new HashSet<string>();   // "train|switch" the poll is not holding for it now (said once a spell)

        // name ("reserve", "release", "blocked", "handover", "deadlock", "throw"), switch, train, detail
        internal Action<string, string, string, string> Event;
        // waiter, holder: the waiter is held back by the holder's switch (the player should be told); holder null: the waiter is no longer waiting
        internal Action<string, string> Notice;
        // The notice is said when a wait starts or its kind changes (the holder named stays the first one until the wait ends), and cleared NoticeGrace after the wait seems to end by a hand-on (a hold that
        // passes back and forth between two trains each 3 s would pop it out and in, with the game's chime each time); a block that expires clears at once.
        internal const double NoticeGrace = 6;   // game seconds
        private readonly Dictionary<string, string> _told = new Dictionary<string, string>();    // waiter -> what its notice says now
        private readonly Dictionary<string, double> _clearAt = new Dictionary<string, double>(); // waiter -> when a hand-on's clear is due
        private readonly List<string> _due = new List<string>();

        internal int Count => _by.Count;
        internal string HolderOf(string sw) { Entry e; return _by.TryGetValue(sw, out e) ? e.Holder : null; }
        internal bool IsHeld(string sw) => _by.ContainsKey(sw);
        // The waiter is held back because the holder has priority (the holder's move is facing, the waiter's is not): the notice says so.
        internal bool YieldsTo(string waiter) { Block b; return _blocks.TryGetValue(waiter, out b) && b.Yield; }
        // Everything forgotten (a world load, the setting turned off, a stand-down). With a reason, every hold's end is said first, so a log never has a hold that just vanishes.
        internal void Clear(string why = null)
        {
            if (why != null && Event != null) foreach (Entry e in _by.Values) Say("release", e.Switch, e.Holder, why);
            if (Notice != null) foreach (string k in _told.Keys) Notice(k, null);
            _by.Clear(); _blocks.Clear(); _cool.Clear(); _told.Clear(); _clearAt.Clear(); _withheld.Clear();
        }
        internal IEnumerable<Entry> Entries => _by.Values;

        internal void Tell(string waiter, string holder, bool yield, double now, bool at_once = false)
        {
            if (Notice == null) return;
            if (holder != null)
            {
                _clearAt.Remove(waiter);
                string key = yield ? "y" : "n";   // The holder is not in the key; two engines of one train, or two trains, holding ahead would flip it twice a second (a notice, and its chime, each time)
                string was;
                if (_told.TryGetValue(waiter, out was) && was == key) return;
                _told[waiter] = key;
                Notice(waiter, holder);
            }
            else if (_told.ContainsKey(waiter))
            {
                if (at_once) { _told.Remove(waiter); _clearAt.Remove(waiter); Notice(waiter, null); }
                else if (!_clearAt.ContainsKey(waiter)) _clearAt[waiter] = now + NoticeGrace;
            }
        }

        private void FlushNotices(double now)
        {
            if (_clearAt.Count == 0) return;
            _due.Clear();
            foreach (KeyValuePair<string, double> kv in _clearAt) if (now >= kv.Value) _due.Add(kv.Key);
            for (int i = 0; i < _due.Count; i++) { _clearAt.Remove(_due[i]); _told.Remove(_due[i]); if (Notice != null) Notice(_due[i], null); }
        }

        private void Say(string name, string sw, string who, string detail) { Action<string, string, string, string> e = Event; if (e != null) e(name, sw, who, detail); }

        // The planner of `who` is about to put the switch in position wantThrown. True: let it. False: it is held by another train (holder
        // says which) and the throw is refused as if a car stood on it. claim: a throw for the route takes the hold (a restore after passing
        // does not). Another train's hold that expects the very position asked for is no obstacle.
        internal bool Request(IReserveWorld w, string sw, string who, bool wantThrown, double now, bool claim, out string holder)
        {
            holder = null;
            Entry e;
            if (_by.TryGetValue(sw, out e) && e.Holder != who && !Validate(w, e, now, false)) _by.TryGetValue(sw, out e);   // released: maybe handed on, so look again
            if (e != null)
            {
                if (e.Holder == who)
                {
                    if (!claim)
                    {
                        // SetSwitchThrown with no TrySetSwitch before it is the planner's restore after the train has passed: the holder is done with the
                        // switch, so the hold ends at once (a train close behind may need it the other way)
                        if (e.Throwing) e.Throwing = false;
                        else { Release(w, e, "passed", now, false); return true; }
                    }
                    else
                    {
                        // The holder throws its own switch (the log could not show it): said once a throw, for a position the switch is not in and no throw to it is in flight
                        // (a throw the game keeps refusing is asked again each second but is one line: its Pending stays until it lands or the asks stop)
                        if (!e.Throwing && e.Pending != (wantThrown ? 1 : 0) && wantThrown != w.IsThrown(sw)) Say("throw", sw, who, wantThrown ? "reversed" : "normal");
                        e.Throwing = true;
                    }
                    e.Pending = wantThrown ? 1 : 0; e.PendingAt = now; return true;
                }
                if (wantThrown == e.Thrown || (e.Pending >= 0 && wantThrown == (e.Pending == 1))) return true;
                if (claim && Priority(w, e, who, now))
                {
                    Release(w, e, "priority", now, false);
                    TakeOver(sw, who, w.IsThrown(sw), wantThrown ? 1 : 0, now, true);
                    return true;
                }
                holder = e.Holder;
                NoteBlock(w, who, e, now);
                return false;
            }
            if (claim)
            {
                e = new Entry { Switch = sw, Holder = who, Thrown = w.IsThrown(sw), Pending = wantThrown ? 1 : 0, PendingAt = now, Since = now, Throwing = true };
                _by[sw] = e;
                _cool.Remove(who);
                DropBlockAt(sw, who, now);
                Say("reserve", sw, who, "throw");
            }
            return true;
        }

        // The look-ahead of `waiter` meets the switch set against its path. True: another train holds it, so the look-ahead stops short of it.
        internal bool Blocked(IReserveWorld w, string sw, string waiter, double now, out string holder)
        {
            holder = null;
            Entry e;
            if (!_by.TryGetValue(sw, out e)) return false;
            if (e.Holder == waiter) return false;
            if (!Validate(w, e, now, false) && !(_by.TryGetValue(sw, out e) && e.Holder != waiter)) return false;   // released: handed on to another train, or not
            if (Priority(w, e, waiter, now))
            {
                Release(w, e, "priority", now, false);
                TakeOver(e.Switch, waiter, w.IsThrown(e.Switch), -1, now, false);
                return false;
            }
            holder = e.Holder;
            NoteBlock(w, waiter, e, now);
            return true;
        }

        // `who` (facing the switch) takes it from a trailing holder that may yield: no car on it, never entered it, no throw of its own in
        // flight, and not standing (or standing the YieldSeconds).
        // A train that was just let go for standing 2 minutes (cooled) takes nothing back this way until it has moved, or two stuck trains would pass a hold back and forth.
        // The cheap tests come first: the route walks and the fouling distance are the game's own calls.
        private bool Priority(IReserveWorld w, Entry e, string who, double now) =>
            !_cool.Contains(who) && MayYield(e, now) && w.Facing(who, e.Switch) && w.RouteDistance(who, e.Switch) <= FarRelease
            && !w.Facing(e.Holder, e.Switch) && w.FoulingClear(e.Holder, e.Switch);

        // (Entered is set by Validate, which runs on every ask just before this, from the same OnSwitch test: a car on the switch now counts.)
        private bool MayYield(Entry e, double now) =>
            !e.Entered && e.Pending < 0 && (e.StoppedSince < 0 || now - e.StoppedSince >= YieldSeconds);

        private void TakeOver(string sw, string who, bool thrown, int pending, double now, bool throwing)
        {
            _by[sw] = new Entry { Switch = sw, Holder = who, Thrown = thrown, Pending = pending, PendingAt = now, Since = now, Throwing = throwing };
            _cool.Remove(who);
            if (_blocks.Remove(who)) Tell(who, null, false, now);
            Say("reserve", sw, who, "priority");
        }

        // The waiter has just taken the switch it was blocked at (the poll's take, or its own throw): that wait is over, so its block goes (the notice with it). Left, a fresh block
        // at the switch the train now holds makes ReleaseBeyond let go of the holds farther on that the poll takes back the next second (seen in a debug log as release beyond and reserve set alternating each second).
        private void DropBlockAt(string sw, string who, double now)
        {
            Block b;
            if (_blocks.TryGetValue(who, out b) && b.Switch == sw) { _blocks.Remove(who); Tell(who, null, false, now); }
        }

        private void NoteBlock(IReserveWorld w, string waiter, Entry e, double now)
        {
            Block b;
            bool fresh = _blocks.TryGetValue(waiter, out b) && b.Holder == e.Holder && b.Switch == e.Switch && now - b.At <= BlockFresh;
            if (b == null) { b = new Block(); _blocks[waiter] = b; }
            b.Waiter = waiter; b.Holder = e.Holder; b.Switch = e.Switch; b.At = now;
            if (!fresh)
            {
                b.Since = now; b.Ring = false;
                b.Yield = w.Facing(e.Holder, e.Switch) && !w.Facing(waiter, e.Switch);   // once a spell, not on every ask (it walks both routes)
                Say("blocked", e.Switch, waiter, e.Holder);
            }
            Tell(waiter, e.Holder, b.Yield, now);
        }

        // The hold is still good? When not, it is released (and said) and false comes back. A route that is past the switch ends the hold only
        // in a poll, after ClearPolls polls in a row with no car of the train on it (one clear sample can be a gap in a long cut, and an ask comes
        // far oftener than a poll); gone, off, hand and a long stand end it on any ask.
        private bool Validate(IReserveWorld w, Entry e, double now, bool fromPoll)
        {
            string h = e.Holder, sw = e.Switch;
            e.Throwing = false;   // a poll or an ask from another train: the throw's two steps are long over
            bool pos = w.IsThrown(sw);
            if (e.Pending >= 0)
            {
                if (pos == (e.Pending == 1)) { e.Thrown = pos; e.Pending = -1; }
                else if (now - e.PendingAt > PendingSeconds) e.Pending = -1;
            }
            else if (pos != e.Thrown) { Release(w, e, "hand", now, false); return false; }
            if (!w.Exists(h)) { Release(w, e, "gone", now, false); return false; }
            if (!w.Active(h)) { Release(w, e, "off", now, false); return false; }
            bool stopped = w.Stopped(h);
            if (stopped) { if (e.StoppedSince < 0) e.StoppedSince = now; } else e.StoppedSince = -1;
            bool on = w.OnSwitch(h, sw);
            if (on) e.Entered = true;
            bool uses = w.Uses(h, sw);
            if (uses && e.Entered && w.Behind(h, sw)) uses = false;   // gone by it (the planner keeps its start step in use); with a car on it the branch below still holds
            object rt = w.Route(h);
            if (rt != null)
            {
                // A new route that needs the switch keeps the hold (the holder's next throw says which way, as any throw of its own); one that doesn't lets it go at once.
                if (fromPoll && !on && e.Route != null && !ReferenceEquals(rt, e.Route))
                {
                    if (!uses) { Release(w, e, "replan", now, false); return false; }
                    e.Entered = false;   // a new approach: a car's visit on the old route no longer counts
                }
                e.Route = rt;
            }
            if (!uses)
            {
                if (on) { e.ClearPolls = 0; return true; }
                if (!fromPoll) return true;
                if (++e.ClearPolls < Logic.ClearPolls) return true;
                Release(w, e, e.Entered ? "cleared" : "route", now, false);
                return false;
            }
            e.ClearPolls = 0;
            if (fromPoll && !on && w.RouteDistance(h, sw) > FarRelease) { Release(w, e, "far", now, false); return false; }
            if (FacingWaiter(w, e, now) && MayYield(e, now) && !w.Facing(h, sw) && w.FoulingClear(h, sw)) { Release(w, e, "yield", now, true); return false; }
            if (stopped && now - e.StoppedSince >= StopSeconds) { Release(w, e, "stopped", now, true); return false; }
            return true;
        }

        // A train that enters the switch through its stem is waiting on this hold (a fresh block).
        private bool FacingWaiter(IReserveWorld w, Entry e, double now)
        {
            foreach (Block b in _blocks.Values)
                if (b.Switch == e.Switch && b.Holder == e.Holder && now - b.At <= BlockFresh && !_cool.Contains(b.Waiter) && w.Exists(b.Waiter) && w.Active(b.Waiter) && w.Facing(b.Waiter, e.Switch) && w.RouteDistance(b.Waiter, e.Switch) <= FarRelease) return true;
            return false;
        }

        // Ends a hold. handOn: the hold goes to the train waiting on the switch whose move is facing, else the nearest (tie: the smaller id),
        // never to a free-for-all.
        private void Release(IReserveWorld w, Entry e, string why, double now, bool handOn)
        {
            _by.Remove(e.Switch);
            Say("release", e.Switch, e.Holder, why);   // the hold's end, said before anything is handed on
            if (why == "stopped" || why == "deadlock") _cool.Add(e.Holder);
            if (!handOn) return;
            string best = null; float bd = float.MaxValue; bool bf = false;
            foreach (Block b in _blocks.Values)
            {
                if (b.Switch != e.Switch || b.Holder != e.Holder || now - b.At > BlockFresh || !w.Exists(b.Waiter) || !w.Active(b.Waiter)) continue;
                bool f = w.Facing(b.Waiter, e.Switch);
                float d = w.Distance(b.Waiter, e.Switch);
                if (best == null || (f != bf ? f : d < bd || (d == bd && string.CompareOrdinal(b.Waiter, best) < 0))) { best = b.Waiter; bd = d; bf = f; }
            }
            if (best == null) return;
            _by[e.Switch] = new Entry { Switch = e.Switch, Holder = best, Thrown = w.IsThrown(e.Switch), Pending = -1, Since = now };
            _cool.Remove(best);
            _blocks.Remove(best);
            Tell(best, null, false, now);
            Say("handover", e.Switch, best, e.Holder);
        }

        // One poll: every hold re-checked, a ring of waiting trains broken, new holds for trains within reach of a switch their route needs.
        internal void Tick(IReserveWorld w, double now)
        {
            FlushNotices(now);
            _tmp.Clear();
            foreach (Entry e in _by.Values) _tmp.Add(e);
            for (int i = 0; i < _tmp.Count; i++) if (_by.ContainsKey(_tmp[i].Switch)) Validate(w, _tmp[i], now, true);
            _seen.Clear();
            _tmpKeys.Clear();
            foreach (KeyValuePair<string, Block> kv in _blocks) if (now - kv.Value.At > BlockFresh) _tmpKeys.Add(kv.Key);
            for (int i = 0; i < _tmpKeys.Count; i++) { _blocks.Remove(_tmpKeys[i]); Tell(_tmpKeys[i], null, false, now, true); }
            ReleaseBeyond(w, now);
            BreakRing(w, now);
            if (_cool.Count > 0)
            {
                _tmpKeys.Clear();
                foreach (string t in _cool) if (!w.Stopped(t)) _tmpKeys.Add(t);
                for (int i = 0; i < _tmpKeys.Count; i++) _cool.Remove(_tmpKeys[i]);
            }
            _cands.Clear(); _best.Clear(); _refused.Clear();
            w.Candidates(_cands);
            // A train is refused at the first switch of its route that another train holds: nothing farther along is taken for it (the planner's own
            // route loop stops at its first refusal). Orders run along the route, so the smallest refused order is that switch.
            for (int i = 0; i < _cands.Count; i++)
            {
                ReserveCandidate c = _cands[i];
                Entry he;
                if (_by.TryGetValue(c.Switch, out he) && he.Holder != c.Train) Refuse(c);
            }
            for (int i = 0; i < _cands.Count; i++)
            {
                ReserveCandidate c = _cands[i];
                if (c.Order >= AheadMax) continue;
                if (c.Dist > Reach || _by.ContainsKey(c.Switch) || _cool.Contains(c.Train) || !w.Active(c.Train)) continue;
                ReserveCandidate cut;
                if (_refused.TryGetValue(c.Train, out cut) && c.Order > cut.Order) { Withhold(c, cut.Switch); continue; }
                // A train standing still that no hold is keeping back (a dwell at a station, a stop for work) is not throwing anything, so it takes
                // nothing here; its own throw, when it starts, takes the hold. A moving train beats a standing one before distance.
                bool standing = w.Stopped(c.Train);
                Block bk;
                if (standing && !(_blocks.TryGetValue(c.Train, out bk) && now - bk.At <= BlockFresh)) continue;
                int j;
                if (!_best.TryGetValue(c.Switch, out j)) { _best[c.Switch] = i; continue; }
                ReserveCandidate o = _cands[j];
                bool oStanding = w.Stopped(o.Train);
                if (c.Facing != o.Facing ? c.Facing : standing != oStanding ? !standing : (c.Dist < o.Dist || (c.Dist == o.Dist && string.CompareOrdinal(c.Train, o.Train) < 0))) _best[c.Switch] = i;
            }
            // A train that lost its nearer switch to another train in this very poll takes nothing farther either.
            for (int i = 0; i < _cands.Count; i++)
            {
                ReserveCandidate c = _cands[i];
                int wi;
                if (_best.TryGetValue(c.Switch, out wi) && _cands[wi].Train != c.Train) Refuse(c);
            }
            foreach (KeyValuePair<string, int> kv in _best)
            {
                ReserveCandidate c = _cands[kv.Value];
                ReserveCandidate lost;
                if (_refused.TryGetValue(c.Train, out lost) && c.Order > lost.Order) { Withhold(c, lost.Switch); continue; }
                _by[c.Switch] = new Entry { Switch = c.Switch, Holder = c.Train, Thrown = w.IsThrown(c.Switch), Pending = -1, Since = now };
                DropBlockAt(c.Switch, c.Train, now);
                Say("reserve", c.Switch, c.Train, "set");
            }
            if (_withheld.Count > 0)   // a withheld pair that is not withheld now is a new spell next time
            {
                _tmpKeys.Clear();
                foreach (string k in _withheld) if (!_seen.Contains(k)) _tmpKeys.Add(k);
                for (int i = 0; i < _tmpKeys.Count; i++) _withheld.Remove(_tmpKeys[i]);
            }
        }

        private void Refuse(ReserveCandidate c)
        {
            ReserveCandidate o;
            if (!_refused.TryGetValue(c.Train, out o) || c.Order < o.Order) _refused[c.Train] = c;
        }

        // The poll takes no hold for the train at `c`: it is refused at `at`, nearer along its route. Said once while that lasts.
        private void Withhold(ReserveCandidate c, string at)
        {
            string key = c.Train + "|" + c.Switch;
            _seen.Add(key);
            if (_withheld.Add(key)) Say("withheld", c.Switch, c.Train, at);
        }

        // A train held back at a switch (a fresh block) holds nothing farther along its own route than that switch. A hold it already has there (taken by the
        // poll before the block began) is let go and passes to a train waiting on it; never one with a car of the train on the switch, one the train has entered,
        // or one with a throw of its own in flight. Distances are along the route (the train's look-ahead can be blocked far off while it takes the switches
        // right in front of it: those are nearer than the block and stay).
        private void ReleaseBeyond(IReserveWorld w, double now)
        {
            if (_blocks.Count == 0 || _by.Count == 0) return;
            _tmp.Clear();
            foreach (Block b in _blocks.Values)
            {
                Entry bh;
                if (_by.TryGetValue(b.Switch, out bh) && bh.Holder == b.Waiter) continue;   // the waiter holds the switch it was blocked at: that wait is over, nothing beyond it is beyond a refusal
                float at = w.RouteDistance(b.Waiter, b.Switch);   // (a stale block is already gone: Tick removes it just before)
                if (at < 0f) continue;
                foreach (Entry e in _by.Values)
                {
                    if (e.Holder != b.Waiter || e.Switch == b.Switch || e.Entered || e.Pending >= 0 || _tmp.Contains(e)) continue;   // Entered: Validate has just run, so a car on the switch is in it
                    if (w.RouteDistance(b.Waiter, e.Switch) > at) _tmp.Add(e);
                }
            }
            for (int i = 0; i < _tmp.Count; i++) if (_by.ContainsKey(_tmp[i].Switch)) Release(w, _tmp[i], "beyond", now, true);
            _tmp.Clear();
        }

        // The waits Switch Machine is holding right now, for the feed: every block whose train asked within BlockFresh (the book's own rule; the poll
        // drops the rest). Game free and read only: it changes nothing, and `into` is the caller's list (cleared first, so a kept list allocates nothing once grown).
        // Rows come in the waiters' order so two reads of one book agree.
        internal void Snapshot(double now, List<Held> into)
        {
            into.Clear();
            foreach (Block b in _blocks.Values)
            {
                double ago = now - b.At;
                if (ago > BlockFresh) continue;
                if (ago < 0) ago = 0;
                double secs = now - b.Since;
                if (secs < 0) secs = 0;
                Held h = new Held { Waiter = b.Waiter, Holder = b.Holder, Switch = b.Switch, Why = b.Ring ? WhyRing : b.Yield ? WhyYield : WhySwitch, Seconds = secs, AskedAgo = ago };
                int i = into.Count;
                into.Add(h);
                while (i > 0 && string.CompareOrdinal(into[i - 1].Waiter, h.Waiter) > 0) { into[i] = into[i - 1]; i--; }
                into[i] = h;
            }
        }

        // A ring: waiter A is blocked by holder B, B (as a waiter) by C, ... and back to A. The hold of the holder farthest from its switch (the
        // youngest on a tie) is let go to the train waiting on it; no hold is taken from a train with a car on its switch. (If the trains' own cars foul each other's switches that is the game's deadlock; the hold
        // is let go all the same, and the log says so.)
        private void BreakRing(IReserveWorld w, double now)
        {
            foreach (Block b in _blocks.Values) b.Ring = false;   // set again below for a ring that cannot be broken, once a poll
            if (_blocks.Count < 2) return;
            foreach (Block start in _blocks.Values)
            {
                _ring.Clear();
                Block cur = start;
                bool closed = false;
                for (int n = 0; n < RingMax && cur != null; n++)
                {
                    _ring.Add(cur);
                    Block next;
                    if (!_blocks.TryGetValue(cur.Holder, out next)) { cur = null; break; }
                    if (next == start) { closed = true; break; }
                    cur = next;
                }
                if (!closed) continue;
                Block victim = null; Entry ve = null; float vd = 0; bool vf = false, breakable = true;
                for (int i = 0; i < _ring.Count; i++)
                {
                    Block b = _ring[i];
                    Entry e;
                    if (!_by.TryGetValue(b.Switch, out e) || e.Holder != b.Holder) { breakable = false; break; }
                    if (w.OnSwitch(b.Holder, b.Switch)) { breakable = false; break; }
                    float d = w.Distance(b.Holder, b.Switch);
                    bool f = w.Facing(b.Holder, b.Switch);   // a trailing holder yields before a facing one
                    if (victim == null || (vf && !f) || (vf == f && (d > vd || (d == vd && (e.Since > ve.Since || (e.Since == ve.Since && string.CompareOrdinal(e.Holder, ve.Holder) > 0)))))) { victim = b; ve = e; vd = d; vf = f; }
                }
                if (!breakable || victim == null)
                {
                    // A closed ring of real holds that cannot be broken (a car on a switch of it) lasts for ever: its members are told apart for the feed. Nothing about
                    // who gets which switch changes.
                    bool real = true;
                    for (int i = 0; i < _ring.Count; i++) { Entry re; if (!_by.TryGetValue(_ring[i].Switch, out re) || re.Holder != _ring[i].Holder) real = false; }
                    if (real) for (int i = 0; i < _ring.Count; i++) _ring[i].Ring = true;
                    continue;
                }
                Say("deadlock", victim.Switch, victim.Holder, victim.Waiter);
                Release(w, ve, "deadlock", now, true);
                return;   // the others see the new state at the next poll
            }
        }
    }
}
