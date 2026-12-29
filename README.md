# CrossModCompat

Mod packs are prone to breaking. There are tons of mods out there for Valheim, most lists are usually pretty large, and when you have that many mods running chances are some of them are modifying the same things, are not accounting for each other's functionality, or simply have unpatched bugs in the mods themselves. CrossModCompat is here to fix those issues, as long as they're listed on this page.

All of the fixes in this mod will only activate if the mods they are intended for are installed. Otherwise, they do nothing.

## Coming from DeepNorthCompat

CrossModCompat is the successor to DeepNorthCompat under a new name. It has all of the same fixes, and your existing worlds and map pins carry over automatically, so filled pickaxe holes stay filled and pins keep their categories.

- **Remove DeepNorthCompat.** When you switch, take DeepNorthCompat out of your mod pack so you don't end up running both at once.
- **Settings.** Settings are now read from `BepInEx/config/CrossModCompat.cfg`. If you changed anything in the old `DeepNorthCompat.cfg`, set it again in the new file.
- **Diagnostics.** The `/dnc_mark` and `/dnc_report` commands are no longer part of this mod. They moved to a separate mod called DiagLayer, which uses `/dl_mark` and `/dl_report` instead.

## What to expect

- **Bug fixes only.** There are no progression, gameplay, or balance changes. It is entirely bug and compatibility fixes.
- **No setup.** Minimal config, with likely nothing you need to change on your side.
- **Safe on updates.** All fixes in this mod are based around specific releases of Valheim and each mod that is being patched (listed below). Should Valheim or any of the mods that are being patched be updated, the related fixes in this mod are disabled. This will allow Valheim and/or the mod(s) to run as the original author intended until a new update for CrossModCompat is released to support the new version(s).
- **Same version everywhere.** All servers and clients must be running the same version of CrossModCompat or clients will not be able to join.

## What mods are supported

All of the fixes in this mod are based around the exact mod versions listed below, as well as Valheim 1.0.32. If you don't have one of these mods installed, the related fixes do nothing. CrossModCompat supports Windows clients and dedicated servers running either Windows or Linux.

The "Runs on" column only shows where each fix runs. It does not show where CrossModCompat needs to be installed.

| Mod                                          | Version         | Runs on        | What it fixes                                                                                                                                                          |
| -------------------------------------------- | --------------- | -------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Valheim                                      | 1.0.32          | Client, server | The Craft and Upgrade tabs only play their click sound once. There are two performance fixes as well. Valheim skips repeated position updates once an object has stopped moving, and menu text only gets checked if it's visible. Animals and boats that another mod brings through a portal with you no longer get left behind. Your changes to the ground don't get lost right after another player leaves. If you open a chest right after someone else closes it, you'll also see what's actually in it. Items don't come back or disappear anymore when a chest or boat goes from one player to another, even if you have it open. |
| AAA Crafting                                 | 2.1.12 (Hexium) | Client         | If you use AAA Crafting to change your crafting speed, the Forge of Potential will use that speed too. AAA Crafting has a bug where old recipes are still in the Upgrade tab even though you can't see them. If you've been playing for a while you can end up with enough of these to slow down the crafting menu. CrossModCompat removes them when the list refreshes. |
| AdvancedTerrainModifiers                     | 1.6.2           | Client, server | Precision raising and smoothing now account for ground you've carved out with HearthBelow. If you use Heightmap Unlimited JvL, precision raising will also respect its height limits. Players who dig or build up the ground next to each other no longer undo each other's work. Your mouse wheel also works on the precision tools again if you have ValheimPerformanceOptimizations installed. |
| AirAnimals                                   | 0.3.2           | Client, server | If you set a creature to drop 1 to 3 items, it can now drop any amount in that range. Previously it would always drop 1. |
| AzuCraftyBoxes                               | 1.8.28 (Hexium) | Client, server | You can craft from a chest that another player owns. If you also have ImpactfulSkills installed, it will account for the quality of the ingredients in your chests. With PlanBuild, plans use up the materials from any chest. |
| AzuExtendedPlayerInventory                   | 2.6.6 (Hexium)  | Client         | Your character preview no longer starts over every time a nearby player or creature changes equipment. |
| AzuWorkbenchTweaks                           | 1.0.8 (Hexium)  | Client, server | With ValheimCommunityPatch installed, the workbench range you set also keeps creatures out of a base that isn't loaded yet. |
| Backpacks                                    | 1.3.10 (Hexium) | Client         | MagicRevamp uses Backpacks for its spellbook. The fixes that deal with items in your spellbook need this version of Backpacks installed. |
| BetterMap                                    | 1.1.1           | Client, server | Fixes errors when you reload a world, pins losing their categories, and issues with portal and vehicle pins. If you use CartographySkill, your skill level will also determine how much of the map you reveal. |
| CartographySkill                             | 3.2.0           | Client         | Your Cartography skill still determines how much of the map you reveal if you have BetterMap installed. |
| FarLands                                     | 1.7.6           | Client         | Distant terrain respects the height limits from Heightmap Unlimited JvL, and distant buildings show up as intended with ValheimPerformanceOptimizations. Grass also follows ground you've carved out with HearthBelow instead of floating. When you leave a dungeon, the distant land comes back. |
| HearthBelow                                  | 0.7.1 (Hexium)  | Client, server | Fixes an issue where you could dig a hole with a pickaxe, fill it back in with the Hoe, and come back to find the hole there again the next time the area loads. Grass will also follow the ground you've dug out if you have FarLands or SteadyFrame installed. It also ends up on top of the ground after you raise or lower it near a hole. |
| Heightmap Unlimited JvL                      | 2.0.2           | Client, server | The height limits you set in Heightmap Unlimited JvL now apply to precision raising in AdvancedTerrainModifiers as well as the terrain FarLands shows in the distance. |
| ImpactfulSkills                              | 0.29.0          | Client, server | Fixes crafting quality with AzuCraftyBoxes, cart weight with UsefulPaths, and planter growth with OdinArchitect. If you also use ReforgedPotential then the Forge of Potential will also show the correct upgrade chances. On a boat, everyone's Voyager skill counts, and whoever is steering gets the main bonus. |
| MagicRevamp                                  | 1.5.1           | Client         | Fixes an issue with items going missing or being duplicated when you add scrolls to your spellbook or take them out. Cycling through spells will now show the correct spell in the preview, casting uses the amount of eitr it should, and the crosshair works again. A failed teleport will no longer mark the return home portal to be removed. With My Little UI installed, the ammo count also tells you how many scrolls are left for the spell you have selected. The key for the next spell no longer opens the quick menu, and the name of your spell shows up again after you rejoin. In multiplayer, woodcutting and mining spells work the same on trees and rocks near other players, and you can always send your own summons away. |
| MultiUserChest                               | 0.6.2           | Client, server | Fixes an issue where a chest could stop showing items being added or removed if it changed owners while you had it open. Items you put into a chest on a dedicated server, or eat straight out of a chest, no longer disappear when someone else is using that chest too. |
| My Little UI                                 | 1.2.35          | Client         | Fixes the ammo count being redrawn even when the number stays the same. For MagicRevamp staffs, the number shown is how many scrolls you have left in your spellbook for the selected spell. It also fixes an error when the sapling you're looking at disappears. |
| Network                                      | 1.1.1           | Server         | If you also have Zen.ModLib installed, your dedicated server will only use Network's `Adaptive ZDO Scheduler` to send world updates. Otherwise, Zen.ModLib makes the server look for them a second time whenever it lags. |
| NoBuildDust                                  | 1.0.7 (Hexium)  | Client         | Fixes an issue where placing pieces from PlantEverything would still kick up dust after you joined a server. |
| NoCultivatorDust                             | 1.0.7 (Hexium)  | Client         | Fixes an issue where placing pieces from PlantEverything would still kick up dust after you joined a server. |
| NoSmokeStayLit                               | 2.4.4           | Client, server | Changing the mode of a fire now works even if the server or another player owns the fire. It also fixes errors from fires while you leave a world. |
| OdinArchitect                                | 1.9.6           | Client, server | With ImpactfulSkills installed, plants in planters no longer keep the farming skill's heat and cold protection after it is turned off. Its elevators no longer cause an error when what you're looking at disappears. |
| OdinShip                                     | 0.8.8           | Client, server | Fixes several issues with rowing canoes, ships that have been renamed or changed their look, ammo for the WarShip, ship hotkeys, and feeding the FishPress. You can also place the Decorative Ship Construction build piece inside a HearthBelow cave without it removing the ceiling above the piece. |
| PlanBuild                                    | 0.20.0          | Client         | With AzuCraftyBoxes installed, plans no longer get free materials from chests that another player or the server owns. |
| PlantEasily                                  | 2.3.1           | Client         | If a plant requires several ingredients, the planting grid will only show that you can plant it if you have enough of each one. It also won't let you plant the whole grid for free anymore after you pick something up. |
| PlantEverything                              | 1.21.4          | Client         | NoBuildDust and NoCultivatorDust both remove placement dust, but PlantEverything can bring it back when you join a server. The dust will now stay off for those pieces too. |
| Quick Stack - Store - Sort - Trash - Restock | 1.4.16          | Client, server | When you quick stack or restock, the mod checks what's in each nearby chest first. If one of those chests has just changed owners, quick stack and restock won't skip items that should have been moved. |
| QuickTeleport                                | 2.0.9           | Client         | Fixes an endless loading screen when you go to a portal that faces a slope. |
| ReforgedPotential                            | 2.0.13          | Client         | The Forge of Potential can take the item you're trying to upgrade before it even gets the ingredients from your chest. The upgrade now waits until the forge has what it needs. If you use ImpactfulSkills, you won't see two different sets of upgrade chances anymore. You also can't get an upgrade for free by dropping your idol while it's running. |
| RuneMagic                                    | 1.5.1           | Client, server | Using a water-walking rune can cause boats and other things near the ice to disappear. CrossModCompat fixes the ice, as well as a memory leak from expired runes and an issue where RuneMagic reads a piece's name repeatedly. With HearthBelow installed, you can also use the Foundation Rune to fill in pickaxe holes. Portals next to another player's ice finish loading. |
| SeaAnimals                                   | 0.3.9           | Client, server | Creatures can now drop the full range of items you set in the config. Previously, a drop set to 1 to 3 would always give you 1. |
| StarLevelSystem                              | 1.38.0          | Client, server | The extra creatures it adds stay out of your base. If you use ValheimCommunityPatch, trolls that come for the Love Potion have at least one star. |
| SteadyFrame                                  | 1.3.10          | Client         | If you dig out the ground with HearthBelow, you won't have grass floating where the ground used to be. If you use ValheimPerformanceOptimizations, building pieces will keep their support while the pieces they depend on are still loading. |
| TeleportBoats                                | 0.1.9           | Client         | Your boat lands on the water when it goes through a portal with you, no matter how long you've been playing. |
| TeleportEverything                           | 3.0.20          | Client         | Your gameplay hotkeys no longer activate while you have the TeleportEverything settings open. |
| UsefulPaths                                  | 1.1.1           | Client, server | Nearby players and creatures no longer interfere with your path effects. If you use ImpactfulSkills, your Hauling skill still reduces cart weight while you're on a path. |
| Valheim Visuals                              | 1.5.1           | Client         | Fixes how normal maps are displayed when ValheimPerformanceOptimizations is installed. |
| ValheimCommunityPatch                        | 0.52.2          | Client, server | The Craft and Upgrade tabs keep their click sound cooldown and controller vibration. Workbench upgrades and the range you set in AzuWorkbenchTweaks keep creatures out of a base that isn't loaded yet, its Love Potion works with StarLevelSystem, and digging doesn't leave a step in the ground. |
| ValheimPerformanceOptimizations              | 2.5.3           | Client, server | After you raise or lower the ground, the grass will grow at the new height. Buildings will now show up at the distance they should with FarLands installed. If you're using SteadyFrame, pieces of a building could lose support while the building was still loading. This mod fixes that as well as an issue where Valheim Visuals would only apply your normal map settings to some of the materials. Zen.ModLib's attack animation fix will work with ValheimPerformanceOptimizations as well, and ValPerfMonitor no longer breaks the game when it measures ValheimPerformanceOptimizations. You can use your mouse wheel on the precision tools from AdvancedTerrainModifiers again, and you won't sink into ground that has just been changed. |
| ValheimTune                                  | 0.7.10          | Client         | ValheimTune is intended for dedicated servers. If you include it in a mod pack that your players also use, CrossModCompat will disable it on Windows clients and leave it enabled on the server. |
| ValPerfMonitor                               | 1.0.4, 1.6.1    | Client, server | With ValheimPerformanceOptimizations installed, your character no longer gets stuck respawning when you leave a world and then join back while ValPerfMonitor is installed. |
| Zen.ModLib                                   | 1.15.3          | Client, server | Fixes attack animations when you have ValheimPerformanceOptimizations installed. Zen.ModLib also won't make a dedicated server look for world updates a second time when it lags while Network's `Adaptive ZDO Scheduler` is on. |

- **Hexium versions.** If a version has "(Hexium)" next to it, you will need to get that version from Hexium. The one on Thunderstore is an older version of the mod.
- **Exact files only.** Each fix checks the published DLL for the mod instead of only checking its version number. If a DLL has been modified or repackaged while still using the same version number, the related fixes in this mod will be disabled.

## Install

Use either method:

- **Mod manager (Gale recommended):** install CrossModCompat like any other mod, and let it install the dependencies for you.
- **Manual:** install BepInExPack_Valheim then install ConditionalConfigSync (v1.0.11 or newer). After that, just extract the archive so that the dll is located at `BepInEx/plugins/CrossModCompat/CrossModCompat.dll`.

Once installed on the server and all the clients, just restart your game/server.

## Check that a fix is on

Once the game/server starts, open the `BepInEx/LogOutput.log` file (or check your console) and look for anything that has "CrossModCompat" in it. It will tell you the state of each group of fixes, for example:

```
OdinShip.Construction: APPLIED; decorative ship construction no longer reshapes terrain, and its supports collide.
Drops.SeaAnimals: SeaAnimals absent; inactive.
```

| Status | Description |
| ------ | ----------- |
| `APPLIED` | The fix is turned on. |
| `inactive` | Either the mod it's fixing is not installed or it's running on a server and this fix is meant to not be turned on for servers (this is not an error) |
| `NOT APPLIED` | The fix is turned off, the reason why will be in the same line. |
| `NO LONGER APPLIED` | The fix turned itself off after startup due to another mod modifying the code it depends on. |

## Fixes

Fixes for Vanilla Valheim are listed first, followed by fixes for each mod in alphabetical order. Any heading that has multiple mods joined together with a `+` contains cross-mod fixes.

### Vanilla Valheim

These fixes do not require any other mods. The ones for animals, boats, sharing chests, and the ground also run on the server, the others only run on clients.

- **Craft and Upgrade tab sound.** Clicking the Craft or Upgrade tab in a crafting menu causes the click sound to play twice. This mod fixes the sound so that it only plays once, while still keeping the vanilla button's sound cooldown and controller vibration. ValheimCommunityPatch also fixes this same issue, but removes the controller vibration and cooldown reset from these two tabs. If ValheimCommunityPatch is installed, this mod will handle these two tabs instead so that both the vanilla controller vibration and cooldown reset are kept.
- **Idle network sync.** Valheim constantly updates the position and rotation of an object that is being controlled by another player or the server, even if the object has not moved. This mod fixes this so that the updates are skipped while nothing has changed. Normal syncing will resume whenever new network data arrives, the object moves, or its physics wakes back up.
- **UI text refresh.** Whenever UI text is refreshed, Valheim collects every label under the panel, including the hidden ones, before discarding all of the hidden ones. This mod changes this so that only the visible labels are collected, allowing the same labels to be refreshed with less work.
- **Animals and boats at portals.** Some mods let you bring animals or a boat through a portal. For that, your game has to own them first. If an older update is still on its way, Valheim gives them back to their old owner, and they stay behind. The server can also give them to another player while you're still on the loading screen. This mod fixes this so that they stay yours until you arrive, unless someone else uses them before that.
- **Opening a chest someone just closed.** Valheim checks for changes in a chest once a second, and it stops checking when you open it. If you open a chest right after another player closed it, you can see the items from before they changed anything. The first item you move then saves that old list, which can delete items or give you a second copy of them. The same thing can happen when another mod takes items out of a closed chest, like when you're building with materials from nearby chests. This mod loads the latest contents as soon as your game hears about them.
- **Sharing a chest or a boat.** Whenever you change something in a chest or on a boat, your game sends the whole list of what's in it. If someone else changed it and your game hasn't heard about that yet, your old list replaces theirs, which can delete items or give one of you a second copy. This mod keeps track of which list each change was made to, so an old one can't replace a newer one. If someone changes a chest while you have it open, you'll also see that right away.
- **Losing a chest you have open.** If the server or another player takes over a chest or a boat while you have it open, its window goes away but your inventory stays open. When you Ctrl-click an item then, it still leaves your inventory, but it never gets saved in the chest and is gone. This mod fixes this so that the item stays in your inventory.
- **Digging after someone leaves.** Valheim lets one player's game save every change to the ground around it. If that player leaves the world or goes through a portal, your changes can still go to them for a moment, and nothing happens when you swing your pickaxe or use your Hoe. This mod sends those changes to someone who's still there.

### AAA Crafting

- **Forge of Potential speed.** AAA Crafting lets you change how long crafting takes, but the Forge of Potential still uses its own upgrade time even if you have `Override Crafting Speed` turned on. This mod makes the forge use AAA Crafting's `Crafting Speed` for upgrades too. Your crafting skill still speeds up the upgrade. To keep the forge's usual upgrade time, just turn off `Forge of Potential speed` under Settings.
- **Upgrade tab slowdown.** Every time the Upgrade tab refreshes, AAA Crafting hides the recipes that are no longer on the page. They're still in the menu though, and if you've been playing for a while you can end up with thousands of them slowing it down. This mod removes the old entries when the list refreshes, while still keeping the recipe you had selected. Changing pages, filtering recipes, and using your favorites all work the same as before.

### AdvancedTerrainModifiers

- **Working on the ground together.** Valheim lets the owner of an area save everyone's changes to the ground, so nothing gets lost. AdvancedTerrainModifiers makes you the owner each time you use a tool instead. If two of you work next to each other, you both save your own version of the ground, and one of you loses what you did. This mod leaves the area with its owner and sends along the radius, sharpness, and height you picked for your tool.

### AdvancedTerrainModifiers + HearthBelow

- **Precision tools inside pickaxe holes.** If you use a precision tool inside a hole you've dug with HearthBelow, HearthBelow takes over and changes your brush from a 1-meter square to a half-meter circle. If you're raising the ground it will raise it by at least 0.1 m even if you set it to less than that. Setting it to 0 will actually flatten the ground. This mod keeps the square brush from AdvancedTerrainModifiers and lets you raise the ground by the amount you set, including leaving the ground where it is if you have it set to 0.

If you're using precision raising or smoothing over a hole you've dug, the fixes for those are listed under HearthBelow.

### AdvancedTerrainModifiers + Heightmap Unlimited JvL

- **Height limits for precision raising.** If you change your height limits in Heightmap Unlimited JvL, the precision tool in AdvancedTerrainModifiers will still stop at the vanilla limits when you raise the ground. The tool will now use the height limits from Heightmap Unlimited JvL too. If HearthBelow takes over the edit, the ground can only be raised as far as HearthBelow allows. AdvancedHeightMap already handles the limits for this tool, so if you have that mod installed this fix does nothing.

### AirAnimals

- **Creature drop ranges.** AirAnimals uses the minimum number of items you've set for a creature drop as the maximum as well. If you set a creature to drop 1 to 3 items, it will always drop 1. This mod fixes this so that both numbers are used and the creature can drop 1, 2, or 3 items as intended.

### AzuCraftyBoxes

- **Crafting from a chest owned by another player or the server.** Whenever you craft something using ingredients from a chest that another player or the server owns, AzuCraftyBoxes removes the ingredients and saves your copy of that chest. If another player had just put an item in that chest, saving your older copy can cause that item to disappear. This makes your game ask for ownership of the chest first. AzuCraftyBoxes will only take the ingredients once your game owns the chest and has the latest copy of its contents. If the request is denied or times out after 8 seconds, the craft is cancelled before any ingredients are used and a message explains why.
- **Vanilla chests.** This fix only applies to crafting and upgrading with ingredients from vanilla chests, even when crafting several items at once. AzuCraftyBoxes will still handle backpacks, drawers, building, and automatic feeding the same way it did before.

### AzuCraftyBoxes + ImpactfulSkills

- **Ingredient quality when crafting from chests.** ImpactfulSkills only checks the ingredients in your inventory when it determines their quality for a craft. This can cause the crafting menu to show the wrong bonus, since the ingredients AzuCraftyBoxes takes from a chest can be a different quality than the ones in your inventory. This mod makes ImpactfulSkills check the chests you can craft from as well, so that the bonus shown in the menu and the one applied to the item both use the quality of the actual ingredients. If another player uses up those ingredients while your game is still waiting for the chest, the craft is cancelled so that you don't lose better ones. If the craft fails, this mod puts the ingredients back and restores your inventory to the way it was before you started crafting.
- **AAA Crafting quality preview.** Holding the modifier key in AAA Crafting allows you to craft several items at once. The quality shown in the crafting menu still applies to a single craft.

### AzuCraftyBoxes + PlanBuild

- **Free materials from chests.** When you add materials to a plan, PlanBuild can take them from the chests AzuCraftyBoxes finds nearby. It doesn't save the chest afterwards though, and Valheim only does that by itself if your game owns the chest. If another player or the server owns it, the materials would show up in the chest again and you'd get them for free. This mod saves the chest so that the materials are used up.

### AzuExtendedPlayerInventory

- **Inventory character preview.** Whenever another player or creature nearby equips or removes an item, the animation on your character preview starts over. This mod makes the preview ignore equipment changes on other players and creatures. Changing your own equipment will still update the preview, including the stance for the weapon you are holding.

### BetterMap

- **Logging back into a world.** BetterMap keeps some of your map data after you log out, which can cause errors if you open a world again without closing Valheim first. Anything you discover just before your character saves can be missing the next time you play. BetterMap will now save those discoveries before Valheim saves your character, then clear out the map data when you log out. If you cancel and keep playing, BetterMap keeps your map data too.
- **Map pin categories.** BetterMap saves the number of the slot a pin's category is in. The categories can end up in different slots the next time you play, so a pin you saved for foraging can show up on your map as a dungeon. This mod saves the category itself so the pin shows up correctly when you load the world again or share it at a cartography table. For older pins, this mod checks the name on the pin against BetterMap's record of what you discovered there. It only changes the category if there's a single match.
- **Renaming a portal.** When you change the name of a portal, BetterMap looks for the nearest matching pin, removes it, and puts a new one on your map. If another player changes the name, you can still see the old name on your map. BetterMap will now rename the pin for that portal whenever either of you changes it. Since it's still the same pin, it keeps its author, owner, and check mark.
- **Destroying a portal.** If BetterMap added a pin for a portal, destroying that portal will now remove the pin from your map too. That includes portal pins you copied from a cartography table, even if you also have a pin of your own in the same spot. You'll still have the one you placed yourself.
- **Sharing portal pins.** If you get a portal pin from a cartography table and then visit that portal yourself, BetterMap will now see that you already have a pin for it and skip adding another one. If you read the table again later and lose the shared pin, BetterMap will add one of your own the next time you visit the portal. If you removed the automatic pin yourself, BetterMap won't put it back.
- **Vehicles on the map.** BetterMap pins where a vehicle is and which way it's facing once a player goes near it. If you're not with it, and another player takes the vehicle somewhere, the map doesn't redraw so the pin will still be sitting where you last saw it. This patch redraws the map whenever the vehicle moves or turns so you can actually track and see its location live.

### BetterMap + CartographySkill

- **Revealing the map as you explore.** If you have BetterMap installed with CartographySkill, increasing your skill won't reveal any more of the map around you. BetterMap has its own setting for how much of the map you reveal, and it overrides the distance CartographySkill gives you. With this fix, how much you reveal depends on your CartographySkill level and settings again.

### FarLands

- **Distant land after a dungeon.** FarLands gets rid of distant land it no longer needs, but Valheim still tries to update it when you enter or leave a dungeon. That causes an error, and the rest of the distant land can stay hidden after you come back out. This mod fixes this so that Valheim forgets about the land FarLands got rid of.

### FarLands + Heightmap Unlimited JvL

- **Raised and lowered ground in the distance.** FarLands uses the vanilla limit of 8 m when it builds the terrain you see in the distance. If you raise or lower the ground past that limit with Heightmap Unlimited JvL, you can see the ground change height as you get closer. This affects buildings and trees on that ground too. FarLands will now use your limits from Heightmap Unlimited JvL when it builds the distant terrain.
- **Changing the height limits for a world.** FarLands saves the distant terrain, buildings, and forests for the next time you open that world. If you change how far you can raise or lower the ground, FarLands will now keep the scenery for those limits in its own copy. Reopen the world after changing the limits so FarLands can rebuild the scenery.
- **FarLands without Heightmap Unlimited JvL.** If you're using FarLands without a mod that changes the height limits, this fix uses the same 8 m limit as vanilla. FarLands will build a new copy of the distant scenery the first time you open each world with this mod installed, but everything will look the same as before.

### FarLands + ValheimPerformanceOptimizations

- **Buildings in the distance.** ValheimPerformanceOptimizations draws groups of building pieces together. When FarLands hides a building to show its distant version, ValheimPerformanceOptimizations keeps drawing the pieces in that group. This mod makes sure the pieces stay hidden until you get close to the building again, even if ValheimPerformanceOptimizations adds them to a group after FarLands has already hidden them.
- **Building detail at a distance.** As you move away from a building, Valheim swaps the building pieces out for less detailed versions. FarLands lets you change the distance at which this happens, but if ValheimPerformanceOptimizations groups several pieces together they'll still switch at the old distance. The grouped pieces will now use the distance you set in FarLands as well.
- **Building piece types.** FarLands can get the type of a building piece wrong if you have ValheimPerformanceOptimizations installed. When ValheimPerformanceOptimizations draws a building piece it uses copies of the original materials, so those copies are what FarLands ends up checking. This mod makes FarLands use the original materials instead of the copies when it determines the type.

### HearthBelow

- **Filling in pickaxe holes.** Using the Hoe to level, raise, or smooth the ground over a HearthBelow hole makes it look like the hole has been filled in, but HearthBelow only saves the original hole. This causes the hole to come back the next time the terrain loads. This mod fixes this so that HearthBelow also saves the part you filled in. The same fix applies to precision raising and smoothing from AdvancedTerrainModifiers and the Foundation Rune from RuneMagic.
- **Dig limit.** Filling in a hole counts toward HearthBelow's dig limit for that zone. If you've already reached the limit, you will not be able to fill in any more of the hole.
- **Removing this mod.** HearthBelow keeps a copy of the original hole even after you fill it in. If a player or server loads the world without CrossModCompat installed, the original hole will appear again.

- **Grass near a hole.** After you raise or lower the ground close to a hole, HearthBelow takes a moment to rebuild it, but Valheim puts the grass back right away. The grass can end up buried or floating. This mod makes the grass wait until HearthBelow is done.

### HearthBelow + FarLands / SteadyFrame

- **Grass over pickaxe holes.** When GPU grass is enabled in FarLands or SteadyFrame, digging a hole with HearthBelow can leave the grass floating at the original ground height. This mod fixes this so that GPU grass uses the ground height from HearthBelow when cultivating grass over the hole. GPU grass drawing and your grass distance setting still work.

### ImpactfulSkills

- **Voyager skill on a boat.** ImpactfulSkills can only see your own skills, so it treats everyone else on your boat as if they had no Voyager skill. It also uses the skill of the player who owns the boat, even if someone else is steering. This mod fixes this so that the player who is steering gives the boat the main bonus, and everyone else on board adds the bonus for skilled friends.

### ImpactfulSkills + OdinArchitect

- **Plant growth limits.** ImpactfulSkills can let plants grow in any biome and ignore heat and cold. With OdinArchitect installed, plants in its planters can keep those benefits after the farming bonus is turned off. This mod fixes this so that the plants follow their usual growth limits again.

### ImpactfulSkills + ReforgedPotential

- **Upgrade chances at the Forge of Potential.** ReforgedPotential shows you the upgrade chances you set in its config, even when your Forging skill changes them. This leaves you with two different sets of chances for the same upgrade. This mod fixes this so that you only see the chances the forge actually uses. You'll still see how many materials you get back if the item breaks and whether you get your idols back.

### ImpactfulSkills + UsefulPaths

- **Hauling skill on paths.** Pulling a cart onto a path causes UsefulPaths to change the weight of the cart, removing the weight reduction from your Hauling skill. This mod changes this so that UsefulPaths sets the cart weight first, allowing ImpactfulSkills to apply your Hauling skill to the new weight.

### MagicRevamp

If you only have MagicRevamp installed, the crosshair and return-home portal fixes will still run. MagicRevamp uses Backpacks to store the items in your spellbook, so for the rest of these fixes you'll also need Backpacks 1.3.10. The fixes for the quick menu, the spell name, woodcutting and mining spells, and summons don't need it either.

- **Removing scrolls from your spellbook.** When MagicRevamp takes a scroll from your spellbook, it can take that scroll twice, or remove a whole stack of other items from your inventory or a chest. MagicRevamp will now only take the scrolls it needs from your spellbook, and it won't take the same one a second time. It will also only check your own inventory when it looks for the book.
- **Putting crafted scrolls in your spellbook.** When you craft a scroll, MagicRevamp moves it from your inventory to your spellbook. Moving the scroll this way can sometimes give you a second copy of the scroll, cause it to lose its item data, or cause the move to fail with an error. This mod fixes this so that the scroll you crafted is moved to your spellbook with all of its item data. If your spellbook is full, the scroll will stay in your inventory.
- **Eitr cost when casting a spell.** MagicRevamp uses the base eitr cost of your staff when you cast a spell. If you switch to a spell that costs less or more than that, you're still paying the same amount each time you cast it. Your staff will now use the eitr cost of whichever spell you have selected.
- **Switching spells.** When you cycle through your spells, MagicRevamp can pick a scroll you have on your hotbar. The next spell you see in the preview can also be different from the one you get when you switch. This mod skips over your hotbar scrolls and puts the spells in the preview in the same order you get them in when you switch.
- **Quick menu.** The key for the next spell is `G` by default, and Valheim uses the same key for its quick menu. Each time you switch spells, that menu opens too. With this fix, the menu stays closed while you're holding a spell staff. If you use a different key for either one, both work the same as before.
- **Spell name after joining again.** If you leave a world and join again without restarting Valheim, the name of your selected spell is missing until you switch to another one. MagicRevamp will now show it right away.
- **Woodcutting and mining spells in multiplayer.** Valheim lets one player's game look after each tree and rock. If that isn't yours, your spells hit it as if they had the lowest tool tier, so they do less damage or none at all, and you don't get any better at Wood Cutting or Pickaxes. They can also hurt creatures, which they aren't supposed to do. With this fix, your spells do the same no matter whose game looks after the target.
- **Sending summons away.** After you leave a summon behind and come back, another player's game may be looking after it. MagicRevamp then won't let you send it away anymore, and the other player can send it away instead. This mod fixes this so that a summon always listens to the player who summoned it.
- **Crosshair color.** MagicRevamp sets the color of your crosshair even when Valheim is already changing it. This mod lets Valheim change the color of your crosshair the same way it normally would, while still showing the spell overlay from MagicRevamp.
- **Return-home portal.** If you try to teleport home and the game denies the teleport, MagicRevamp still marks the portal to be removed as if you had gone through it. MagicRevamp will now only mark the portal for removal once the game accepts the teleport.
- **Spell count with My Little UI.** When you have a spell staff equipped, My Little UI looks in your inventory to see how many of the selected spell you have left. It misses the ones you're carrying in your spellbook. If the spell you selected is in your spellbook, My Little UI will now get the count from there.

### MultiUserChest

- **Chest contents in multiplayer.** If another player or the server takes ownership of a chest you have open, your game can leave the chest marked as in use. While the chest is marked as in use, you can still see an item another player has already taken out. This mod clears the mark when MultiUserChest is about to update the open chest so you can see what's in it now. Closing the chest will clear it too, even if you don't have MultiUserChest installed.
- **Putting items into a shared chest.** When you put an item into a certain slot of a chest that the server owns, the chest shows the item but a dedicated server never saves it. The item is gone the next time the chest loads. This mod fixes this so that it gets saved right away.
- **Eating from a shared chest.** If you eat something straight out of a chest while someone else puts another item in that slot, the other item gets taken out instead and disappears. The same happens if you're already too full to eat. This mod puts the item into your inventory, or drops it next to you if there's no room.

### My Little UI

- **Ammo count on the hotbar.** Whenever the hotbar updates, My Little UI draws the number showing how much ammo you have left, even if you haven't used or picked up any ammo. This mod lets My Little UI skip that part of the update when it would just draw the same number again. Bait still uses My Little UI's usual count.
- **Time left to grow.** If the sapling you're looking at grows up or gets destroyed at that moment, My Little UI still tries to show how long it has left, which causes an error. This mod skips the text when the sapling is gone.

If you're using a spell staff from MagicRevamp, the fix for how My Little UI counts your spells is listed under MagicRevamp.

### Network + Zen.ModLib

- **Sending world updates on a dedicated server.** Network's `Adaptive ZDO Scheduler` and Zen.ModLib's `SendToPeers Sync` setting both change how the server sends world updates to players, and they're on by default. As long as the server runs smoothly, only Network's version sends anything. When the server lags and a frame takes longer than 50 ms, Zen.ModLib makes the server look for updates a second time, which is extra work at the worst moment. This mod fixes this so that Zen.ModLib's version doesn't run while Network's scheduler is on. If you turn `Adaptive ZDO Scheduler` off in Network's config, Zen.ModLib's version will start working again without having to restart the server.

### NoSmokeStayLit

- **Changing fireplace modes.** If you try to change the mode on a fireplace that another player or the server owns, nothing happens. This mod makes your game take ownership of the fireplace first, the same way NoSmokeStayLit already does when you change the mode on a smelter.
- **Leaving a world.** Fires that are still burning while you leave a world, or while the server shuts down, cause errors because NoSmokeStayLit asks for the weather when it's already gone. This mod makes NoSmokeStayLit skip those fires.

### OdinArchitect

- **Elevators.** If what you're looking at disappears while you're near an elevator, for example an item you just picked up, the elevator causes an error. This mod makes the elevator wait until you're looking at something else.

### OdinShip

- **Canoe rowing in multiplayer.** When you row a canoe, OdinShip does not check who owns it, so any other player or server that has the canoe loaded will also try to move their copy of it. This mod fixes this so that only the player or server that owns the canoe applies the rowing force. The force will also use Valheim's own ship physics step instead of Unity's default fixed timestep.
- **Ship nameplates.** If a ship has a nameplate and is renamed, only the player who owns the ship will see the nameplate updated, all others that come near the ship will see the old name of the ship. This mod makes it so that whenever a ship is renamed, everyone near the ship will see the new name of the ship.
- **Ship looks.** When someone changes a ship's figurehead, sail, shields, or hull, other players can still see the old look. This happens when the message about the change arrives before the change itself. This mod makes the ship update once the new look has arrived.
- **WarShip turret ammo.** If you have the turret set to return its ammo, destroying the turret on its own will give you the ammo back. If you destroy the WarShip with the turret still attached, you lose the ammo. This mod fixes this so that destroying the ship returns the same ammo as destroying the turret.
- **Ship and turret controls.** It was possible to trigger ship customization and turret mode while typing in a text box by pressing G, H, J, K, L and T keys. Now the game will ignore these keys when typing, or when you have the map, radial menu or text viewer open. G also opens Valheim's quick menu, and pressing it on a ship will still work. T no longer opens the emote menu while you look at a ship's cannon, so it only changes the cannon's mode.
- **Feeding a FishPress by hand.** If another player or the server took ownership of a FishPress while you were adding a fish to it manually, OdinShip would remove a fish from your inventory, even though the fish wasn't added to the press. Before taking the fish, this mod now checks that the FishPress's current owner can handle the request, and returns the fish once you have room if it gets rejected. Unconfirmed deliveries aren't refunded automatically, and any pending refund is lost if you log out or restart.
- **Decorative Ship Construction.** By placing this item on ground that was already raised (for example, 5 meters), it would raise the ground again by the same amount. Also, by placing this in a cave it was possible to lower the ground above you and remove the roof of the cave. With this mod, placing this Decorative Ship Construction item will no longer change the ground, and its supports are now solid so you can't walk through them or miss them with the hammer. Previously placed pieces will be corrected the next time the area loads.

### PlantEasily

- **Planting grid cost.** If the item you were planting required more than one ingredient, the plant grid only checked the quantity of the first ingredient. Now the grid will check all of the ingredients and highlight the places where you can't afford to plant.
- **Planting for free.** If something in your inventory changed while you held the cultivator still, for example because you picked up a branch, the grid showed every place as plantable until you moved it. If you planted right then, you got the whole grid, even if you only had seeds for 2 plants, and also in places where nothing can grow. Now the grid checks every place again when your inventory changes.

### PlantEverything + NoBuildDust / NoCultivatorDust

- **Placement dust.** PlantEverything rebuilds its bushes, pickables, and decorative pieces after you join a server, which brings back the dust that NoBuildDust or NoCultivatorDust removed. This mod removes the dust each time PlantEverything rebuilds those pieces, while still keeping the sound that plays when you place them.

### Quick Stack - Store - Sort - Trash - Restock

- **Nearby chest contents.** If ownership of a nearby chest has recently changed, your game can still be using an old copy of what's in that chest when you quick stack or restock. Whenever you quick stack or restock, this mod first reloads each chest within Quick Stack's configured range.

### QuickTeleport

- **Portals that face a slope.** If there's no floor in front of a portal, Valheim waits 15 seconds and then puts you on top of the ground. QuickTeleport keeps resetting that timer, so you never leave the loading screen. This mod fixes this so that you get out after 15 seconds.

### ReforgedPotential

- **Forge of Potential upgrades.** When you upgrade an item at the Forge of Potential, ReforgedPotential removes the item and runs the upgrade even if another mod has cancelled the craft or is still collecting ingredients from a chest. This mod changes the timing of when ReforgedPotential takes the item so that it waits until the craft actually goes through instead of running while it's cancelled or waiting. The rules and chances are the same as before this patch is applied.
- **Free upgrades.** ReforgedPotential doesn't check if you still have the ingredients when an upgrade finishes. If you drop your idol while the upgrade is running, you get the upgrade for free. This mod cancels the upgrade if something is missing.

### RuneMagic

- **Water-walking ice.** Using the water-walking rune can cause nearby boats, carts, creatures, tames, and loose items to disappear. Whenever the rune places ice under your feet, it starts the ice at a size of zero. This breaks the ice's collider and can affect the physics of anything nearby. Instead of starting at zero, this mod modifies the starting size of the ice to be 0.1% of its full size so the collider stays valid and doesn't break the physics around it. It still grows and decays as it normally would. Be aware this mod won't help you if you've already lost something to this bug.
- **Portals next to ice.** If you and another player freeze the same spot at the same time, RuneMagic tries to remove one of the two pieces. It can't remove a piece that belongs to someone else, so it tries again and again, and a portal next to it never finishes loading. This mod removes the same piece for everyone.
- **Rune sprite materials.** When an Ocean Currents or Decumberance rune sprite fades away, RuneMagic leaves its material in memory. If you're sailing with Ocean Currents, that adds up to about a thousand materials every second. If you also have Valheim Visuals installed, the game stalls while it checks all of those materials, and the longer you play the longer those stalls get. This mod frees the material when its sprite fades away.
- **Rune lookups.** Whenever RuneMagic checks which rune a piece is, it reads the name of that piece again for every rune it checks. This mod changes this so that RuneMagic only has to read the name once.

If you're using the Foundation Rune over an area you've dug out with a HearthBelow pickaxe, the fix for that is listed under HearthBelow.

### SeaAnimals

- **Creature drop rate ranges.** Fixes a bug where if you set the drop rate of an item from a creature to be a range (e.g. 1-3), it would read the maximum drop amount from the first number in the range, causing it to always drop the minimum amount. CrossModCompat makes SeaAnimals actually read the second number.

### StarLevelSystem

- **Extra creatures in your base.** StarLevelSystem can add a second creature next to one that just appeared. Valheim never lets wild creatures appear inside a base, but StarLevelSystem doesn't check that for the second one. This mod keeps it out of your base, unless the first one appeared in there too. Tamed animals can still get a second one at home.

### StarLevelSystem + ValheimCommunityPatch

- **Love Potion.** The trolls that a Love Potion attracts are supposed to have at least one star. ValheimCommunityPatch takes care of that, but StarLevelSystem picks its own level for each troll afterwards. This mod makes sure those trolls get at least one star.

### SteadyFrame + ValheimPerformanceOptimizations

- **Structure support hold.** SteadyFrame holds structural support while nearby pieces load. When ValheimPerformanceOptimizations manages object loading, SteadyFrame can end the hold while pieces are still loading. CrossModCompat makes SteadyFrame wait for those pieces too.

### TeleportBoats

- **Landing on the water.** TeleportBoats gets the height of the waves wrong, and it's off by more the longer you've been playing. Your boat can fall from the sky, end up on the beach, or not come along at all. This mod makes TeleportBoats use the actual height of the water.

### TeleportEverything

- **Configuration panel input.** TeleportEverything blocks gameplay input while its configuration panel is open, but some gameplay hotkeys, such as OdinShip's ship keys, still fire. CrossModCompat blocks them too.

### UsefulPaths

- **Path effects.** All characters share one update timer, so nearby creatures or players can stop a path effect from attaching to or clearing from a player or an enabled tame. CrossModCompat gives each character its own timer.

### Valheim Visuals + ValheimPerformanceOptimizations

- **Normal maps.** Valheim Visuals' normal-map boost misses the material copies that ValheimPerformanceOptimizations renders with. CrossModCompat gives each copy the right normal-map baseline, so the boost and its removal reach the copy too.

### ValheimCommunityPatch

- **Creatures in a base that isn't loaded.** ValheimCommunityPatch keeps creatures from appearing in your base before it has loaded, but it doesn't count the extra range from workbench upgrades or from AzuWorkbenchTweaks. You can come home to wolves inside your walls. This mod adds that range.
- **Steps in the ground.** Digging along the line where two zones meet can leave a step in the ground when ValheimCommunityPatch's `Fix Terrain Height Seams` is turned on. It can also throw an error while an area loads, which leaves the ground there unfinished. This mod fixes both.

### ValheimPerformanceOptimizations

- **Grass after terrain edits.** Editing terrain while ValheimPerformanceOptimizations has `Threaded terrain collision baking enabled` turned on causes the grass to float or sink, because it rebuilds against the old ground height even if a nearby terrain collider has not finished updating. This mod fixes this so that the grass waits until every collider in range has finished updating before it rebuilds.
- **Sinking into the ground.** With the same setting on, ground that changes twice in one frame can keep its old collision. You then sink into the ground or stand above it until someone changes it again. This mod fixes this so that the last change is the one that counts.
- **Placing pieces.** While you're holding a build tool, the piece you're about to place gets switched off and on again every frame. Anything that needs the piece to stay on never gets to run. With AdvancedTerrainModifiers, for example, your mouse wheel does nothing when you hold a precision tool, and you can't see how high the ground will go. This mod fixes this so that the piece stays on.

### ValheimPerformanceOptimizations + ValPerfMonitor

- **Joining a world again.** If `Record on launch` is turned on, ValPerfMonitor starts measuring your mods a few seconds after you spawn. Measuring ValheimPerformanceOptimizations breaks the way the game saves text on anything new, like a sign, a portal, or your own character. If you leave a world and join again without restarting Valheim, your character keeps respawning over and over. This mod fixes this so that ValPerfMonitor skips the few parts it can't measure safely. Everything else is still measured.

### ValheimPerformanceOptimizations + Zen.ModLib

- **Animation state after attacks.** Zen.ModLib's attack animation fix delays some animation changes, but ValheimPerformanceOptimizations treats those delayed changes as repeats and drops them before they reach the animator. This mod fixes this so that Zen.ModLib's fix runs first, allowing the delayed changes to reach the animator.

### ValheimTune

- **Patches on clients.** ValheimTune is a dedicated server mod, but its patches also run on any client that has it installed. This mod turns off ValheimTune's component and patches on Windows clients after ValheimTune's configuration loads, while still keeping ValheimTune's patches on a dedicated server. If a player is hosting from the game client, this mod will turn ValheimTune off for that player as well.

## Settings

The settings for this mod are in `BepInEx/config/CrossModCompat.cfg`.

| Section | Setting | Default | What it does |
| ------- | ------- | ------- | ------------ |
| `[Crafting]` | `Forge of Potential speed` | `true` | If this is on, the Forge of Potential uses AAA Crafting's `Crafting Speed` as long as AAA Crafting's `Override Crafting Speed` is on. Otherwise, the forge keeps its own upgrade time, which ReforgedPotential sets if you use it. |

ConditionalConfigSync gives the server control of this setting by default, but a server's ConditionalConfigSync policy can let each client choose. A change made in a configuration manager or received from the server will apply immediately.

## Report a problem

To report a bug in CrossModCompat, open an issue at <https://github.com/Txlents/CrossModCompat/issues>.
