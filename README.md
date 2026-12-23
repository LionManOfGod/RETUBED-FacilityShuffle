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
- **Loot tiers** — Guns, magazines and ammo are sorted into five tiers. Early
  stages have single shots and pocket guns. Later stages have rifles and
  automatic weapons. Gun drops come with ammunition that fits.
- **Gun rooms** — The mod tries to give every facility a gun room with one
  gun from the current tier and matching supplies.
- **More enemies** — Regular rooms and patrols get about twice as many
  hostiles where there is space. You can change this for
  each level.
- **Useful VendO machines** — Field machines offer blueprints you have not
  unlocked yet. Taking chips sets off one alarm per machine and no longer
  locks the other sockets.
- **Level size** — Make each level of the run smaller or larger.

The shuffled route and tiered loot apply to six-stage Campaign and Free Play
runs. Extra enemies, gun rooms and VendO changes also apply to supported
single-facility runs in those modes.

## Settings

Open **ConfiguR** in the game. There are three pages, each with a reset
button. Changes apply to the next level you load, except the map order, which
applies to the next run you start.

**Shuffle: Options** turns each feature on or off. Everything is on by default.

| Option | When it is off |
|---|---|
| Shuffle map order | Facilities appear in the game's own order. |
| Difficulty follows progress | Each map keeps its own enemies, so a late map can come first at full strength. |
| Tiered loot | Each map uses the loot the game gives it. |
| Gun rooms | No gun rooms are added, and the game's own ones have normal loot. |
| Only new blueprints | Field machines can offer blueprints you already have. |
| Keep taking blueprints | A machine locks after you take one chip, as in the original game. |
| Blueprint alarm | Taking a chip does not set off the alarm. |

The other two pages have one slider per level of the run. Level 1 is the first
facility you enter, whichever map that is.

- **Shuffle: Size** — The floor area you want, from 2000 to 6500 square
  metres, whichever map appears. The default, 0, keeps the map's own size.
  Results vary with the rooms each run picks, usually within about 15 percent.
  A map that cannot reach the number gets as close as it can (see below).
- **Shuffle: Enemies** — 0 to 400 percent of the game's own number. The
  default is 200. Bosses, key card guards, staff and other characters built
  into a room always stay, so 0 is quiet but not empty.

| Map | Smallest | Normal | Largest |
|---|---|---|---|
| Infected and Upper Reach | 2000 | 2200 | 5700 |
| Offices | 2900 | 3000 | 5000 |
| Warehouses | 2700 | 4200 | 6700 |
| Habs | 3700 | 3800 | 5000 |
| Stilts | 3900 | 4400 | 6400 |

These are averages in square metres. The Bridge is always about 600.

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

With LionMan Coop 0.7.2 or later, the host's options, level sizes and enemy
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
