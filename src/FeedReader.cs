using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SwitchMachine
{
    // Builds the feed's answer (Api.Read) from the reservation's book. Only Api.ReadFeed reaches this class, inside a try. Host only: the book exists only
    // on the host (AeReserve), so on a client the answer says host false and holds nothing. Worked out when called, changes nothing.
    internal static class FeedReader
    {
        // the rows' scratch list, kept between calls (cleared and refilled, never grown past the number of waiting trains)
        private static readonly List<Reservations.Held> Rows = new List<Reservations.Held>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static object Build()
        {
            bool host = Machine.IsHost();
            bool reserving = host && Live.ReserveOn;
            double now = Machine.NowSeconds();
            if (double.IsNaN(now) || double.IsInfinity(now)) throw new InvalidOperationException("the game clock isn't a number");
            var held = new List<object>();
            if (reserving)
            {
                AeReserve.Book.Snapshot(now, Rows);
                for (int i = 0; i < Rows.Count; i++)
                {
                    Reservations.Held h = Rows[i];
                    held.Add(new Dictionary<string, object>(6)
                    {
                        ["engineId"] = h.Waiter,
                        ["why"] = h.Why,
                        ["holderId"] = h.Holder,
                        ["switchId"] = h.Switch,
                        ["seconds"] = h.Seconds,
                        ["askedAgo"] = h.AskedAgo,
                    });
                }
                Rows.Clear();
            }
            return new Dictionary<string, object>(7)
            {
                ["api"] = Api.Version,
                ["feed"] = Api.Feed,
                ["version"] = Main.Version,
                ["host"] = host,
                ["reserving"] = reserving,
                ["now"] = now,
                ["held"] = held,
            };
        }
    }
}
