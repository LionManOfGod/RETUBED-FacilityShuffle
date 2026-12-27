# Facility Shuffle

A mod for the PC VR version of [RETUBED](https://github.com/TimBuckrue/RETUBED).
It shuffles the order of the Bunker facilities and makes loot improve as
you go, so each campaign plays differently.

[Support LionManOfGod on Ko-fi](https://ko-fi.com/lionmanofgod) · [Download](https://github.com/LionManOfGod/RETUBED-FacilityShuffle/releases/latest) · [Loot tiers](LootTiers.md) · [RETUBED Co-op](https://github.com/LionManOfGod/RETUBED-Coop)

**Unofficial mod.** It does not include the game or its assets.

## What it changes

- **Shuffled route** — The first five facilities appear in a new order each
  run. The Bridge always comes last. Enemy difficulty follows your progress,
  not the map, so an early stage uses early encounters.
- **Loot tiers** — Guns, magazines and ammo are sorted into five tiers. Each
  stage keeps the game's own loot list, but its guns roll a little better:
  mostly the stage's own tier, often the next one. The amount of loot is the
  original game's, the same every run. Gun drops come with ammunition that fits,
  and one loose magazine in three fits a gun of that level.
- **Gun rooms** — The mod tries to give every facility a gun room with one
  gun from the current stage and matching supplies.
- **Enemy multiplier** — Regular rooms and patrols have as many hostiles as in
  the original game, and half as many again on stage 5. You can change how many.
- **Useful VendO machines** — Field machines offer blueprints you have not
  unlocked yet. Taking chips sets off one alarm per machine and no longer
  locks the other sockets.
- **Full Habs machine** — The machine at the end of Habs has a chip in every
  port, with random blueprints you do not have yet.
- **Level size** — Each level is about as large as that level normally is,
  whichever map appears. You can make it smaller or larger.

The shuffled route and better loot chances apply to six-stage Campaign and Free Play
runs. Extra enemies, gun rooms and VendO changes also apply to supported
single-facility runs in those modes.

## Settings

Open **ConfiguR** in the game. There are two pages, each with a reset
button. Changes apply to the next level you load, except the map order, which
applies to the next run you start.

**Shuffle: Options** turns each feature on or off. Everything is on by default.
The first switch, **Facility Shuffle**, turns the whole mod off and gives the game's own facilities.

| Option | When it is off |
|---|---|
| Shuffle map order | Facilities appear in the game's own order. |
| Difficulty follows progress | Each map keeps its own enemies, so a late map can come first at full strength. |
| Better loot chances | Each map uses the loot the game gives it. |
| Gun rooms | No gun rooms are added, and the game's own ones have normal loot. |
| Only new blueprints | Machines can offer blueprints you already have, and the Habs machine stays as the game made it. |
| Keep taking blueprints | A machine locks after you take one chip, as in the original game. |

**Enemy multiplier** on the same page goes from 0 to 400 percent of the game's own
number and counts for every level. The default is 100. Level 5 has half as many again as the setting says. Bosses, key card
guards, staff and other characters built into a room always stay.

The size page has one slider per level of the run. Level 1 is the
first facility you enter, whichever map that is.

- **Shuffle: Size** — From -80 to 200 percent. The default, 0, is about the
  normal size of that level. If Warehouses, a big map, comes first, it is
  built about as large as the first level normally is. 100 is twice that size
  and -50 is half. A map that cannot get that small or large gets as close
  as it can (see below). The Bridge always keeps its size.

| Map | Smallest | Normal | Largest |
|---|---|---|---|
| Infected and Upper Reach | 2000 | 2200 | 5700 |
| Offices | 2900 | 3000 | 6200 |
| Warehouses | 2700 | 4200 | 9200 |
| Habs | 3700 | 3800 | 6300 |
| Stilts | 3900 | 4400 | 6400 |

These are averages in square metres. Without shuffling, the levels are normally
2200, 3000, 4200, 3800 and 4400, and the Bridge is about 600. So Habs or Stilts
as the first level is still larger than usual.

Large levels with 300 or 400 percent enemies can hold over 200 hostiles and
may run slowly. In single-facility runs, each map uses the level number it
has in the normal campaign.

## Install
1. In the RETUBED launcher, make sure BepInEx mods are turned on.
2. Download the zip from [Releases](https://github.com/LionManOfGod/RETUBED-FacilityShuffle/releases/latest).
   Do not extract it.
3. Close the game, add the zip through the launcher's mod list and press **Play**.

To remove the mod, turn it off or delete it in the mod list. Finish or
abandon a shuffled run first.

Turn on **Check for updates automatically** in the launcher to get new versions there. They come from this GitHub page.

## Play in co-op

It works with [RETUBED Co-op](https://github.com/LionManOfGod/RETUBED-Coop).
**Every player needs the same release zip.** Co-op compares each build's ID,
so a copy you compile yourself cannot join someone using the release, even
when the source is identical. Either everyone has the mod on or everyone
has it off.

With LionMan Coop 0.10.0 or later, the host's options, level sizes and enemy
settings apply to everyone. Older co-op versions ignore the options and keep
everything on.

## Known limits

- Version 1.12.0's added gun rooms passed layout checks against the game's
  room data. They still need more VR playtesting.
- If a gun room cannot fit safely, the mod skips it and writes a warning to
  the log.

## Build from source

Place this folder at `ModDev/FacilityShuffle` inside a RETUBED installation
with BepInEx enabled, then run `./Build.ps1` in PowerShell 7. The Python
scripts recreate and check the loot tiers. They read your installed game and
need the UnityPy package.

## License

The code is available under the [MIT License](LICENSE).
