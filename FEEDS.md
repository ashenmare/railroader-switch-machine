# Switch Machine feed (SwitchMachine.Api), Switch Machine 1.3.7

Switch Machine publishes a read-only feed: `SwitchMachine.Api` in `SwitchMachine.dll`. Another mod can read it by reflection, or through the shared Mod Feeds list under the id `switch-machine`, with no reference and no load order. It says which Auto Engineer trains Switch Machine is holding back right now, and why. A mod that watches for stuck trains can read it so that a train waiting its turn at a switch is not called stuck.

**Don't change what it returns.** Every call builds a fresh answer, and a consumer must not change it either: copy what you want to keep.

## Ashenmare feed convention, v1

A feed is a `public static class` named `Api` in the mod's own namespace that has these three members:

| Member | Meaning |
| --- | --- |
| `public const int Version` | The feed's schema version. Within a version, fields are only ever added. Renaming, retyping or dropping one raises the version, so a consumer checks it and reads only the versions it knows. |
| `public const string Feed` | The feed's stable id, in kebab case (`"switch-machine"`). It never changes. |
| `public static object Read()` | The data. `"api"` (int, equal to `Version`) and `"feed"` (string, equal to `Feed`) are always at the top level. |

The rules:
- **Plain data only.** `Read()` returns BCL types only: `Dictionary<string, object>`, `List<object>`, `string`, `int`, `long`, `double`, `bool` and `null`. It never returns one of the mod's own types, so any JSON serializer can write it as is. Numbers are always finite.
- **camelCase keys.**
- **Main thread.** Call it on Unity's main thread. A call from any other thread gets the error answer and touches nothing in the game.
- **Never throws.** On any failure it logs once in the game's log and returns `{ "api": 1, "feed": "switch-machine", "error": "<what went wrong>" }`. A consumer checks for `"error"` first. A mod that is not loaded, or was turned off, answers the same way (`"Switch Machine isn't loaded"`).
- **Read only.** Reading a feed changes nothing in the game, writes nothing and replicates nothing. It adds nothing to the debug log.
- **Cheap to poll.** It works only when it is called (no timer, no Update loop, no Harmony patch of its own). A call reads the reservation's book as it stands and builds a small answer; it is light enough to be read once a second.

## Switch Machine's members

```csharp
namespace SwitchMachine
{
    public static class Api
    {
        public const int Version = 1;
        public const string Feed = "switch-machine";
        public static object Read();
    }
}
```

## What "held" means

Switch Machine's Auto Engineer reservation lets one train at a time throw a switch. A train whose planner is refused a switch (another train holds it) stops short of it, asks again every second or every few seconds, and goes on when the hold ends. Each such train is a wait. The feed lists a wait while its train keeps asking: a wait whose train has not asked for more than 5 game seconds is not listed (the book's own rule: it drops a wait after that). So a row is a train that was refused and asked again within the last 5 game seconds, and `askedAgo` is never over 5.

What is not here: a train that stands for another reason (a car in front of it, a red signal, a station stop) is not a row. Switch Machine does not know those. A wait that Switch Machine does not know about is simply missing, never a row that says otherwise.

## Schema, version 1

Units: every time is in game seconds, on the one clock `now` reads. Every key listed is always present.

### Top level

| Key | Type | Meaning |
| --- | --- | --- |
| `api` | int | `1` |
| `feed` | string | `"switch-machine"` |
| `version` | string | The mod's version, such as `"1.3.7"` |
| `host` | bool | This machine runs the reservation book. Only the host does; a client answers `false` here and an empty `held` |
| `reserving` | bool | The Auto Engineer reservation is on and live on this machine: the setting and the mod are on, the patches are in and it has not stood down. `false` otherwise, and on a client. When `false`, `held` is empty |
| `now` | double | The game clock now (`TimeWeather.Now`, game seconds), the clock `seconds` and `askedAgo` are measured on |
| `held` | list of object | One row for each train Switch Machine is holding right now (below), in the order of the engine ids. Usually empty |

### A row of `held`

| Key | Type | Meaning |
| --- | --- | --- |
| `engineId` | string | The held train's locomotive car id (the id the debug log writes as `train=`) |
| `why` | string | `"switch"`: another train holds the switch the train needs. `"yield"`: the train is giving way on a single track to the train that holds the switch, because that train comes off the single track. `"ring"`: the train is in a closed ring of trains that each wait on the next one's switch, and Switch Machine could not break it (a car of one of them stands on its switch). A reader treats a word it does not know as `"switch"` |
| `holderId` | string | The locomotive car id of the train it waits for (for `"ring"`, the next train in the ring) |
| `switchId` | string | The switch's node id |
| `seconds` | double | Game seconds since this wait began (the same train, holder and switch asking again within 5 game seconds is one wait) |
| `askedAgo` | double | Game seconds since the train last asked. Always 5 or less in a listed row |

A wait ends by itself. A holder that stands still keeps a switch for at most 2 game minutes, then it passes to a waiting train, and a ring that can be broken is broken at the next look. A `"ring"` that cannot be broken is the one case that does not end by itself.

### Example

```json
{ "api": 1, "feed": "switch-machine", "version": "1.3.7", "host": true, "reserving": true, "now": 2028578.0,
  "held": [ { "engineId": "Cegm", "why": "switch", "holderId": "Ckx4", "switchId": "Nmqk", "seconds": 31.0, "askedAgo": 0.4 } ] }
```

## Reading it

Check `error` first. Then `host` and `reserving`: when either is `false`, nothing is held and the list is empty. A train with a row whose `askedAgo` is 5 or less is waiting its turn for another train, not stuck. A reader should ignore keys it does not know, because fields are only added within a version.
