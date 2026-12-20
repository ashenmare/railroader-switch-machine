using System;
using System.Collections.Generic;

namespace SwitchMachine
{
    // The decision about re-planning, game-free: which trains get one fresh route when a switch is let go. The game side (Passing.cs, class Replan) says what it saw,
    // and carries out the update.
    //   Planned(train, round) a new route list was seen for the train; `round` is the switches that plan went round: held at that moment by a train whose cars were on the route the game
    //                         finds with no cars in the way, on that route, and not on the route taken (Logic.WentRound). Null: none
    //   Queue(switch, why)    the reservation let a switch go; only a hold that ended because a train crossed it counts (Logic.ReplanReason), the rest are not a way going free
    //   Run(now, trains, heldByOther, fire, skipped)  once a poll: each queued switch that no OTHER train holds now (the train itself may have taken it again at once) is looked at for every train whose set has it; a train not updated for
    //                         Logic.ReplanCooldown game seconds is fired once and the switch leaves its set, one that is cooling is skipped and keeps it
    // The set is replaced by the next Planned, which is what stops an update from feeding itself: the new route is seen a poll later, with the switches held then.
    internal sealed class ReplanTracker
    {
        private readonly Dictionary<string, HashSet<string>> _near = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<string, double> _last = new Dictionary<string, double>();
        private readonly List<string> _released = new List<string>();
        internal const int QueueMax = 32;

        internal int Pending => _released.Count;
        internal void Clear() { _near.Clear(); _last.Clear(); _released.Clear(); }
        internal void Planned(string train, HashSet<string> round) { if (round == null || round.Count == 0) _near.Remove(train); else _near[train] = round; }
        internal void Gone(string train) { _near.Remove(train); }
        internal bool Knows(string train) => _near.ContainsKey(train);   // the train has a switch it went round
        internal void Drop() { _released.Clear(); }

        internal bool Queue(string sw, string why)
        {
            if (!Logic.ReplanReason(why) || _released.Count >= QueueMax || _released.Contains(sw)) return false;
            _released.Add(sw);
            return true;
        }

        // Returns how many trains were fired.
        internal int Run(double now, IList<string> trains, Func<string, string, bool> heldByOther, Action<string, string> fire, Action<string, string> skipped)
        {
            int fired = 0;
            for (int r = 0; r < _released.Count; r++)
            {
                string sw = _released[r];
                for (int t = 0; t < trains.Count; t++)
                {
                    string id = trains[t];
                    HashSet<string> near;
                    if (!_near.TryGetValue(id, out near) || !near.Contains(sw)) continue;
                    if (heldByOther(sw, id)) continue;   // handed on to another train, or taken by one: not free for this train (it may have taken it itself, 0.3 s after the release in a debug log)
                    double last;
                    if (!_last.TryGetValue(id, out last)) last = -1;
                    if (!Logic.ReplanDue(now, last)) { if (skipped != null) skipped(id, sw); continue; }
                    near.Remove(sw);
                    _last[id] = now;
                    fire(id, sw);
                    fired++;
                }
            }
            _released.Clear();
            return fired;
        }
    }
}
