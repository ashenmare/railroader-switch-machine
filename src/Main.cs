using System.Collections.Generic;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Railroader.Modding;
using UI.Builder;
using UI.Extensions;


namespace SwitchMachine
{
    // settings.json beside the dll, also edited in game (Preferences > Mods, SettingsSection held by SettingsUi).
    internal sealed class Settings
    {
        // Master switch. Off: no menu, no tooltip line, no returns (the homes stay in their files).
        public bool enabled = Logic.DefaultEnabled;
        // A switch away from home that a car has passed over goes home once no car is on it.
        public bool returnWhenClear = Logic.DefaultClear;
        // Game minutes away before it goes home on its own; 0 is off.
        public int returnAfterMinutes = Logic.DefaultMinutes;
        // One Auto Engineer train at a time throws a switch (the throw path is patched only while this is on).
        public bool reserveSwitches = Logic.DefaultReserve;
        // The Auto Engineer's route search stops charging for a switch that has to be thrown (a postfix on the price list; on while the reservation is).
        public bool lineSwitches = Logic.DefaultLines;
        // An Auto Engineer train waits for a passing Auto Engineer cut instead of routing round it (the search's own price for such cars becomes passingWaitCost).
        public bool waitForPassing = Logic.DefaultWait;
        public int passingWaitCost = Logic.DefaultWaitCost;
        // The waypoint pick counts a car standing on a switch the route must throw as a car on the route.
        public bool avoidFouled = Logic.DefaultFouled;
        // When a switch is let go after a train has crossed it, a train that planned round it gets one fresh route.
        public bool replanOnRelease = Logic.DefaultReplan;
        // Seconds a stopped train holding a switch from a leg keeps it from a train coming off the stem (the single-track side); 0 is at once.
        public int yieldSeconds = Logic.DefaultYield;
        // The home of a switch that has none of its own, "None" or "Normal" (live; nothing is written to the homes file for it).
        public string defaultHome = Logic.DefaultHomeText(Logic.DefaultHomeShipped);
        // The shared debug log's switch (DebugLog): one switch for every ashenmare mod, so this is only this mod's copy of it.
        public bool debugLog = false;
    }

    // Railroader 0.6 entry point: the home menu and tooltip (Hooks) and the return poll (Machine).
    //
    // The class-load rule: Mono loads every class a method names when it compiles that method, before the
    // method's own try runs, so the lifecycle methods name only the BCL, Harmony and the loader's types and this mod's
    // game-free Settings, Logic, Live and HomeBook. Hooks, Machine, AeClaims and SettingsUi (the game's types) are reached only through
    // the NoInlining helpers below, each called inside a try. An offline test checks it with Railroader.dll unloadable.
    // Checked at load: Railroader.Modding's IModEntryPoint, IWorldLifecycle, IModContext (ModDirectory, Log) and IModLogger, as other
    // mods use them (OnModLoad at boot, OnWorldLoad after the restore, unloads in reverse order).
    public sealed class Main : IModEntryPoint, IWorldLifecycle
    {
        internal const string Version = "1.3.6";
        internal const string Id = "switch-machine";   // the debug log's name for this mod
        private const string HarmonyId = "ashenmare.switch-machine";
        private const string StandKey = "stand";   // the stand's two patches, latched once per process (PatchOnce)
        private const string Name = "Switch Machine";
        internal static IModLogger Log;
        internal static Settings Settings = new Settings();
        private static Harmony _harmony;
        private static string _settingsPath;
        private static bool _ready;   // the patches are in: the world callbacks may run
        // For the feed (Api.Read). Statics survive a mod-set change, so both are set afresh in OnModLoad. MainThreadId: the feed answers only on the
        // thread that loaded the mod (Unity's main thread). Logged: what the feed has already said to the game's log (once each).
        internal static int MainThreadId = -1;
        private static readonly HashSet<string> Logged = new HashSet<string>();
        internal static void LogOnce(string key, string text) { if (Logged.Add(key)) Log?.Warning(text); }

        public void OnModLoad(IModContext context)
        {
            // Assemblies never unload and statics survive a disable/enable: reset everything here. The hooks of an earlier load stay in the game and do nothing until
            // this load is through (Live.Up false).
            Live.Reset();   // first: the master gate off
            MainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;   // first: the feed answers (reserving false) whatever else fails below
            Logged.Clear();
            Log = context.Log;
            _ready = false;
            string settingsPath = Path.Combine(context.ModDirectory, "settings.json");
            _settingsPath = settingsPath;
            Settings = LoadSettings(settingsPath);
            try { StartDebug(); } catch (Exception) { }
            // The feed goes on the shared list (ModFeeds) so any mod can find and read it. ModFeeds and Api name no game type, so this is safe here; a refusal
            // (another mod holds the id) is one log line. Before anything that can return early: the feed then says reserving false.
            try { if (!PublishFeed()) Log.Warning(Name + ": another mod already publishes the feed id \"" + Api.Feed + "\", so this one isn't listed"); }
            catch (Exception) { }
            _harmony = new Harmony(HarmonyId);   // nothing is ever unpatched: every group goes on once per game process, behind PatchOnce
            string missing;
            try { missing = ResolveGame(); }
            catch (Exception e)
            {
                Log.Warning(Name + " isn't available on this game version (" + PathClean.CleanText(e.ToString(), 4000) + "); it does nothing.");
                return;
            }
            if (missing != null)
            {
                Log.Warning(Name + " isn't available on this game version (not found: " + missing + "); it does nothing.");
                return;
            }
            try { InitMachine(context.ModDirectory); }
            catch (Exception e)
            {
                Log.Warning(Name + " isn't available on this game version (" + PathClean.CleanText(e.ToString(), 4000) + "); it does nothing.");
                return;
            }
            // The Auto Engineer's routes are read from private fields. If they don't bind the mod still works, and holds a switch
            // while any train is running a waypoint move (AeClaims says why): one line.
            try
            {
                string aeMissing = BindAe();
                if (aeMissing != null)
                    Log.Warning(Name + ": can't read the Auto Engineer's routes (not found: " + aeMissing + "); a switch stays put while any train runs a waypoint move.");
            }
            catch (Exception e)
            {
                Log.Warning(Name + ": can't read the Auto Engineer's routes (" + PathClean.CleanText(e.Message) + "); a switch stays put while any train runs a waypoint move.");
            }
            string held;
            if (PatchOnce.Begin(StandKey, out held, HarmonyId))
            {
                try { PatchGame(_harmony); PatchOnce.Done(StandKey, HarmonyId); }
                catch (Exception e)
                {
                    PatchOnce.Failed(StandKey, HarmonyId);   // what went on stays, inert (Live.Up stays false) until the game restarts
                    Log.Warning(Name + " isn't available on this game version (the hooks wouldn't go on: "
                                + PathClean.CleanText(e.ToString(), 4000) + "); it does nothing.");
                    return;
                }
            }
            else if (held != null)
            {
                Log.Warning(Name + " isn't available (" + held + "); it does nothing.");
                return;
            }
            _ready = true;
            Live.SetUp(true);
            Live.SetSettings(Settings.enabled, Settings.returnWhenClear, Settings.returnAfterMinutes, Settings.reserveSwitches);   // the saved choices, at load
            Live.SetYield(Settings.yieldSeconds);   // the saved choice, at load
            Live.SetDefaultHome(Logic.ParseDefaultHome(Settings.defaultHome));   // the saved choice, at load
            Live.SetLines(Settings.lineSwitches);   // the saved choice, at load
            Live.SetPassing(Settings.waitForPassing, Settings.passingWaitCost, Settings.avoidFouled, Settings.replanOnRelease);   // the saved choices, at load
            try { SyncReserve(true); }
            catch (Exception e)
            {
                Log.Warning(Name + ": switch reservation isn't available on this game version (" + PathClean.CleanText(e.Message) + "); the Auto Engineer throws switches as the game does.");
            }
            Log.Info(Name + " " + Version + " loaded: " + (Live.Enabled ? "on" : "off") + ", return when clear " + (Live.Clear ? "on" : "off")
                     + ", return after " + Live.Minutes + " minutes, reserve switches " + (Live.Reserve ? "on" : "off") + " (the host's copy acts)");
            try { if (DebugLog.On) LogSettings("load"); } catch (Exception) { }
            try { StartSettings(_harmony, settingsPath); }
            catch (Exception e)
            {
                StopSettings();
                Log.Warning(Name + ": the settings aren't in Preferences > Mods on this game version (the mod works without them): "
                            + PathClean.CleanText(e.Message));
            }
        }

        // The off state first, so the hooks are inert from here; then the work stops. No hook is taken off.
        public void OnModUnload()
        {
            // First, naming only the BCL and the feed list: the assembly stays loaded after the mod is turned off, so a reader still holding Read hears "isn't loaded".
            Live.Reset();   // the master gate and every feature flag off first: from here every hook is inert (the game's own answers) and stays so until the game restarts
            _ready = false;
            MainThreadId = -1;
            try { ModFeeds.Withdraw(Api.Feed); } catch (Exception) { }
            try { DebugLog.Forget(Id); } catch (Exception) { }
            try { StopMachine(); } catch (Exception) { }
            StopSettings();
            try { ResetReserve(); } catch (Exception) { }
            _harmony = null;   // no hook is taken off: they stay, inert, until the game restarts
            try { Log?.Info(Name + ": switched off; its hooks stay in the game, doing nothing, until the game restarts"); } catch (Exception) { }
        }

        // After the save is restored: the host starts its poll; a client does nothing.
        public void OnWorldLoad()
        {
            if (!_ready) return;
            try { StartMachine(); }
            catch (Exception e)
            {
                Log?.Warning(Name + ": couldn't start in this world, so switches are left as they are: " + PathClean.CleanText(e.Message));
            }
        }

        public void OnWorldUnload()
        {
            try { StopMachine(); } catch (Exception) { }
        }

        // The feed's entry on the shared list: Api.Read, with a line per top-level key (FEEDS.md has the full schema).
        private static bool PublishFeed()
        {
            var fields = new Dictionary<string, string>
            {
                // feed-fields begin
                { "version", "the mod's version" },
                { "host", "this machine runs the reservation book (only the host does); false on a client, where held is empty" },
                { "reserving", "the Auto Engineer reservation is on and live here; false when it is off, stood down or this machine is a client, and then held is empty" },
                { "now", "the game clock now, game seconds, the clock seconds and askedAgo are measured on" },
                { "held", "one row for each train Switch Machine is holding right now: engineId, why (switch, yield or ring), holderId, switchId, seconds, askedAgo" },
                // feed-fields end
            };
            return ModFeeds.Publish(Api.Feed, Api.Read, Name, Name, Version, Api.Version, fields);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ResolveGame() => Hooks.Resolve();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string BindAe() => AeClaims.Bind();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PatchGame(Harmony harmony) => Hooks.Patch(harmony);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InitMachine(string modDir) =>
            Machine.Init(modDir, m => Log?.Warning(Name + ": " + m));
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ResolveReserve() => AeReserve.Resolve();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyReserve(Harmony harmony, bool want) => AeReserve.Sync(harmony, want);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ResetReserve() => AeReserve.Unloaded();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WireReserve() => AeReserve.Warn = m => Log?.Warning(Name + ": " + m);

        // The throw-path patches follow the setting: resolved once at load (a missing member means no reservation and one log line),
        // on while the setting and the master switch are on, off when either is turned off.
        private static void SyncReserve(bool atLoad)
        {
            Harmony h = _harmony;
            if (h == null) return;
            bool want = Settings.enabled && Settings.reserveSwitches;
            if (atLoad)
            {
                WireReserve();
                string absent = ResolveReserve();
                if (absent != null)
                {
                    Log.Warning(Name + ": switch reservation isn't available on this game version (not found: " + absent + "); the Auto Engineer throws switches as the game does.");
                    return;
                }
            }
            ApplyReserve(h, want);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyDefaultHome()
        {
            int was = Live.DefaultHome, now = Logic.ParseDefaultHome(Settings.defaultHome);
            Live.SetDefaultHome(now);
            if (was == now) return;
            try { NoteDefaultHome(was, now); } catch (Exception e) { Log?.Warning(Name + ": couldn't note the default home change (" + PathClean.CleanText(e.Message) + ")"); }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteDefaultHome(int was, int now) => Machine.DefaultChanged(was, now);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartMachine() => Machine.Start();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopMachine() => Machine.Stop();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartSettings(Harmony harmony, string settingsPath) => SettingsUi.Start(harmony, settingsPath);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopSettingsNow() => SettingsUi.Stop();

        private static void StopSettings()
        {
            try { StopSettingsNow(); } catch (Exception) { }
        }

        // After a save in Preferences > Mods: the same read as at load, from the file just written.
        internal static void Applied(JObject saved)
        {
            if (!_ready) return;   // the patches aren't in: the settings are ignored
            Settings = saved.ToObject<Settings>() ?? new Settings();
            Live.SetSettings(Settings.enabled, Settings.returnWhenClear, Settings.returnAfterMinutes, Settings.reserveSwitches);   // a save in Preferences
            Live.SetYield(Settings.yieldSeconds);   // a save in Preferences
            ApplyDefaultHome();   // a save in Preferences: live, the next poll acts on it
            Live.SetLines(Settings.lineSwitches);   // a save in Preferences
            Live.SetPassing(Settings.waitForPassing, Settings.passingWaitCost, Settings.avoidFouled, Settings.replanOnRelease);   // a save in Preferences
            // The row is a mirror of the shared debug switch (settings template Revision 11, Mirror): it shows the live switch, Save writes its key only when the player changed it
            // here, and this callback is given the live value when it was left alone. So a value that differs from the switch is the player's change, made just now.
            try
            {
                if (!saved.TryGetValue("debugLog", StringComparison.OrdinalIgnoreCase, out _)) Settings.debugLog = DebugLog.On;
                else if (Settings.debugLog != DebugLog.On) DebugLog.Set(Settings.debugLog);
            }
            catch (Exception) { }
            try { SyncReserve(false); }
            catch (Exception e) { Log?.Warning(Name + ": couldn't change the switch reservation (" + PathClean.CleanText(e.Message) + ")"); }
            Log?.Info(Name + ": settings saved; " + (Live.Enabled ? "on" : "off") + ", return when clear " + (Live.Clear ? "on" : "off")
                      + ", return after " + Live.Minutes + " minutes, reserve switches " + (Live.Reserve ? "on" : "off"));
            try { if (DebugLog.On) LogSettings("settings"); } catch (Exception) { }
        }

        // The shared debug log (DebugLog). The switch itself is shared; the row in this mod's settings is a copy of it, so at load the
        // copy is made to match, and whenever any mod changes the switch every loaded mod's copy follows.
        private static void StartDebug()
        {
            System.Version v = typeof(Main).Assembly.GetName().Version;
            DebugLog.Init(Id, v == null ? "" : v.Major + "." + v.Minor + "." + v.Build);
            if (Settings.debugLog != DebugLog.On) { Settings.debugLog = DebugLog.On; MirrorDebug(DebugLog.On); }
            DebugLog.OnChanged(Id, on => { Settings.debugLog = on; MirrorDebug(on); });
        }

        // Writes the switch into this mod's settings.json when the file's own value differs, keeping every other key. A file that can't be read is left alone.
        private static void MirrorDebug(bool on)
        {
            try
            {
                if (_settingsPath == null || !File.Exists(_settingsPath)) return;
                JObject o = JObject.Parse(File.ReadAllText(_settingsPath));
                if (o.TryGetValue("debugLog", StringComparison.OrdinalIgnoreCase, out JToken t) && t.Type == JTokenType.Boolean && (bool)t == on) return;
                o["debugLog"] = on;
                string tmp = _settingsPath + ".tmp";
                File.WriteAllText(tmp, o.ToString(Formatting.Indented));
                File.Replace(tmp, _settingsPath, null);
            }
            catch (Exception e) { Log?.Warning(Name + ": couldn't update the debug log row in settings.json: " + PathClean.CleanText(e.Message)); }
        }

        // Every setting the decisions depend on, so a log can be read against the numbers it ran on.
        internal static void LogSettings(string name) =>
            DebugLog.Event(Id, name, "enabled", Settings.enabled, "returnWhenClear", Settings.returnWhenClear, "returnAfterMinutes", Settings.returnAfterMinutes,
                "reserveSwitches", Settings.reserveSwitches, "yieldSeconds", Settings.yieldSeconds, "lineSwitches", Settings.lineSwitches,
                "waitForPassing", Settings.waitForPassing, "passingWaitCost", Settings.passingWaitCost, "avoidFouled", Settings.avoidFouled, "replanOnRelease", Settings.replanOnRelease,
                "defaultHome", Logic.DefaultHomeText(Live.DefaultHome).ToLowerInvariant());

        // Mono puts the file's whole path, and so the player's account name, into an IO exception's message, and Player.log
        // goes with bug reports: the logs below take it through PathClean.
        private static Settings LoadSettings(string path)
        {
            try
            {
                if (File.Exists(path)) return JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path)) ?? new Settings();
            }
            catch (Exception e) { Log?.Warning(Name + ": couldn't read settings.json, using the defaults: " + PathClean.CleanText(e.Message)); return new Settings(); }
            // No file yet: write one with the defaults. Never in the zip, so an update can't overwrite someone's choice;
            // an existing file (even an unreadable one) is never touched.
            Settings d = new Settings();
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(d, Formatting.Indented));
                File.Move(tmp, path);
            }
            catch (Exception e)
            {
                Log?.Warning(Name + ": couldn't write a default settings.json (the defaults apply anyway): " + PathClean.CleanText(e.Message));
                try { File.Delete(path + ".tmp"); } catch (Exception) { }
            }
            return d;
        }
    }

    // Everything typed by SettingsSection (and so by the game's UI) lives here, off Main, behind NoInlining methods called
    // inside a try, so a game update that breaks the section can't take the mod with it (the house pattern).
    internal static class SettingsUi
    {
        private static object _section;   // a SettingsSection

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Start(Harmony harmony, string settingsPath)
        {
            Stop();
            var fields = new List<SettingField>
            {
                SettingField.Bool(Logic.EnabledKey, "Enabled", Logic.DefaultEnabled, true, null),
                SettingField.Bool(Logic.ClearKey, "Return once a train has cleared it", Logic.DefaultClear, true, "A switch goes home once a car has crossed it and none is on it."),
                SettingField.Int(Logic.MinutesKey, "Return after N minutes away", Logic.DefaultMinutes, 0, Logic.MaxMinutes, 5, true, "Game minutes. 0 is off."),
                SettingField.Choice(Logic.DefaultHomeKey, "Home for switches with none", Logic.DefaultHomeOptions, Logic.DefaultHomeShipped, true, "Normal sends every switch that has no home of its own back to normal, like a switch with Home Normal."),
                SettingField.Bool(Logic.ReserveKey, "Reserve switches for the Auto Engineer", Logic.DefaultReserve, true, "One train at a time throws a switch."),
                SettingField.Bool(Logic.LinesKey, "Auto Engineer lines switches", Logic.DefaultLines, true, "Routes no longer avoid a switch that needs throwing. Needs Reserve switches on."),
                SettingField.Bool(Logic.WaitKey, "Wait for a passing Auto Engineer train", Logic.DefaultWait, true, "Don't route round a cut that is moving. Needs Reserve switches on."),
                SettingField.Int(Logic.WaitCostKey, "Wait for a passing train costs N meters", Logic.DefaultWaitCost, 0, Logic.MaxWaitCost, 10, true, "The Auto Engineer goes round only if that adds less than this."),
                SettingField.Bool(Logic.FouledKey, "Avoid switches fouled by standing cars", Logic.DefaultFouled, true, "Waypoint lining only. Needs Auto Engineer lines switches on."),
                SettingField.Bool(Logic.ReplanKey, "Re-plan when a switch is let go", Logic.DefaultReplan, true, "A train that went round it gets one new route."),
                SettingField.Int(Logic.YieldKey, "Yield to the single-track train after N seconds", Logic.DefaultYield, 0, Logic.MaxYield, 5, true, "Seconds a stopped train keeps the switch. 0 is at once."),
                SettingField.Bool("debugLog", "Debug log (for bug reports)", false, true, "Writes a file in Documents/Railroader/Logs to send with a bug report.").Mirror(() => DebugLog.On ? 1 : 0),
            };
            _section = new SettingsSection("Switch Machine", settingsPath, fields.ToArray(), Main.Applied,
                m => Main.Log?.Warning("Switch Machine: " + m),
                "Only the host's copy acts.");
            PreferencesModsTab.Add(harmony, Draw, m => Main.Log?.Warning("Switch Machine: " + m));
        }

        private static void Draw(UIPanelBuilder b) => (_section as SettingsSection)?.Build(b, true);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Stop()
        {
            PreferencesModsTab.Remove();
            _section = null;
        }
    }
}
