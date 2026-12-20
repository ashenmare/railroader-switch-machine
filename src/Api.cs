using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SwitchMachine
{
    // Switch Machine's public feed, in the ashenmare feed shape (as Patient Passengers' Api): other mods read it by reflection or through the shared
    // list (ModFeeds.cs), so none depends on another. It says which Auto Engineer trains Switch Machine is holding back right now, so a mod that watches
    // for stuck trains (Conductor) can tell a train waiting its turn from one that is stuck. FEEDS.md, shipped in the zip, has the full schema.
    //  - Version (const int): the schema version. Within a version fields are only added; a rename, retype or removal raises it.
    //  - Feed (const string): the stable feed id, "switch-machine".
    //  - Read(): plain BCL data only (Dictionary<string, object>, List<object>, string, int, long, double, bool, null); "api" and "feed" are always at the top.
    // Call it on Unity's main thread (a call from any other thread gets the error answer and touches nothing). Never throws: anything wrong is logged once and
    // answered with { "api": 1, "feed": "switch-machine", "error": "..." }. Read only: it changes nothing. It is worked out only when called (no timer, no
    // Update, no Harmony patch of its own) from the reservation's book as it stands.
    //
    // The class-load rule (a class-load rule for mods that load in several game versions): Read names only the BCL, PathClean and this class's own methods. Every step that reaches Main, FeedReader or the game
    // is a NoInlining method declared here (Refusal, ReadFeed, Failed), so a class that cannot load fails inside Read's try.
    public static class Api
    {
        public const int Version = 1;
        public const string Feed = "switch-machine";

        public static object Read()
        {
            try
            {
                string refused = Refusal();
                return refused != null ? Answer(refused) : ReadFeed();
            }
            catch (Exception e)
            {
                string text = "unknown", full = null;
                try { text = PathClean.CleanText(e.Message); } catch (Exception) { }
                try { full = PathClean.CleanText(e.ToString(), 4000); } catch (Exception) { }
                try { Failed(full ?? text); } catch (Exception) { }
                try { return Answer(text); }
                catch (Exception) { return null; }
            }
        }

        private static Dictionary<string, object> Answer(string error) =>
            new Dictionary<string, object>(3) { ["api"] = Version, ["feed"] = Feed, ["error"] = error ?? "unknown" };

        // Why this call can't be answered, or null. Main's statics only: nothing of the game.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Refusal()
        {
            if (Main.MainThreadId == -1) return "Switch Machine isn't loaded";
            if (Thread.CurrentThread.ManagedThreadId != Main.MainThreadId) return "call it on the game's main thread";
            return null;
        }

        // The trampoline: FeedReader's class (and the game types behind it) is loaded when this is compiled, inside Read's try.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object ReadFeed() => FeedReader.Build();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Failed(string cleaned) =>
            Main.LogOnce("feed", "Switch Machine: the feed couldn't answer: " + cleaned);   // already through PathClean
    }
}
