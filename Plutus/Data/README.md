# Bundled data (not from the game)

All files: [Critical-Impact/LuminaSupplemental](https://github.com/Critical-Impact/LuminaSupplemental),
`src/LuminaSupplemental.Excel/Generated/`, **GPL-3.0**, fetched 2026-12-14, unmodified. Embedded in the plugin as
`Plutus.Data.<file>`; read by `Market/DropTables.cs` (ids only — names come from the game's sheets) and, for
`ItemPatch.csv`, `Market/ItemPatches.cs`.

| File | What | Their stated source |
|---|---|---|
| `SubmarineDrop.csv` | Item → submarine sector (`SubmarineExploration`) | Tracky (FFXIVGachaSpreadsheet) |
| `AirshipDrop.csv` | Item → airship sector (`AirshipExplorationPoint`) | see their README |
| `MobDrop.csv` | Item → monster (`BNpcName`) | Lodestone + Gubal |
| `FateItem.csv` | Item → FATE (`Fate`) | see their README |
| `RetainerVentureItem.csv` | Item → venture (`RetainerTaskRandom`), with odds | see their README |
| `DungeonDrop.csv`, `DungeonBossDrop.csv`, `DungeonBossChest.csv` | Item → duty (`ContentFinderCondition`) | see their README |
| `DungeonChest.csv`, `DungeonChestItem.csv` | Chest → duty, item → chest with odds | see their README |
| `FieldOpCoffer.csv` | Item → Eureka / Occult Crescent coffer type, with odds | see their README |
| `ItemPatch.csv` | Item id ranges → the patch that added them ("5.45"), 2.0 – 7.56. The same generated file, but taken on 2026-12-14 from the copy inside `LuminaSupplemental.Excel.dll` as shipped with Allagan Tools 1.15.1.1 (its other files are byte-for-byte the sizes of the ones fetched here), not fetched from GitHub | see their README |
| `ItemSupplement.csv` | Item ← source item: desynthesis, reduction, lockboxes, coffers… with odds. The `ItemSupplementSource` numbers are their enum of that name (`DropTables.YieldKind`) | see their README |

Because these files are GPL-3.0 and ship inside the plugin, Plutus as a whole is GPL-3.0 (root `LICENSE`, `README.md`).
Only data is used — no code from LuminaSupplemental or Allagan Tools.
To update: replace the files with newer copies from the same folder and change the date above.
