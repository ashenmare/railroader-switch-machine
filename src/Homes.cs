using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SwitchMachine
{
    // The homes, game-free (an offline test compiles this file with Logic.cs and the game's Newtonsoft.Json only).
    // One JSON file per railroad in the mod's own folder: {"<node id>": "normal" | "reversed"}. The mod never writes into a save.

    // A switch with a home. Raw is the word the file holds for it (kept as it was read, so a word this version does not know
    // survives a rewrite); Home is what that word means to this version (None for an unknown word, which is then left alone).
    internal sealed class HomeEntry
    {
        internal string Raw;
        internal int Home;
        internal readonly Logic.Track Track = new Logic.Track();
    }

    // The file name for a railroad: its leaf without the extension, the way the game names it (SaveStore.RailroadNameFor), made safe for
    // any file system, and ended with a hash of the whole leaf so two names that differ only in odd characters never share a file.
    internal static class SafeName
    {
        internal const int MaxLeaf = 40;

        // railroadPath is a file (<name>.railroad), written with / or \ (the game runs under Proton). Null for no path.
        internal static string For(string railroadPath)
        {
            if (string.IsNullOrEmpty(railroadPath)) return null;
            int cut = Math.Max(railroadPath.LastIndexOf('/'), railroadPath.LastIndexOf('\\'));
            string leaf = railroadPath.Substring(cut + 1);
            int dot = leaf.LastIndexOf('.');
            if (dot >= 0) leaf = leaf.Substring(0, dot);
            var sb = new StringBuilder();
            for (int i = 0; i < leaf.Length && sb.Length < MaxLeaf; i++)
            {
                char c = leaf[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                sb.Append(ok ? c : '_');
            }
            if (sb.Length == 0) sb.Append("railroad");
            return sb.Append('-').Append(Fnv1a(leaf).ToString("x8")).ToString();
        }

        // 32-bit FNV-1a over the UTF-8 bytes (offset 0x811C9DC5, prime 0x01000193).
        internal static uint Fnv1a(string text)
        {
            uint h = 2166136261u;
            foreach (byte b in Encoding.UTF8.GetBytes(text)) { h ^= b; h *= 16777619u; }
            return h;
        }
    }

    internal static class HomeFile
    {
        internal enum Result { Missing, Ok, Corrupt, Unreadable }

        // Reads the file into the map. Missing: no file. Corrupt: it is there and is not a JSON object (the caller keeps it safe).
        // Unreadable: it could not be read now (the caller tries again later and writes nothing meanwhile).
        internal static Result Read(string path, Dictionary<string, string> into)
        {
            string text;
            try
            {
                if (!File.Exists(path)) return Result.Missing;
                text = File.ReadAllText(path);
            }
            catch (Exception) { return Result.Unreadable; }
            try
            {
                JToken root = JToken.Parse(text);
                var obj = root as JObject;
                if (obj == null) return Result.Corrupt;
                var found = new Dictionary<string, string>();
                foreach (JProperty p in obj.Properties())
                {
                    if (p.Value == null || p.Value.Type == JTokenType.Null || p.Value.Type == JTokenType.Object || p.Value.Type == JTokenType.Array) continue;
                    found[p.Name] = p.Value.ToString();   // a word; any other plain value is kept as its text
                }
                foreach (KeyValuePair<string, string> kv in found) into[kv.Key] = kv.Value;
                return Result.Ok;
            }
            catch (Exception) { return Result.Corrupt; }
        }

        // Writes the whole map beside the target, then puts it in place: File.Replace when the target is there (File.Move refuses an
        // existing target), else File.Move. The old file is never touched until the new one is complete; a failure leaves it as it was
        // and removes the temp file.
        internal static void Write(string path, Dictionary<string, string> map)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var keys = new List<string>(map.Keys);
            keys.Sort(StringComparer.Ordinal);
            var obj = new JObject();
            foreach (string k in keys) obj[k] = map[k];
            string tmp = path + ".tmp";
            try
            {
                File.WriteAllText(tmp, obj.ToString(Formatting.Indented) + "\n", new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception)
            {
                try { File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }
    }

    // The homes of the loaded railroad, in memory, and the file behind them. Read lazily at the first use after a world load (the
    // railroad's path is not known until then), the path read again every time so a rename of the railroad is followed. A path that is
    // not there yet keeps what was set in memory until it is.
    internal sealed class HomeBook
    {
        private readonly string _dir;               // the folder the files live in (the mod's own, "homes" under its folder)
        private readonly Func<string> _railroadPath;
        private readonly Action<string> _log;
        private readonly Func<double> _clock;       // real seconds
        private readonly Dictionary<string, HomeEntry> _map = new Dictionary<string, HomeEntry>(StringComparer.Ordinal);
        private readonly HashSet<string> _pending = new HashSet<string>(StringComparer.Ordinal);   // ids set before the file was read
        private string _lastRaw, _file;
        private bool _loaded, _dirty, _corrupt, _failLogged;
        private double _nextTry;
        private static readonly double Start = Stopwatch.GetTimestamp();

        internal HomeBook(string modDir, Func<string> railroadPath, Action<string> log, Func<double> clock = null)
        {
            _dir = Path.Combine(modDir, "homes");
            _railroadPath = railroadPath;
            _log = log;
            _clock = clock ?? (() => (Stopwatch.GetTimestamp() - Start) / Stopwatch.Frequency);
        }

        internal Dictionary<string, HomeEntry> Map => _map;
        internal bool Loaded => _loaded;
        internal bool Dirty => _dirty;
        internal bool Corrupt => _corrupt;
        internal string FilePath => _file;

        // A world load: nothing carries over.
        internal void Reset()
        {
            _map.Clear(); _pending.Clear();
            _lastRaw = null; _file = null;
            _loaded = false; _dirty = false; _corrupt = false; _failLogged = false; _nextTry = 0;
        }

        // The first use after a load, and again whenever the railroad's path changes. True when the book is ready to use.
        internal bool Refresh()
        {
            string raw;
            try { raw = _railroadPath(); }
            catch (Exception) { raw = null; }
            if (raw == null) return _loaded;
            if (_loaded && string.Equals(raw, _lastRaw, StringComparison.Ordinal)) return true;
            string name = SafeName.For(raw);
            if (name == null) return _loaded;
            string file = Path.Combine(_dir, name + ".json");
            if (_loaded)
            {
                // The railroad was renamed under us. A new file with nothing in it takes what we hold; one that exists is that railroad's.
                _lastRaw = raw;
                if (!string.Equals(file, _file, StringComparison.Ordinal))
                {
                    _file = file;
                    var other = new Dictionary<string, string>();
                    HomeFile.Result r = HomeFile.Read(file, other);
                    if (r == HomeFile.Result.Ok) { _map.Clear(); AddRaw(other); _dirty = false; _corrupt = false; }
                    else if (r == HomeFile.Result.Unreadable) { _loaded = false; _lastRaw = null; }
                    else { _corrupt = r == HomeFile.Result.Corrupt; _dirty = true; }
                }
                return _loaded;
            }
            var read = new Dictionary<string, string>();
            HomeFile.Result res = HomeFile.Read(file, read);
            if (res == HomeFile.Result.Unreadable) return false;
            _lastRaw = raw;
            _file = file;
            _corrupt = res == HomeFile.Result.Corrupt;
            // What was set before the file could be read wins over the file's word for the same switch.
            var held = new Dictionary<string, HomeEntry>(StringComparer.Ordinal);
            foreach (string id in _pending) { HomeEntry he; if (_map.TryGetValue(id, out he)) held[id] = he; }
            _map.Clear();
            AddRaw(read);
            foreach (string id in _pending)
            {
                HomeEntry he;
                if (held.TryGetValue(id, out he)) _map[id] = he; else _map.Remove(id);
            }
            if (_pending.Count > 0) _dirty = true;
            _pending.Clear();
            _loaded = true;
            return true;
        }

        private void AddRaw(Dictionary<string, string> raw)
        {
            foreach (KeyValuePair<string, string> kv in raw)
                _map[kv.Key] = new HomeEntry { Raw = kv.Value, Home = Logic.ParseHome(kv.Value) };
        }

        // The home of a switch (None when it has none).
        internal int HomeOf(string id)
        {
            HomeEntry entry;
            return id != null && _map.TryGetValue(id, out entry) ? entry.Home : Logic.None;
        }

        // Sets a switch's home (None removes it) and writes the file when it can. False when it could not write yet (it keeps it and
        // tries again from Flush).
        internal bool Set(string id, int home)
        {
            if (id == null) return false;
            if (home == Logic.None) _map.Remove(id);
            else
            {
                HomeEntry entry;
                if (!_map.TryGetValue(id, out entry)) { entry = new HomeEntry(); _map[id] = entry; }
                entry.Raw = Logic.HomeText(home);
                entry.Home = home;
                entry.Track.Reset();
            }
            if (!_loaded) { _pending.Add(id); return false; }
            _dirty = true;
            return Save();
        }

        // Retries a write that failed or waited, at most every 30 seconds.
        internal void Flush()
        {
            if (!_loaded || !_dirty) return;
            if (_clock() < _nextTry) return;
            Save();
        }

        private bool Save()
        {
            if (!_loaded || _file == null) return false;
            try
            {
                if (_corrupt) { KeepCorrupt(); _corrupt = false; }
                var raw = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, HomeEntry> kv in _map) if (kv.Value.Raw != null) raw[kv.Key] = kv.Value.Raw;
                HomeFile.Write(_file, raw);
                _dirty = false; _failLogged = false;
                return true;
            }
            catch (Exception e)
            {
                _nextTry = _clock() + 30;
                if (!_failLogged) { _failLogged = true; _log("couldn't write the homes file (" + e.GetType().Name + "); it keeps them and tries again"); }
                return false;
            }
        }

        // A file that would not parse is never overwritten: a copy goes beside it first (the first unused .bad name).
        private void KeepCorrupt()
        {
            for (int i = 0; i < 20; i++)
            {
                string to = _file + (i == 0 ? ".bad" : ".bad" + i);
                if (File.Exists(to)) continue;
                File.Copy(_file, to);
                return;
            }
            throw new IOException("no free .bad name");
        }

        // Each switch's spell starts over (the mod was switched off and on).
        internal void ResetTracks()
        {
            foreach (KeyValuePair<string, HomeEntry> kv in _map) kv.Value.Track.Reset();
        }
    }
}
