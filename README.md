# Switch Machine

**Nexus Mods** https://www.nexusmods.com/railroader/mods/2294

This is the source of Switch Machine 1.3.7. The ready-made zip is on the Nexus page.

Each switch can have a home position, Normal or Reversed. When a train has used it and gone, or after some minutes, the switch goes back to its home, so Auto Engineer runs and loops find the road set the way you chose. One setting gives every switch that has no home of its own a home of Normal.

Also, Auto Engineer trains take turns on a switch they both need (see RESERVING SWITCHES), and plan their routes without avoiding a switch that needs throwing (see LINING SWITCHES). They wait for a train that is passing, where they used to go round it. At a waypoint with a choice of lining, the pick keeps clear of a switch a standing car fouls (see PASSING TRAINS).

## Setting a home

Right-click an ordinary switch stand. The game's own menu offers Home: Normal, Home: Reversed and Home: None, with the current one marked. None is how every switch starts. That is the base game's behavior. The switch's tooltip then says Home: Normal or Home: Reversed.
With the setting "Home for switches with none" on Normal (see WHEN A SWITCH GOES HOME) the menu has four choices. Home: Default (Normal) is the choice every switch has until you pick another, and it follows the setting. Home: Normal and Home: Reversed are the switch's own home and the setting never changes them. Home: None (stays where it is put) says this one switch has no home at all, so it is left where it is put whatever the setting says. The tooltip says Home: Normal (default) for a switch that follows the setting, and Home: None for one you told to stay. With the setting on None the menu is the three choices above and a switch you told to stay behaves as one with no home.
CTC switches keep the game's own right-click menu and are never moved by this mod. A switch's home is kept per railroad.

## Reserving switches for the auto engineer

Two Auto Engineer trains that need the same switch set different ways used to throw it back and forth every second, and one of them could run onto the wrong track. With "Reserve switches for the Auto Engineer" on (the default, set in Preferences > Mods > Switch Machine), one train at a time holds a switch, any switch, with or without a home.
- A train takes the hold when its planner throws the switch, or when the switch is one of the next two on its planned route and within 300 m of it along the route (measured from the first or last car of the train, whichever is nearer, from the car's middle, so up to half a car off, and the planner itself throws within 150 m, in a straight line). Switches farther down the route are not held. If two trains qualify, the nearer one takes it.
- Another train's planner can't throw a held switch (the game takes it as occupied). If the switch is set against that train it stops short of it, with "Switch Against" in its status (0.2.4 and before showed "Switch Fouled", which says a car is on the switch), and goes on when the hold ends. The mod also posts the notice "Waiting for switch held by <engine>" on the waiting locomotive and clears it a few seconds after the wait is over.
- A train held back at a switch holds no switch farther along its route than that one. The poll takes none past a switch another train holds (withheld in the debug log), and one it already had there is let go to a train waiting for it (release ... beyond), unless a car of the train is or has been on it. A train that has just taken the switch it was held back at keeps its holds beyond it.
- A train that is standing still (a station stop, a work stop) and not held back by another train takes no hold from the poll. Its own throw takes one when it starts. Of two trains within reach, one that is moving beats one that is standing, then the nearer wins.
- A hold ends at once when the train itself puts the switch back after passing it, so a train close behind can throw it. It also ends when the route no longer needs the switch and none of the train's cars has been on it for two looks in a row (a look is about a second). It also ends when the train leaves Waypoint mode or its waypoint is cleared, or the locomotive is gone. It also ends when a new route no longer needs the switch and the train is not on it. A new route that still needs it keeps the hold (since 1.3.7). It also ends when the route still needs the switch but it is more than 450 m along the route. It also ends when somebody throws the switch by hand (a hand throw is never blocked, and a train that still needs the switch throws it back, as in the base game, and holds it again). And it ends when the train has stood still for 2 game minutes and still needs the switch, in which case the hold goes to the nearest train waiting for it. A train that is moving never loses a hold that way. A hold also ends when the train has gone past the switch (the route's own start step is the switch), a car of the train has been on it and none is now, for two looks in a row, even if the train then stands at a station just beyond it. Before 0.2.5 that hold lasted until the 2-minute stand ended it.
- Two trains each holding the switch the other waits for are separated. The hold of the one farther from its switch goes to the train waiting on it (never a hold with a car of that train on the switch, and a train coming off the single track is spared while the other is not). If the trains' own cars are on each other's switches, that is the base game's deadlock and this does not solve it.
- Where two trains meet head-on at a switch, the one coming off the single track goes first. That is the train whose route enters the switch through its stem (the one end where the track is single), against a train coming in off one of the two legs. The other train gives the switch up if none of its cars is on it, it has not run onto it and it is still short of the switch's fouling point (the game's own distance and 10 m), at once while it is moving, and once it has stood for the number of seconds in "Yield to the single-track train after N seconds" if it is standing (a train held at a red signal counts as standing). It stops short and its locomotive shows "Waiting: <train> has the single track". Two trains from the legs, or two from the stem, still go first come first served. A train on the switch or inside its fouling distance is never moved off it, and neither is one when the train from the single track is more than 450 m from the switch along its route. When a hold is passed on after two stopped minutes (above), a waiting train from the single track gets it before a nearer one.
- It never makes the game throw a switch it would not throw. The game's own check for a car on the switch still applies, and CTC switches are not touched.
- A world load, turning the setting off, or Enabled off drops every hold. With the setting off the game's own planner runs unchanged.
Switch Machine's own return to home still waits for a switch an Auto Engineer route needs.

## Lining switches for the auto engineer

When an Auto Engineer train plans a route to a waypoint, the game adds 10 to the route's cost for every switch that is not already set the way the route needs it (and 20 for taking a switch's diverging leg). Where two tracks are almost the same length, the one that happens to be lined wins, even when it is the longer, and a switch that goes home after a train has used it can tip the choice the other way next time. With "Auto Engineer lines switches" on (the default, set in Preferences > Mods > Switch Machine) that 10 is taken out of the plan, so the Auto Engineer picks the shorter way and lines the switches. The Auto Engineer throws the switches as it goes, as it always does, and waits its turn at a switch another train holds (see RESERVING SWITCHES).
- Only that one cost changes. The cost of a diverging leg, of a car standing on the track and of a locked CTC switch stay as the game has them. A track with cars on it is still avoided when there is another way, and a locked CTC switch still counts against a route that needs it thrown.
- It acts while Enabled and "Reserve switches for the Auto Engineer" are on, and it stands down with the reservation (see RESERVING SWITCHES). With either off, or this setting off, the game plans routes as it does without the mod. It applies on the host only.
- It changes every route the game plans this way, including the plan the game makes while you pick a waypoint. A route is planned once for a waypoint. It is not planned again when a switch is thrown later.
- At a waypoint the game lays the whole train from the stop point, through any switches under it, by how those switches stand now, and holds the route to that. With this setting on, the plan also tries the other way of each of those switches, keeping your stop point and the way the train faces, and takes the shorter route. Routes are compared by the length of the route the game actually returns (the sum of its steps), for the game's own plan and for each other lining alike. The game's own figure is the length of a first search that ignores parked cars, which is shorter than the route when the route has to go around a car, so a lining whose route runs around a parked car and backs in from the far end was scored too short (Since 1.3.6). The Auto Engineer throws those switches like any other on the route. Where it can't throw one (a car of another train on it, a locked CTC switch, a switch another train holds) the game's own choice stands. Where the game refuses a stop ("No room for the train on that side") and another lining of those switches fits, the Auto Engineer lines it. A train that already stands at the stop keeps the game's "Already positioned". Before 1.1.1 a switch standing the wrong way at the destination could send the train on a long run-around (Whittier, about 480 m where the crossover is about 200 m). The lie is fixed when the waypoint is set. A waypoint set before updating keeps its old one, so set it again. A body with more than eight possible linings is left to the game. A click in the waypoint picker before its route preview has settled uses the game's route (waypoints set by another mod are not affected).
- Cars on the way. The game's own search charges 5000 for each car of another train standing on a route, but the length it reports for the plan leaves that out, so before this fix a lining through a parked train could look the shortest and be picked. Now each lining's route, and the place where the train would lie at the stop, are checked for cars of other trains (the same way the game's search looks, a spot every few meters), the plan is compared as length plus 5000 per car, and a lining that crosses more cars than the game's own plan is never taken (where the game refuses a stop, only a lining with no cars on it takes the refusal's place). The cars of a passing train (see PASSING TRAINS) are left out of that count, as the route search leaves them out, unless that train is coming at the route. Only the game can show how this reads at a real parked train.
- A lining replaces the game's plan only if it is shorter by more than 25 m or 5% of the route (whichever is more). A smaller gain keeps the game's plan, since it is not worth throwing switches for. While you place one waypoint the pick is kept unless another lining is clearly better by that much, so the preview does not flip between two near-equal linings when a switch is thrown or the cursor stands still. The pick is forgotten when you click or cancel, on a world load, and five game minutes after it was last asked for (a waypoint set by another mod never goes through the picker, so before 1.2.2 its pick was kept for the whole session).
- A train may now cross a switch another train holds and wait for it, where it used to plan a way around. That is the intent. Turn the setting off to get the old plans back.
- Checked against the game's own route search on the shipped Dillsboro yard. With the setting off, one trip planned over three different tracks depending on how three switches stood (once the longer of two tracks 5 m apart, once a third track). With it on, the same track in all eight settings. The game's own distance tables were replaced by a port for that check. In a running game, the debug log's plan line (see DEBUG LOG) shows what the planner chose.

## Passing trains (1.2.0)

The game's route search charges 5000 for every car of another train on the route, as the route looks at the moment it is planned, whether the cars are standing or rolling past. A cut of 16 cars crossing a switch cost 80000, so an Auto Engineer train planned the long way round, 10 switches instead of 5, for a cut that would have been gone in half a minute. And a route is planned once. Nothing asked again when the cut had gone. Three settings, each on its own (Preferences > Mods > Switch Machine):
- Wait for a passing Auto Engineer train (default on, needs Reserve switches on). The cars of an Auto Engineer train that is on a waypoint move and has not stood for 15 seconds are passing. The search counts them once for the whole train, at "Wait for a passing train costs N meters" (0 to 5000, default 60), instead of 5000 a car. The default is the route search's own unit (route meters, where a diverging switch costs 20 and a throw 10). On the shipped map a loop of the kind the Auto Engineer took round the cut at N4jx (Szjm to Scfr) is 98 m longer than the short route, which is 120 in the search's own cost, so 60 beats it. A train that has stopped for 15 seconds or more, has no waypoint order (a player's train, a siding), is the car the move is to couple to, or is coming at you keeps the game's 5000 a car. Coming at you means its route runs over the track under your own train, or (since 1.2.2) runs the other way over track of the route your train has just planned, even when it will turn off before it reaches you. In that second case the plan is made again with that train at the game's price, up to three times for one plan, and after that every car is priced as the game prices it. Since 1.3.5 the train that found one coming keeps it at the game's price for its next plans for 30 seconds (longer while the route still runs against it), so a plan that changes nothing is not searched again, and a plan is not searched again within 50 ms of another one: it keeps its first answer for the moment, and at the next look (about a second later) that train's route is updated once, with the coming train priced right. For up to 30 seconds a train that has since turned away is still priced at the game's 5000 a car, so a plan may take the longer route; it is found afresh after that. A train going the same way ahead of you, and one that only crosses your route, are still waited for. The wait only changes which route is planned. What the train then does at the cut is the game's own, and only the game can show how it reads. A train that plans through a passing train which then stops on that route stands behind it until you set the waypoint again.
- Avoid switches fouled by standing cars (default on, needs Auto Engineer lines switches on). When the waypoint pick compares linings, a car of another train standing on a switch the route has to throw counts as a car on the route, the way the game's own count of cars does. The game's own route search does not look at switches for standing cars, so this reaches only the lining pick at a waypoint, not a route that has no other lining to choose.
- Re-plan when a switch is let go (default on). When a held switch is let go because a train has crossed it (the debug log says "release ... cleared" or "passed") and no other train has it by the next look, a train whose plan went round a switch that way gets one new route from the game's own route update, so a detour collapses back to the short route. A plan went round a switch when the route the game finds with no cars in the way runs over that switch and through cars of the train that holds it, and the route the train took does neither. A train that only planned near a held switch is left alone (1.2.1 and before gave it a new route too). At most once for a train in 30 game seconds. Each new route makes the game send "waypoint set: <distance>" again. If the game can't plan the new route it clears the route and the train stops with the game's own message, the waypoint still set. The re-plan reads what the route search met, so it needs the same game code as the wait and stays on with the wait off.
With a setting off, or Reserve switches off, the game's own route search runs unchanged. All three act on the host only. The debug log has a line for each, named passing (the search met a passing train), oncoming (a train found coming at the route, and the plan made again), fouled (a standing car counted), round (the trains a plan went round), replan-mark (a held switch a plan went round), replan, replan-skip, replan-failed, replan-owe (a plan left as first priced inside the gap, one update owed) and replan-gap (that update made). Every 30 seconds it also has one search-cost line: plans seen, searches made again, plans that needed none, plans left as first priced, and the milliseconds spent in the mod's search hooks (again_ms, hook_ms, max_ms; a plan's hook time includes the searches made again, and the game's own search inside it).

## When a switch goes home

Preferences > Mods > Switch Machine has these settings (they apply without a reload):
- Enabled (default on). When it is off, there is no menu, no tooltip line, and nothing is moved. The homes you set are kept.
- Return once a train has cleared it (default on). A switch that is away from its home and that a car has crossed goes home once no car has been on it for two looks in a row.
- Return after N minutes away (game minutes, 0 to 120, default 10, and 0 is off). A switch that is away from its home goes home after that long, whether or not anything crossed it. This is for a switch thrown by hand and never used.
- Home for switches with none (None or Normal, default None). Normal sends every switch that has no home of its own back to normal, like a switch with Home Normal, on the whole map. A home you set by hand is never changed, and one switch can be told to stay where it is put (see SETTING A HOME). The setting takes effect at the next look and writes nothing into the homes files, so putting it back to None undoes it completely. A switch that stands reversed when you turn it on gets its full minutes first, counted from then. All the usual rules apply to these switches too. They go home once a train has cleared them, or after the minutes, never with a car in the way, never a CTC switch, and never one an Auto Engineer route still needs. On a big railroad many switches are due at the same time, so at most 8 of these switches are sent home in one look and the rest follow on the next looks, which takes about 40 seconds for 320 switches.
- Reserve switches for the Auto Engineer (default on, see RESERVING SWITCHES).
- Auto Engineer lines switches (default on, see LINING SWITCHES).
- Wait for a passing Auto Engineer train (default on), Wait for a passing train costs N meters (0 to 5000, default 60), Avoid switches fouled by standing cars (default on), Re-plan when a switch is let go (default on). See PASSING TRAINS.
- Yield to the single-track train after N seconds (0 to 600, default 10 seconds, and 0 is at once). How long a standing train that holds a switch keeps it from a train coming off the single track. Game seconds.
- Debug log (for bug reports), off by default (see DEBUG LOG).
Whichever comes first. The minutes are game minutes, so they follow the speed of play and stop while the game is paused. After a time skip the minutes count as up and the switch goes home on the next check.
Since 0.6.3 the game puts back, by itself, the switches an Auto Engineer train threw for its route. A home you set still wins. If the game puts a switch back somewhere other than its home, it goes home after the usual wait. This mod never throws a switch the game has already put home, and a switch it sends home is left alone by the game's restore.
A switch that is not away from its home is never touched. For this return, hand throws and Auto Engineer throws are treated alike (the reservation below treats them differently).

## It never moves a switch when

- the game says a car is in the way. It asks the game's own question, the one the game asks before any throw, and waits. (A car already on the leg the switch is going to does not block it.)
- an Auto Engineer train in Waypoint mode still has the switch ahead on its planned route. The planner would only throw it straight back, so it is left alone until the train has passed it.
- it is a CTC switch.
- this is not the host's computer.
The throw is made through the game's own call for it, the one the Auto Engineer uses, so the game's own checks apply to every throw.
If the game changes so that the Auto Engineer's routes can't be read, the mod says so once in Player.log and leaves every switch alone while any train is running a waypoint move.
A switch is looked at about once a second. A car that crosses it between two looks (a light engine at speed) is not noticed as having crossed. The minutes setting sends that switch home instead.
If a switch can't be sent home (the game refused), it tries again at the next look and logs a line at most once a minute per switch.

## Where the homes are kept

The mod never writes into your save or the saves folder. The homes are in the mod's own folder, in a homes folder, one small file per railroad, named after the railroad ("<name>-<hash>.json", and the file holds each switch's id and its word, normal or reversed, or none for a switch you told to stay where it is put). The setting Home for switches with none writes nothing here. Switch Machine 1.2.2 reads the word none as a word it does not know, so it treats that switch as having no home and keeps the word if it rewrites the file. You can go back to 1.2.2 and the homes you set stay. They are written when you pick a home, and read the first time they are needed after a load. If the railroad is renamed, a new file is made under the new name (or the one already there is used) and the old file stays. A file that can't be read as JSON is left alone. A copy is kept beside it (".bad") before it is replaced. A switch id the map doesn't have (a map change, or a file from a different map) is kept in the file and ignored.
Delete a file in the homes folder to forget that railroad's homes. A homes entry for an id that is not a switch is skipped and kept in the file.

## Multiplayer

Only the host's computer needs it. The host moves the switches and the home menu and tooltip line are the host's. A joining player without the mod connects as usual and sees the base game's menu and tooltip. A joining player who has the mod does nothing. Not yet tried in a multiplayer game.

## Install

To update, unzip over the old folder. Deleting the folder first drops your homes.

1. Unzip so you have a SwitchMachine folder in  Documents\Railroader\Mods   (Linux/Proton, the same folder inside the game's Proton prefix).
   Inside should be SwitchMachine.dll, 0Harmony.dll, Info.json, README.txt, FEEDS.md and LICENSE.txt.
2. Turn on Allow DLL Mods in Preferences > Features (Experimental section), then restart. With it off the game
   switches the mod off.
3. Main menu > Mods > Manage Mods > tick Switch Machine > Apply.
4. The first time you load a save made before you installed it, the game asks "This Save Uses Different Mods". Choose
   "Keep My Current Mods" so it stays on for that load.

## Checking it worked

Player.log (Railroader folder under the game's AppData LocalLow, or the Proton prefix on Linux) should have, when the mod starts:

  Switch Machine 1.3.7 loaded: on, return when clear on, return after 10 minutes, reserve switches on (the host's copy acts)

and nothing else from the mod while you play, however long. When you save its settings it adds one "settings saved" line, and when it is unticked one line saying its hooks stay until the game restarts. A line saying the mod isn't available on this game version means the game changed under it. It then does nothing. The details (each switch sent home and why, a switch held for an Auto Engineer route, the reservation) are in the debug log (see DEBUG LOG).

## Removing it

Untick it or delete its folder. Unticking it, or changing any other mod in Manage Mods, does not take its hooks out of the game: they stay in the Auto Engineer's search and its switch throws, do nothing, and the mod is fully gone after the next restart. The same goes for turning off "Reserve switches for the Auto Engineer", "Auto Engineer lines switches" or the wait: the game then plans and throws as it does without the mod, and turning the setting on again needs no restart. The hooks are never removed and put back while the game runs, because a hook removed and put back once crashed a game (another mod's). Nothing of the mod is in your save, so the save loads as the base game has it, with the switches wherever they were. The homes are in the mod's folder (see above) and go with it if you delete the folder. The game may ask "This Save Uses Different Mods" ("Keep My Current Mods") or, if you deleted the folder, "Mod Not Available" ("Load Without It").

## Debug log

"Debug log (for bug reports)" in the settings writes one file per game session, ashenmare-debug-<date>-<time>.log, in Documents\Railroader\Logs (under the game's Proton prefix on Linux), shared by every ashenmare mod that has it. Turn it on, reproduce the problem, and send the newest file with your report. It has a line for each switch sent home and why ("return" lines say after the train cleared or after N minutes, how many game seconds the switch was away, and whether the home is the switch's own or the default from the setting), a line when the setting Home for switches with none changes (what it was, what it is, how many switches it now covers and how many of them stand away), each switch held for an Auto Engineer route (at most once a minute), and each time the reservation holds, refuses, hands over or lets go of a switch, or a train that holds a switch throws it itself (a throw line), with the switch's and the trains' ids, the reason and the meters along the train's route to the switch, a "pose" line when the mod lays a waypoint's train the other way (the route length before and after, in meters, and the cars of other trains on each), the PASSING TRAINS lines (passing has the cars found, what the game would have charged and what was charged, oncoming and replan have the route's meters before and after, and round has the short route's meters and the meters of the route taken), and a "plan" line for each route an Auto Engineer train on a waypoint move plans, with its destination, its meters, what a switch throw costs the plan (0 while the Auto Engineer lines switches) and, for each switch on the route (twelve to a line, more on the following lines), "<switch>:<wanted><standing>" with N for normal, R for reversed and ? for not known, c after a CTC switch and * where the route wants the switch the other way. The look comes up to a second after the plan, so a switch the train has already thrown reads as standing as wanted. A plan replaced within a second is not logged. Paths and names are masked. Old files are removed after 7 days, or when all of them pass 100 MB.

## Feed

Other mods can read which trains Switch Machine is holding right now, and why. The feed is called switch-machine, and FEEDS.md in the mod's folder lists every key. Each held train is one entry with its engine, the train it waits for, the switch, and how many game seconds the wait has lasted. A train waiting for a switch another train holds, or giving way to a train coming off the single track, is listed while it keeps asking. Reading it changes nothing. A mod that watches for stuck trains can read it to tell a held train from a stuck one. Without a mod that reads it, nothing is different.

## Changes
1.3.7:
Fixed: a train given a new waypoint keeps the switch it was holding when the new route needs it, instead of losing it to an oncoming train.

1.3.6:
Fixed: the Auto Engineer no longer takes a longer route around a parked car when it lines switches for a waypoint.

1.3.5:
Fixed: stutter with many Auto Engineer route updates (other mods that re-plan often): the check for passing trains no longer searches the route again when nothing changed. It remembers for 30 seconds which trains came at a train's route and starts the next plan with them priced right, and does not start two such searches within 50 ms. Added: a search-cost line in the debug log every 30 seconds.

1.3.4:
Changed: texts only. The Nexus changelog and the feed text no longer name another mod, the changes list says only what the code does now, and a stray comma is gone. The mod itself works as 1.3.3 did.

1.3.3:
Changed: changing mods in Manage Mods or switching the reserve setting does not take this mod's hooks out and put them back. They are put in once and stay until the game restarts, and the mod switches itself off instead. The Auto Engineer plans and throws switches as the game does while it is off. Nothing it does while it is on has changed.

1.3.2:
Changed: the waiting notice is posted once when two engines of one train hold switches ahead. A waiting train now keeps the notice it was given until the wait ends, so the telegraph sound plays once, not twice a second. The notice names the first holder it met. If the holders change during one wait it does not follow them. It is posted again when the wait ends and a new one begins, or when it changes between "held by" and "has the single track". The reservation itself is unchanged.

1.3.1:
Added: a feed for other mods. It says which Auto Engineer trains Switch Machine is holding at a switch and why (see FEED). A mod that watches for stuck trains can use it so a held train is not called stuck. The reservation itself works exactly as before.
Added: a debug log line, throw, for each time a train that holds a switch throws it itself (see DEBUG LOG).
Fixed: a note in the source that said a train refused at a facing switch reads Switch Against. Only a train stopped by the look-ahead reads that. A refusal at a facing switch leaves the status at Running to waypoint.

1.3.0:
Added: the setting Home for switches with none. On Normal, every switch that has no home of its own goes back to normal like a switch with Home Normal, on the whole map. A home you set by hand is never changed. It is off (None) until you pick Normal and it changes nothing in the homes files.
Added: with that setting on Normal the right-click menu has four choices, Home: Default (Normal), Home: Normal, Home: Reversed and Home: None (stays where it is put), so one switch can be left where it is put. The tooltip says Home: Normal (default) for a switch that follows the setting.
Added: debug log lines for the setting (default-home when it changes, and the default and the switches it covers on the homes and settings lines) and a source of own or default on the home-return and home-held lines (see DEBUG LOG).

1.2.2:
Fixed: an Auto Engineer train no longer plans through a moving train that is coming toward it along its own route and turns off before it gets there. That train is priced as the game prices it and the plan goes another way.
Fixed: Re-plan when a switch is let go gave a new route, and the game's "waypoint set" message, to any train that had planned near a held switch. Now only a train whose plan went round that switch gets one.
Fixed: the Debug log setting could show off while the debug log was on, and saving another setting then turned the log off for every mod.
Changed: the waypoint lining pick is forgotten five game minutes after it was last asked for. A waypoint set by another mod used to keep it for the whole session.
Added: debug log lines oncoming, round and replan-mark, and numbers on the others (see DEBUG LOG).

1.2.1:
Fixed: a crash can no longer leave a broken debug switch file.
Changed: the tooltip of Wait for a passing train costs N meters says which way the number works.

1.2.0:
Changed: Auto Engineer trains wait for a passing train instead of detouring. At a waypoint with a choice of lining, the pick keeps clear of a switch a standing car fouls.
Added: settings Wait for a passing Auto Engineer train, Wait for a passing train costs N meters, Avoid switches fouled by standing cars, Re-plan when a switch is let go.

1.1.1:
Fixed an Auto Engineer move to a waypoint going the long way round because a switch under the train's final position stood the wrong way (with Auto Engineer lines switches on).
Fixed an Auto Engineer move to a waypoint being lined through a parked train.
Fixed the waypoint preview flipping between nearly equal linings of the switches under the train.
Fixed a train that had just taken the switch it was waiting at letting go of the next switch at once, so a waiting train could take it.

1.1.0:
Added Auto Engineer lines switches (default on). A route no longer avoids a switch just because it is set the other way. The Auto Engineer throws it as it goes.
Added a debug log line for each route the Auto Engineer plans.

1.0.0:
Fixed a train that stops at a station just past a switch keeping the switch for two minutes, so the train waiting for it stood too.
Fixed a train held back at a switch taking holds on the switches beyond it.
Changed the held-back train's status from "Switch Fouled" to "Switch Against".

0.2.4:
The "Waiting for switch held by ..." notice stays up while a wait goes on, instead of popping out and in.

0.2.3:
At a switch two trains meet head-on, the one coming off the single track goes first. The other waits clear.
New: Yield to the single-track train after N seconds (default 10).
Quieter: nothing in Player.log during play. Turn on the debug log for details (from 0.2.2).

0.2.2:
Quieter: nothing in Player.log during play. Turn on the debug log for details.

0.2.1:
Fixed: Auto Engineer trains could wait forever at a switch reserved for another train's route. Reservations now cover only the next switches ahead, and a waiting train says why.

0.2.0:
New: Built for Railroader 0.6.3 (the game now restores Auto Engineer switches itself, see WHEN A SWITCH GOES HOME).
New: Reserve switches for the Auto Engineer. One train at a time throws a switch. The other waits, then goes.
New: Debug log (for bug reports).

0.1.0: First release.
New: a home position (Normal, Reversed or None) for each ordinary switch, set from the right-click menu on its stand.
New: switches return home once a train has cleared them, or after some minutes.

## Building

Needs the .NET SDK (8 or newer) and a Railroader install for the game's dlls. Point the build at the game's
Managed folder (`Railroader_Data/Managed`) with a property or an environment variable.

```
dotnet build SwitchMachine.csproj -c Release -p:ManagedPath="<game folder>/Railroader_Data/Managed"
```

or set `RAILROADER_MANAGED` to that folder once and run `dotnet build SwitchMachine.csproj -c Release`. The build stops with a
message if the folder is missing. NuGet brings in Harmony and the .NET Framework reference assemblies.

The output is `bin/Release/SwitchMachine.dll` and `bin/Release/0Harmony.dll`. To try it, put both beside `pack/Info.json`
in a folder named `SwitchMachine` under `Documents/Railroader/Mods`, and turn on Allow DLL Mods in Preferences.

## License

MIT, see LICENSE.

Making a Railroader mod? Use our settings menu in yours: https://github.com/ashenmare/railroader-mod-settings
Made with AI assistance (Claude), every release reviewed and audited in game by a human.
