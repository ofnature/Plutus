<p align="center">
  <img src="images/icon.png" width="96" alt="Plutus icon">
</p>

# Plutus

**Your retainers' market stall, minded.** A Dalamud plugin for FFXIV that tracks every retainer listing across your characters, tells you when you've been undercut, prices new listings for you at the bell, and answers "what is this item and where do I get it" without leaving the game.

Built for players with several characters and retainers. NQ and HQ are always treated as two separate markets, it never prices below twice the vendor price or under one of your own other retainers, and **nothing is ever listed without your click**.

## Installation

Add this repository URL to Dalamud (`/xlsettings` → Experimental → Custom Plugin Repositories), then save:

```
https://raw.githubusercontent.com/ofnature/Daedalus/main/repo.json
```

Then install **Plutus** from the plugin installer (`/xlplugins`). `/plutus` opens the window.

One URL, whole family: the same repository also serves [Daedalus](https://github.com/ofnature/Daedalus), [Charon](https://github.com/ofnature/Charon) and the other plugins by the same author.

## Listings and undercut alerts

<p align="center">
  <img src="images/ui-listings.png" width="760" alt="Plutus window — Listings (mockup)">
</p>

Every listing of every character on this PC, grouped by character and retainer, with:

- **Mine** — your price · **Cheapest other** — the cheapest seller who isn't you, and how old that price is · **Fleet min** — the cheapest of your own retainers · **Median** — the median of recent sales of the same quality.
- **Status** — `OK`, `UNDERCUT` (someone else is more than 1% below you), `FLEET-HOLDS` (one of your other retainers already has the cheapest slot), `STALE` (that retainer hasn't been opened at a bell for 7 days).
- Listings are read when you open a retainer's sell list at a summoning bell; sales are picked up from the chat line.

Prices come from [Universalis](https://universalis.app) for your **home world**, checked every 10 minutes (5–240, or press **Check now**). When one of your listings is undercut you get a chat line with the item link; more than three at once become one summary line. Only the character that owns the listing posts it, so several clients don't repeat the same alert.

## Price panel at the bell

<p align="center">
  <img src="images/ui-sellpanel.png" width="620" alt="Plutus price panel beside the game's sell dialog (mockup)">
</p>

Opens beside the game's **Sell Item** dialog — for new listings and for **Adjust Price** — with the last sales, the cheapest other listing and three prices to pick from:

- **Split** — a third of the way from the recent sale price up to the cheapest listing (the default).
- **Median** — the median of recent sales of the same quality.
- **Undercut** — the cheapest other listing minus 1 gil.
- **Custom** — any price you type.

Every price is clamped: never below **twice the vendor price** (below that the panel says **VENDOR IT**), never under another of your retainers. A price button fills the game's price box; with **Confirm on click** on, the same click also presses Confirm — after checking the dialog still shows that item, quantity and price. You can change the quantity first, and **Retainer sells to vendor** sells an item that isn't worth listing.

## Item tooltips

<p align="center">
  <img src="images/ui-tooltip.png" width="360" alt="Game item tooltip with Plutus's lines (mockup)">
</p>

Hover any item: the tooltip adds how many you own and where — bags, armoury, saddlebag, retainers, free company chest and market listings — across every character on this PC, with how long ago each place was seen.

## Item window

<p align="center">
  <img src="images/ui-item.png" width="560" alt="Plutus item window (mockup)">
</p>

Right-click any item → **Item Info**, or `/plutus item <name>`:

- **Owned** — the tooltip's list, in full.
- **Market** — cheapest listing, your listings, median sold, sales in the last 7 days and last sale, for NQ and HQ separately.
- **Sources** — crafting recipes (with what you need and have), gathering and fishing, gil vendors, currency shops (tomestones, scrips, seals, FC credits), quest rewards (per-job relic steps included), monster drops, dungeon bosses and chests, FATEs, field-operation coffers, ventures, submarine and airship voyages, and items that contain it (lockboxes, desynthesis).
- **Gives** (what a lockbox or desynthesis yields, with odds), **Buys** (what a currency buys) and **Used in**.
- Item names inside the window open that item, with a back button. Right-click gear to **Try on** or **Compare**.

## Market Board from anywhere

<p align="center">
  <img src="images/ui-market.png" width="760" alt="Plutus Market Board section (mockup)">
</p>

Right-click an item → **Search Market Board**, or `/plutus market [name]`: up to 100 listings and 100 recent sales from Universalis, for your world or the whole data centre, with buyers and dates, an All / NQ / HQ filter and your own retainers marked **(yours)**. Browse by the market board's own categories, keep **favourites**, narrow by class and equip level, and see a **Charts** tab with sale prices and units sold per day. Read-only — nothing is bought or listed from here.

## Item Search

<p align="center">
  <img src="images/ui-search.png" width="760" alt="Plutus Item Search section (mockup)">
</p>

Every item in the game, owned or not (`/plutus search [name]`). Filter by name, category, rarity, class, item level, equip level and **patch**, and by can be HQ, tradable, on the market board, desynthable, dyeable, unique, craftable, sold by an NPC or in your favourites. Click a row for the item window; right-click to **Try on**, **Compare**, link it in chat, search the market board or copy its name.

## Gear Compare

Right-click gear → **Compare**: what you're wearing in that slot, beside up to six other pieces, stat by stat in the game's order, with the difference to the first column in green or red. HQ stats are used where an item can be HQ. (Melded materia isn't counted yet.)

## The window

One window with a section list — Listings, Market Board, Item Search, Settings, Debug — in a dark green and pale gold theme. **Minimize to tab** turns it into a small tab on the edge of the screen that opens on hover; it shares the screen edge with the other plugins of the family that have one.

## Works with Charon

[Charon](https://github.com/ofnature/Charon) can list the cheapest gear that gets a retainer a bigger venture haul, and asks Plutus what each piece costs on your home world. Click a price in Charon's list to open that item here. Any plugin can ask the same way: `Plutus.GetPricesJson(uint[] itemIds)` returns the cheapest listings per quality.

## Commands

| Command | What it does |
|---|---|
| `/plutus` | Open Plutus on Listings |
| `/plutus item <name>` | Open the item window |
| `/plutus market [name]` | Market Board section (part of a name searches) |
| `/plutus search [name]` | Item Search section |
| `/plutus settings` | Settings |
| `/plutus debug` or `/pdebug` | Debug section |

## Work in progress

Not in this version yet — planned, roughly in this order:

- **Fleet sharing over the LAN** (in this version, not yet tested between two PCs): with [Daedalus](https://github.com/ofnature/Daedalus) loaded and its LAN on, your clients on other PCs share their retainers and listings, so the fleet rules and the Listings view cover every machine. Switch: Settings → "Share listings with the other clients and machines" (on by default). If it doesn't reach the other PC, add that PC's retainers by name in Settings → Fleet retainers.
- **Sales** — a sales history with gil totals per day and week, per character and per retainer; sales made while you were offline, read from the retainer's sale history.
- **Faster undercut alerts** — Universalis's live feed instead of a check every few minutes, plus toast and sound alerts and snooze / ignore per item.
- **Reprice from the Listings** at the bell — Median / Undercut per row, and a step-through of every undercut listing on a retainer, one confirm each.
- **Sell with Plutus** — right-click an item in your bags to put it up for sale with the price panel's price already in.
- **Gear Compare** counting melded materia, and the item menus on chat links.

## Rules it keeps

- NQ and HQ are separate markets everywhere; one never stands in for the other.
- Never below another of your retainers; never below twice the vendor price.
- Nothing is listed without your click — no unattended loops.
- Each character's data is kept in its own files, so several clients on one PC don't overwrite each other.

## Building

```
dotnet build Plutus.sln -c Release
dotnet test Plutus.Tests
```

Release builds produce `Plutus/bin/Release/net10.0-windows/Plutus/latest.zip`.

## Licence

Copyright (C) 2026 ofnature

Plutus is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License,
version 3, as published by the Free Software Foundation. It is distributed in the hope that it will be useful, but
WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
See [LICENSE](LICENSE) for the full text.

If you give anyone a build of Plutus, give them this source (or a written offer of it) and the LICENSE file with it.

## Third-party data

`Plutus/Data/*.csv` is community drop data from
[LuminaSupplemental](https://github.com/Critical-Impact/LuminaSupplemental) (GPL-3.0), bundled unmodified and embedded in
the plugin. Details per file: [Plutus/Data/README.md](Plutus/Data/README.md). No code from LuminaSupplemental or
Allagan Tools is used.

Market prices come from the [Universalis](https://universalis.app) API at run time; nothing from it is bundled.

*Window images above are stylized mockups of the in-game UI; character, retainer and buyer names are made up.*
