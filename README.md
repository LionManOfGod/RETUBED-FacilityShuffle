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
  hostiles where there is space. The Bridge gets up to two extra guards.
- **Useful VendO machines** — Field machines offer blueprints you have not
  unlocked yet. Taking chips sets off one alarm per machine and no longer
  locks the other sockets.
- **Shorter openings** — Large maps are more compact when they come first.

The shuffled route and tiered loot apply to six-stage Campaign and Free Play
runs. Extra enemies, gun rooms and VendO changes also apply to supported
single-facility runs in those modes.

## Install

1. In the RETUBED launcher, make sure BepInEx mods are turned on.
2. Download the zip from [Releases](https://github.com/LionManOfGod/RETUBED-FacilityShuffle/releases/latest).
   Do not extract it.
3. Close the game, add the zip through the launcher's mod list and press **Play**.

To remove the mod, turn it off or delete it in the mod list. Finish or
abandon a shuffled run first.

## Play in co-op

It works with [RETUBED Co-op](https://github.com/LionManOfGod/RETUBED-Coop).
**Every player needs the same release zip.** Co-op compares each build's ID,
so a copy you compile yourself cannot join someone using the release, even
when the source is identical. Either everyone has the mod on or everyone
has it off.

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
