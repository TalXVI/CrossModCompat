# CrossModCompat

CrossModCompat fixes bugs in Valheim and the mods listed below, along with conflicts that happen when those mods are used together. It sticks to bug and compatibility fixes that keep intended gameplay and your existing mod settings working, and there's usually nothing you need to configure.

Fixes only turn on for the mods you have installed, and each fix checks the game or mod files it depends on against the supported versions listed below. If one of those files changes in an update, the related fixes turn themselves off until CrossModCompat updates to support the new version. On a server, the server and all clients have to run the same version of CrossModCompat or clients won't be able to join.

## What mods are supported

CrossModCompat supports Valheim 1.0.32 and the mod versions below, on Windows clients and Windows or Linux dedicated servers.

The "Runs on" column only shows where each fix runs. It does not show where CrossModCompat needs to be installed.

| Mod | Version | Runs on |
| --- | --- | --- |
| AAA Crafting | 2.1.12 (Hexium) | Client |
| AdvancedTerrainModifiers | 1.6.2 | Client, server |
| AirAnimals | 0.3.2 | Client, server |
| AzuCraftyBoxes | 1.8.28 (Hexium) | Client, server |
| AzuExtendedPlayerInventory | 2.6.6 (Hexium) | Client |
| AzuWorkbenchTweaks | 1.0.8 (Hexium) | Client, server |
| Backpacks | 1.3.10 (Hexium) | Client |
| BetterMap | 1.1.1 | Client, server |
| CartographySkill | 3.2.0 | Client |
| FarLands | 1.7.6 | Client |
| HearthBelow | 0.7.1 (Hexium) | Client, server |
| Heightmap Unlimited JvL | 2.0.2 | Client, server |
| ImpactfulSkills | 0.29.0 | Client, server |
| MagicRevamp | 1.5.1 | Client |
| MultiUserChest | 0.6.2 | Client, server |
| My Little UI | 1.2.35 | Client |
| Network | 1.1.1 | Server |
| NoBuildDust | 1.0.7 (Hexium) | Client |
| NoCultivatorDust | 1.0.7 (Hexium) | Client |
| NoSmokeStayLit | 2.4.4 | Client, server |
| OdinArchitect | 1.9.6 | Client, server |
| OdinShip | 0.8.8 | Client, server |
| PlanBuild | 0.20.0 | Client |
| PlantEasily | 2.3.1 | Client |
| PlantEverything | 1.21.4 | Client |
| Quick Stack - Store - Sort - Trash - Restock | 1.4.16 | Client, server |
| QuickTeleport | 2.0.9 | Client |
| ReforgedPotential | 2.0.13 | Client |
| RuneMagic | 1.5.1 | Client, server |
| SeaAnimals | 0.3.9 | Client, server |
| StarLevelSystem | 1.38.0 | Client, server |
| SteadyFrame | 1.3.10 | Client |
| TeleportBoats | 0.1.9 | Client |
| TeleportEverything | 3.0.20 | Client |
| UsefulPaths | 1.1.1 | Client, server |
| Valheim Visuals | 1.5.1 | Client |
| ValheimCommunityPatch | 0.52.2 | Client, server |
| ValheimPerformanceOptimizations | 2.5.3 | Client, server |
| ValheimTune | 0.7.10 | Client |
| ValPerfMonitor | 1.0.4, 1.6.1 | Client, server |
| Zen.ModLib | 1.15.3 | Client, server |

- **Hexium versions.** Versions marked "(Hexium)" are the builds from Hexium that CrossModCompat supports.
- **Exact files only.** Each fix checks the published DLL itself rather than only its version number. A different build of the same version can still have a different DLL, and if it does, the related fixes stay off.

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
| `inactive` | The fix doesn't apply to your setup (for example, the mod isn't installed, a client-only fix is on a dedicated server, a server-only fix is on a client, or another mod or setting makes it unnecessary). This isn't an error. |
| `NOT APPLIED` | The fix is turned off, the reason why will be in the same line. |
| `NO LONGER APPLIED` | The fix turned itself off after startup because another mod changed something it depends on, or because a fix it depends on stopped running. |

## Fixes

Fixes for Vanilla Valheim are listed first, followed by each mod in alphabetical order. Click on a mod to see its fixes. Cross-mod fixes show up under each mod involved (grouped by the other mod), so you don't have to jump around the page. Four background performance tweaks sit in the **Performance** dropdown at the bottom. If you make mods yourself, each entry ends with a link to a page that covers what's being patched and why.

<details>
<summary><b>Vanilla Valheim</b>: shared chests and boats, portals, ground edits in multiplayer and the tab click sound</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Clicking the Craft or Upgrade tab in a crafting menu causes the click sound to play twice. | The sound only plays once, while still keeping the vanilla button's sound cooldown and controller vibration. If ValheimCommunityPatch is also installed, CrossModCompat handles these two tabs instead of ValheimCommunityPatch so that both are kept. |
| Some mods let you bring tamed animals, boats or carts through a portal with you. If an older update for them is still on its way, Valheim gives them back to their previous owner and they get left behind. The server can also give them to another player while you're still on the loading screen. | Stale updates and automatic reassignments don't pull them away while you travel, so they come through with you unless another player takes or uses them first. |
| Valheim only checks a chest for new items once a second, and stops checking while you have it open. If you open a chest right after another player changes something in it, you can still see what used to be in it, and moving an item saves that old copy over theirs. | The chest updates as soon as your game receives a change, whether you already have it open or not. This also covers mods that take items out of closed chests, such as building with materials from nearby chests. |
| Whenever a chest or boat hold changes, your game sends a full copy of its contents to the server. If two players change the same chest or boat around the same time before each other's updates arrive, the older copy can overwrite the newer one and delete or duplicate items. | The server tracks changes to chests and boat holds and rejects out-of-date copies from other players, preventing older updates from overwriting newer ones. |
| If another player or the server takes ownership of a chest or a boat while you have it open, its window closes but your inventory stays open. If you Ctrl-click an item at that point, the item leaves your inventory without ever being saved in the chest, so it disappears. | Invalid moves after you lose access are blocked so the item stays in your inventory (valid transfers through MultiUserChest still work when another player or the server owns the chest). |
| Valheim has one player's game save every change that's made to the ground around that player. If that player walks out of the area, logs out or goes through a portal, your changes can still be sent to them for a moment, so nothing happens when you use your pickaxe, Hoe or Cultivator. | Your changes are routed to a peer that still has the area in range, or to the server itself when it has the area loaded. |

[What's patched in Valheim](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/Valheim.md)

</details>

<details>
<summary><b>AAA Crafting</b>: Forge of Potential upgrade speed, a slow crafting menu and ingredient quality with ImpactfulSkills</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| AAA Crafting lets you change how long crafting takes, but the Forge of Potential still uses its own upgrade time even if you have `Override Crafting Speed` turned on. | The forge uses AAA Crafting's `Crafting Speed` for upgrades too, and any crafting skill speed bonus still applies. Turn off `Forge of Potential speed` under Settings to keep the forge's usual time. |
| Every time the Upgrade tab refreshes, AAA Crafting hides the recipes that are no longer on the page. They're still in the menu though, and if you've been playing for a while you can end up with thousands of them slowing it down. | The old entries are removed when the list refreshes, while still keeping the recipe you had selected. Changing pages, filtering recipes and using your favorites all work the same as before. |

**With ImpactfulSkills**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ImpactfulSkills only checks your own inventory when it determines ingredient quality for a craft, while AzuCraftyBoxes can pull different-quality ingredients from nearby chests. Both the crafting menu preview and the finished item can get the wrong bonus, and crafting can spend higher-quality ingredients than it should. | ImpactfulSkills checks the chests you can craft from as well, so the bonus shown in the menu and the one applied to the item both match the actual ingredients used. If another player changes those ingredients while your game is waiting for the chest so the quality would change or there aren't enough left, the craft is cancelled before taking anything, and if a craft fails before it finishes taking ingredients, anything already reserved is put back. With AAA Crafting installed, the preview stays on a single craft even if you hold Valheim's multi-craft key, matching AAA Crafting's one-at-a-time queue. |

[What's patched in AAA Crafting](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/AAA-Crafting.md)

</details>

<details>
<summary><b>AdvancedTerrainModifiers</b>: working on the ground together, precision tools with HearthBelow or Heightmap Unlimited JvL and overlays with ValheimPerformanceOptimizations</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Valheim has the owner of an area save everyone's changes to the ground so that nothing gets lost. AdvancedTerrainModifiers makes you the owner each time you edit the ground instead, even with vanilla tools. If you and another player are working next to each other, you both save your own copy of the ground, and one of you loses your work. | The area stays with its owner, while still using the radius, sharpness and height you set for your tool. |

**With HearthBelow**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If you use precision raising or smoothing inside a hole you've dug with HearthBelow, HearthBelow takes over and changes your brush from a 2-meter square (1 m radius) to a 1-meter circle (0.5 m radius). If you're raising the ground it will raise it by at least 0.1 m even if you set it to less than that. Setting it to 0 will actually flatten the ground. | You keep the 2-meter square brush from AdvancedTerrainModifiers and can raise the ground by the amount you set, including leaving the ground where it is if you have it set to 0. |
| Using precision raising or smoothing from AdvancedTerrainModifiers on the surface over a HearthBelow hole leaves the hole open, because HearthBelow reapplies the original saved hole over the updated ground. | Precision raising and smoothing also fill in the hole underneath and save the fill, so it fills in and stays filled. |

**With Heightmap Unlimited JvL**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Even with Heightmap Unlimited JvL raising the height limits (200 m by default), the precision raise tool in AdvancedTerrainModifiers still stops at the vanilla 8 m limit. | The tool uses the height limits from Heightmap Unlimited JvL too, though if HearthBelow takes over the edit it can only raise as far as HearthBelow allows. If AdvancedHeightMap is installed, it already handles these limits so the fix stays off. |

**With ValheimPerformanceOptimizations**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| While you're holding a build tool, ValheimPerformanceOptimizations turns the piece you're about to place off and back on again every frame, so anything that relies on the piece staying on never gets to run. With AdvancedTerrainModifiers, for example, precision tool overlays don't show up, and with the precision raise tool your mouse wheel does nothing and you can't see how high the ground will go. | The piece stays on. |

[What's patched in AdvancedTerrainModifiers](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/AdvancedTerrainModifiers.md)

</details>

<details>
<summary><b>AirAnimals</b>: creature drop ranges</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| AirAnimals uses the minimum number of items you've set for a custom creature drop as the maximum as well. If you set a drop range like 1-3, it only ever reads 1. | Both numbers are read, so the creature uses the full drop range you set. |

[What's patched in AirAnimals](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/AirAnimals.md)

</details>

<details>
<summary><b>AzuCraftyBoxes</b>: crafting from shared chests, ingredient quality with ImpactfulSkills and materials with PlanBuild</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Whenever you craft something using ingredients from a chest that another player or the server owns, AzuCraftyBoxes removes the ingredients and saves your copy of that chest. If another player had just put an item in that chest, saving your older copy can cause that item to disappear. | Your game asks for ownership of the chest first, and AzuCraftyBoxes will only take the ingredients once your game owns the chest and has the latest copy of its contents. If the request is denied or times out after 8 seconds, the craft is cancelled before any ingredients are used and a message explains why. |

- **Chests, carts and boat holds.** This fix applies to crafting and upgrading with ingredients from regular chests (including modded chests built on Valheim's container system), carts and boat holds, even when crafting several items at once. AzuCraftyBoxes still handles backpacks, drawers, building and manually loading fuel, ore, food or ammo into stations the same way it did before.

**With ImpactfulSkills**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ImpactfulSkills only checks your own inventory when it determines ingredient quality for a craft, while AzuCraftyBoxes can pull different-quality ingredients from nearby chests. Both the crafting menu preview and the finished item can get the wrong bonus, and crafting can spend higher-quality ingredients than it should. | ImpactfulSkills checks the chests you can craft from as well, so the bonus shown in the menu and the one applied to the item both match the actual ingredients used. If another player changes those ingredients while your game is waiting for the chest so the quality would change or there aren't enough left, the craft is cancelled before taking anything, and if a craft fails before it finishes taking ingredients, anything already reserved is put back. With AAA Crafting installed, the preview stays on a single craft even if you hold Valheim's multi-craft key, matching AAA Crafting's one-at-a-time queue. |

**With PlanBuild**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you add materials to a plan, PlanBuild can take them from the chests AzuCraftyBoxes finds nearby. PlanBuild doesn't save the chest afterwards though, so if another player or the server owns the chest, the materials show up in it again and you get them for free. | The chest is saved and the materials are used up. |

[What's patched in AzuCraftyBoxes](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/AzuCraftyBoxes.md)

</details>

<details>
<summary><b>AzuExtendedPlayerInventory</b>: character preview</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Whenever a nearby creature spawns or picks an attack, or when you swap your own gear, AzuExtendedPlayerInventory restarts the animation on your character preview. | The preview ignores equipment changes on other characters and creatures. Changing your own equipment still updates the preview without restarting its animation, including the stance for the weapon you are holding. |

[What's patched in AzuExtendedPlayerInventory](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/AzuExtendedPlayerInventory.md)

</details>

<details>
<summary><b>AzuWorkbenchTweaks</b>: creatures in an unloaded base with ValheimCommunityPatch</summary>

**With ValheimCommunityPatch**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ValheimCommunityPatch keeps creatures from appearing in your base before it has loaded, but it doesn't count the extra range from upgrades on workbenches and other base-protecting crafting stations, or the range from AzuWorkbenchTweaks. This means you can come home to wolves inside your walls. | ValheimCommunityPatch counts that range as well. |

[What's patched in ValheimCommunityPatch](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ValheimCommunityPatch.md)

</details>

<details>
<summary><b>BetterMap</b>: pins, portals, vehicles, logging back in and revealing the map with CartographySkill</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| BetterMap keeps some of your map data after you log out, which can cause errors if you open a world again without closing Valheim first. Recent changes to BetterMap's automatic pin discovery record can also be missed when your character saves. | BetterMap saves that discovery record before Valheim saves your character, then clears out its session data when you log out. If you cancel and keep playing, BetterMap keeps its data too. |
| BetterMap saves the number of the slot a pin's category is in. The categories can end up in different slots the next time you play, so a pin you saved for foraging can show up on your map as a dungeon. | The category itself is saved, so the pin shows up correctly when you load the world again or share it at a cartography table. For older pins saved before this, the name on the pin is checked against BetterMap's record of what you discovered there, and the category only changes if there's a single match. |
| When you change the name of a portal, BetterMap looks for the nearest matching pin, removes it and puts a new one on your map. If another player changes the name, you can still see the old name on your map. | BetterMap renames its automatic pin for that portal whenever either of you changes it once you're within auto-pin range (or the next time you visit it). Since it's still the same pin, it keeps its author, owner and check mark. |
| If you copied an automatic BetterMap portal pin from a cartography table instead of discovering the portal yourself, destroying that portal leaves the pin on your map. If you also placed your own portal pin in the same spot, BetterMap can remove yours instead of its automatic one. | Destroying the portal removes BetterMap's automatic pin even when it came from a cartography table, while leaving any pin you placed yourself alone. |
| If you get an automatic BetterMap pin (such as a portal, ore or dungeon pin) from a cartography table and then visit that spot yourself, BetterMap adds another one on top of it. | BetterMap sees that you already have a pin for it and skips adding another one. If you read the table again later and lose the shared pin, BetterMap will add one of your own the next time you visit the spot. If you removed the automatic pin yourself, BetterMap won't put it back. |
| BetterMap tracks nearby vehicles within its vehicle radius, along with distant boats or carts you built or have steered or pulled, rotating their icons to show which way they face. When a distant vehicle moves, or a nearby vehicle turns in place without moving, the map doesn't redraw so its pin keeps showing the old position or direction. | Nearby vehicles update on the map as they move or turn, and distant vehicle pins redraw whenever BetterMap receives their updated position or heading. |

**With CartographySkill**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If you have BetterMap installed with CartographySkill, increasing your skill won't reveal any more of the map around you. BetterMap has its own setting for how much of the map you reveal, and it overrides the distance CartographySkill gives you. | How much you reveal depends on your CartographySkill level and settings again. |

[What's patched in BetterMap](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/BetterMap.md)

</details>

<details>
<summary><b>CartographySkill</b>: revealing the map with BetterMap</summary>

**With BetterMap**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If you have BetterMap installed with CartographySkill, increasing your skill won't reveal any more of the map around you. BetterMap has its own setting for how much of the map you reveal, and it overrides the distance CartographySkill gives you. | How much you reveal depends on your CartographySkill level and settings again. |

[What's patched in BetterMap](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/BetterMap.md)

</details>

<details>
<summary><b>FarLands</b>: distant terrain, buildings and scenery, height limits and grass over HearthBelow holes</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| FarLands removes the distant terrain it no longer needs, but Valheim still tries to update that terrain when you enter or leave a dungeon. This causes an error, and the rest of the distant terrain can stay hidden after you come back out. | Valheim no longer tries to update terrain that FarLands has removed, so the distant terrain shows up again. |

- **FarLands without Heightmap Unlimited JvL.** Without a mod that changes height limits, distant terrain uses Valheim's usual 8 m limits (which can change how older out-of-range terrain edits look in the distance). FarLands may rebuild its distant scenery cache the first time you open a world with CrossModCompat installed.

**With HearthBelow**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When GPU grass is enabled in FarLands or SteadyFrame, digging a hole with HearthBelow can leave the grass floating at the original ground height. | GPU grass uses the ground height from HearthBelow when it puts grass over the hole. GPU grass drawing and your grass distance setting still work. |

**With Heightmap Unlimited JvL**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| FarLands doesn't read the height limits from Heightmap Unlimited JvL when it builds distant terrain. Ground edits pushed past 8 m by smoothing still stop at 8 m in the distance, and edits outside your configured limits aren't clamped to them, so terrain and the trees on it can change height as you get closer. | FarLands uses your Heightmap Unlimited JvL limits when building distant terrain. If you change them, it rebuilds its cached scenery the next time you open the world. |

- **Changing the height limits for a world.** FarLands saves the distant terrain, buildings and forests for the next time you open that world. If you change how far you can raise or lower the ground, reopen the world so FarLands can rebuild them with the new limits.

**With ValheimPerformanceOptimizations**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ValheimPerformanceOptimizations draws groups of building pieces together. When FarLands hides a building to show its distant version, ValheimPerformanceOptimizations keeps drawing the pieces in that group. | The pieces stay hidden until you get close to the building again, even if ValheimPerformanceOptimizations adds them to a group after FarLands has already hidden them. |
| FarLands keeps loaded building pieces, trees and rocks from disappearing early before its distant scenery takes over. When ValheimPerformanceOptimizations draws them in batches, it keeps the old cull distance, so they still disappear early as you move away. | ValheimPerformanceOptimizations updates its cull distances when FarLands changes them, so batched pieces, trees and rocks stay visible until FarLands takes over. |
| ValheimPerformanceOptimizations draws building pieces, rocks, trees and plants using copies of their materials. FarLands checks the original materials to recognize distant rocks, trees, leviathans, sea ice and understorey and to build distant building materials, so those objects can be missed, misclassified or look wrong in the distance. | FarLands checks the original materials instead of ValheimPerformanceOptimizations' copies, so distant buildings, rocks, trees, leviathans, sea ice and understorey are recognized and drawn properly. |

[What's patched in FarLands](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/FarLands.md)

</details>

<details>
<summary><b>HearthBelow</b>: filling holes, grass, precision tools, runes and OdinShip cave roofs</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Using the Hoe on the surface to level, raise or smooth the ground over a HearthBelow hole leaves the hole open, because HearthBelow reapplies the original saved hole over the updated ground. | Surface Hoe edits also fill in the hole underneath and save the fill, so the hole fills in and stays filled. |
| After you edit the ground in an area where someone has dug with HearthBelow, HearthBelow takes a moment to rebuild it, but Valheim puts the grass back right away. This can leave the grass buried or floating. | The grass waits until HearthBelow has finished. |

**With AdvancedTerrainModifiers**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If you use precision raising or smoothing inside a hole you've dug with HearthBelow, HearthBelow takes over and changes your brush from a 2-meter square (1 m radius) to a 1-meter circle (0.5 m radius). If you're raising the ground it will raise it by at least 0.1 m even if you set it to less than that. Setting it to 0 will actually flatten the ground. | You keep the 2-meter square brush from AdvancedTerrainModifiers and can raise the ground by the amount you set, including leaving the ground where it is if you have it set to 0. |
| Using precision raising or smoothing from AdvancedTerrainModifiers on the surface over a HearthBelow hole leaves the hole open, because HearthBelow reapplies the original saved hole over the updated ground. | Precision raising and smoothing also fill in the hole underneath and save the fill, so it fills in and stays filled. |

**With FarLands or SteadyFrame**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When GPU grass is enabled in FarLands or SteadyFrame, digging a hole with HearthBelow can leave the grass floating at the original ground height. | GPU grass uses the ground height from HearthBelow when it puts grass over the hole. GPU grass drawing and your grass distance setting still work. |

**With OdinShip**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Placing the Decorative Ship Construction piece on ground that was already raised (for example, 5 meters) raises the ground again by the same amount, and placing it in a HearthBelow cave can lower the ground above you and remove the roof of the cave. Its wooden supports also have no collision, so you walk right through them and can't hit them with the hammer. | Placing the piece no longer changes the ground, and its supports are now solid so you can't walk through them or miss them with the hammer. Previously placed pieces will be corrected the next time the area loads. |

**With RuneMagic**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Using the Foundation Rune from RuneMagic over a HearthBelow hole leaves the hole open, because HearthBelow reapplies the original saved hole over the updated ground. | The Foundation Rune also fills in the hole underneath and saves the fill, so it fills in and stays filled. |

- **Dig limit.** Filling in a hole uses some of HearthBelow's dig limit for that zone (one record per filled column). If there isn't enough room left for a fill step, that step won't fill in.
- **Removing CrossModCompat.** HearthBelow keeps a copy of the original hole even after you fill it in. If a player or server loads the world without CrossModCompat installed, the original hole will appear again.

[What's patched in HearthBelow](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/HearthBelow.md)

</details>

<details>
<summary><b>Heightmap Unlimited JvL</b>: height limits in AdvancedTerrainModifiers and FarLands</summary>

**With AdvancedTerrainModifiers**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Even with Heightmap Unlimited JvL raising the height limits (200 m by default), the precision raise tool in AdvancedTerrainModifiers still stops at the vanilla 8 m limit. | The tool uses the height limits from Heightmap Unlimited JvL too, though if HearthBelow takes over the edit it can only raise as far as HearthBelow allows. If AdvancedHeightMap is installed, it already handles these limits so the fix stays off. |

**With FarLands**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| FarLands doesn't read the height limits from Heightmap Unlimited JvL when it builds distant terrain. Ground edits pushed past 8 m by smoothing still stop at 8 m in the distance, and edits outside your configured limits aren't clamped to them, so terrain and the trees on it can change height as you get closer. | FarLands uses your Heightmap Unlimited JvL limits when building distant terrain. If you change them, it rebuilds its cached scenery the next time you open the world. |

- **Changing the height limits for a world.** FarLands saves the distant terrain, buildings and forests for the next time you open that world. If you change how far you can raise or lower the ground, reopen the world so FarLands can rebuild them with the new limits.

What's patched in [AdvancedTerrainModifiers](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/AdvancedTerrainModifiers.md) and [FarLands](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/FarLands.md)

</details>

<details>
<summary><b>ImpactfulSkills</b>: Voyager on boats, and ingredient quality, planter growth, forge chances and hauling with other mods</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ImpactfulSkills can only see your own skills, so it treats everyone else on your boat as if they had no Voyager skill. It also uses the boat owner's skill for sailing speed, wind angle and paddling, even if another player is steering. | The player who is steering gives the boat its sailing speed, wind-angle and paddling bonuses, and everyone else on board adds the optional sailing bonus for skilled friends. |

**With AzuCraftyBoxes**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ImpactfulSkills only checks your own inventory when it determines ingredient quality for a craft, while AzuCraftyBoxes can pull different-quality ingredients from nearby chests. Both the crafting menu preview and the finished item can get the wrong bonus, and crafting can spend higher-quality ingredients than it should. | ImpactfulSkills checks the chests you can craft from as well, so the bonus shown in the menu and the one applied to the item both match the actual ingredients used. If another player changes those ingredients while your game is waiting for the chest so the quality would change or there aren't enough left, the craft is cancelled before taking anything, and if a craft fails before it finishes taking ingredients, anything already reserved is put back. With AAA Crafting installed, the preview stays on a single craft even if you hold Valheim's multi-craft key, matching AAA Crafting's one-at-a-time queue. |

**With OdinArchitect**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ImpactfulSkills can let plants grow in any biome and ignore heat and cold. With OdinArchitect installed, plants in its planters can keep those unrestricted limits for as long as they're loaded, even after ImpactfulSkills' farming bonus and OdinArchitect's planter exemptions are turned off (or the planter is removed). | Each plant restores its real growth limits after checking health, so it only ignores biome or weather when ImpactfulSkills or OdinArchitect's own planter settings currently allow it. |

**With ReforgedPotential**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Both mods show their own upgrade chances at the Forge of Potential, leaving you with two different sets of chances for the same upgrade (ReforgedPotential's config odds even when Forging overrides them, or ImpactfulSkills' Forging odds even when ReforgedPotential's `Use Custom Chances` overrides them). | You only see the chances the forge actually uses, without a downgrade chance when the item can't lose a level. You'll still see how many materials you get back if the item breaks, whether levels can drop and whether you get your idols back. |

**With UsefulPaths**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you pull a cart onto a path or other surface UsefulPaths changes (such as floors, mud or snow), UsefulPaths clamps the cart's weight back up to its empty base weight, wiping out any part of your Hauling skill's weight reduction that brought it below that. | UsefulPaths applies its surface modifier and base-weight floor first, and then ImpactfulSkills applies your Hauling skill reduction on top of that. |

[What's patched in ImpactfulSkills](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ImpactfulSkills.md)

</details>

<details>
<summary><b>MagicRevamp</b>: spellbook items, eitr, switching spells, spells in multiplayer, portals and My Little UI spell counts</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| While you're holding a spell staff with a spellbook equipped, taking half or more of a stack from your inventory or a chest can delete the rest of the stack, and taking scrolls directly out of your spellbook can subtract them twice. | MagicRevamp only falls back to your spellbook when checking or removing spell ammo in your own inventory, and it won't take a scroll a second time. |
| When you craft a scroll, MagicRevamp moves it to your spellbook by making a fresh copy, which strips its per-item data and can sometimes leave you with a second copy in your inventory. It can also cause an error if adding an item to your inventory fails while you have a spellbook equipped. | The scroll you crafted is moved to your spellbook with all of its item data intact, and any scrolls that don't fit stay in your inventory. |
| MagicRevamp uses the base eitr cost of your staff when you cast a spell, so switching to a cheaper or more expensive spell still uses the same base cost. | Your staff uses the base eitr cost of whichever spell you have selected (your skill reduction still applies). |
| When you cycle through your spells, MagicRevamp can pick a scroll you have on your hotbar. The next spell you see in the preview can also be different from the one you get when you switch. | Your hotbar scrolls are skipped, and the spells in the preview are in the same order you get them in when you switch. |
| MagicRevamp's key for the next spell is G by default, which is the same key Valheim uses to open its radial menu. Each time you switch spells, the radial menu opens too. | When both actions share the same key and you have a spell staff ready with spells, switching spells no longer opens the radial menu. Separate bindings still work normally. |
| If you leave a world and join again without restarting Valheim, the name of your selected spell can be missing until you switch to another one. | MagicRevamp shows it right away. |
| Every tree, rock and creature is owned by one player's game. If your game doesn't own the tree or rock you hit, woodcutting and mining spells hit it with your staff's own tool tier instead of the scroll's, so tougher ones take no damage at all and you don't gain any Wood Cutting or Pickaxes skill. On creatures your game doesn't own, these spells can also hurt them, which they aren't supposed to do. | Woodcutting and mining spells do the same thing no matter who owns the target. |
| If you leave a summon behind and come back to it, another player's game can own it by then. MagicRevamp won't let you send the summon away anymore, and lets the other player send it away instead. | New summons remember who summoned them, so you can still send yours away, and other players running CrossModCompat won't get the prompt to send it away either, even after another player's game takes ownership. |
| MagicRevamp sets the color of your crosshair even when Valheim is already changing it. | Valheim changes the color of your crosshair the same way it normally would, while still showing the spell overlay from MagicRevamp. |
| If you try to use a return-home portal while Valheim turns the teleport down (for example, you're already teleporting or still on portal cooldown), MagicRevamp still marks the portal to be removed as if you had gone through it. | When your game turns down the teleport, MagicRevamp leaves the portal alone. |

**With My Little UI**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you have a spell staff equipped, My Little UI looks in your inventory to see how many of the selected spell you have left. It misses the ones you're carrying in your spellbook. | If the spell you selected is in your spellbook, My Little UI gets the count from there. |

The spellbook fixes (taking scrolls, crafting scrolls, eitr cost, spell cycling and My Little UI spell counts) apply with Backpacks 1.3.10 (Hexium).

[What's patched in MagicRevamp](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/MagicRevamp.md)

</details>

<details>
<summary><b>MultiUserChest</b>: stale or lost chest items in multiplayer</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If another player or the server takes ownership of a chest you have open, your game can leave the chest marked as in use. While the chest is marked as in use, you can still see an item another player has already taken out. | The mark is cleared when MultiUserChest is about to update the open chest, so you can see what's in it now. |
| When you put an item into a certain slot of a chest that the server owns, the chest shows the item, but a dedicated server never saves it, so the item is gone the next time the chest loads. | The item is saved right away. |
| When you eat or drink straight out of a chest owned by another player or the server, if another player swaps something you can't consume into that slot, or you can no longer consume it by the time the chest owner replies, that item gets taken out of the chest and disappears. | If you can't consume the item that comes back, it goes into your inventory instead, or drops next to you if you don't have room. |

[What's patched in MultiUserChest](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/MultiUserChest.md)

</details>

<details>
<summary><b>My Little UI</b>: plant hover error and spell counts with MagicRevamp</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If a sapling or growing crop you're looking at finishes growing or gets destroyed while My Little UI's plant hover progress is enabled, My Little UI still tries to read its growth time and causes an error. | My Little UI skips the text once the plant is gone. |

**With MagicRevamp**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you have a spell staff equipped, My Little UI looks in your inventory to see how many of the selected spell you have left. It misses the ones you're carrying in your spellbook. | If the spell you selected is in your spellbook, My Little UI gets the count from there. |

The MagicRevamp spellbook count fix applies with Backpacks 1.3.10 (Hexium).

[What's patched in My Little UI](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/MyLittleUI.md)

</details>

<details>
<summary><b>Network</b>: double world updates with Zen.ModLib</summary>

**With Zen.ModLib**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Network's `Adaptive ZDO Scheduler` and Zen.ModLib's `Network - Dedicated Server - SendToPeers Sync` setting both change how a dedicated server sends world updates to players, and they're on by default. Under normal pacing only Network sends updates, but when the server's send timer passes 50 ms (such as during a lag spike), Zen.ModLib makes the server look for updates a second time, adding extra work at the worst moment. | Zen.ModLib's version doesn't run while Network's scheduler is active. If you turn off `Adaptive ZDO Scheduler` or `Enable Networking Improvements` in Network's config, Zen.ModLib's version runs again as long as its own setting is still on. |

[What's patched in Zen.ModLib](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/Zen.ModLib.md)

</details>

<details>
<summary><b>NoBuildDust</b>: placement dust from PlantEverything pieces</summary>

**With PlantEverything**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| PlantEverything rebuilds its bushes, pickables and decorative pieces after you join a server, which brings back the dust that NoBuildDust or NoCultivatorDust removed. | The dust is removed each time PlantEverything rebuilds those pieces, while still keeping the sound that plays when you place them. |

[What's patched in PlantEverything](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/PlantEverything.md)

</details>

<details>
<summary><b>NoCultivatorDust</b>: placement dust from PlantEverything pieces</summary>

**With PlantEverything**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| PlantEverything rebuilds its bushes, pickables and decorative pieces after you join a server, which brings back the dust that NoBuildDust or NoCultivatorDust removed. | The dust is removed each time PlantEverything rebuilds those pieces, while still keeping the sound that plays when you place them. |

[What's patched in PlantEverything](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/PlantEverything.md)

</details>

<details>
<summary><b>NoSmokeStayLit</b>: fireplace modes in multiplayer and errors when leaving</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If you try to change the mode on a fireplace that another player or the server owns, NoSmokeStayLit says you're not the owner and won't change it. | Your game takes ownership of the fireplace first, the same way NoSmokeStayLit already does when you toggle a smelter. |
| Loaded fires and torches cause errors while you leave a world, or while the server shuts down, because NoSmokeStayLit still checks the time of day and weather after the game has removed them. | NoSmokeStayLit skips those checks once the world is shutting down. |

[What's patched in NoSmokeStayLit](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/NoSmokeStayLit.md)

</details>

<details>
<summary><b>OdinArchitect</b>: elevator error and planter growth with ImpactfulSkills</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If the thing you're looking at disappears while you're near an elevator, such as an item you just picked up, the elevator causes an error. | The elevator ignores the vanished object until the game clears what you were looking at, without causing an error. |

**With ImpactfulSkills**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ImpactfulSkills can let plants grow in any biome and ignore heat and cold. With OdinArchitect installed, plants in its planters can keep those unrestricted limits for as long as they're loaded, even after ImpactfulSkills' farming bonus and OdinArchitect's planter exemptions are turned off (or the planter is removed). | Each plant restores its real growth limits after checking health, so it only ignores biome or weather when ImpactfulSkills or OdinArchitect's own planter settings currently allow it. |

[What's patched in OdinArchitect](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/OdinArchitect.md)

</details>

<details>
<summary><b>OdinShip</b>: canoes, nameplates, ship looks, ballista ammo, hotkeys, the FishPress and ship construction</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you row a canoe at half or full speed, OdinShip does not check who owns it, so any other player or server that has the canoe loaded will also try to move their copy of it. | Only the player or server that owns the canoe applies the rowing force. |
| If a ship has a nameplate and is renamed, only the player who owns the ship sees the nameplate update. Other players who already have the ship loaded keep seeing the old name. | Whenever a ship is renamed, everyone near the ship sees the new name. |
| When a player changes a ship's figurehead or sail, other players can still see the old one. This happens when their game is told about the change before it has received the new look. | The ship updates once the new look has arrived. |
| Destroying a War Ship loses the ammo loaded in its built-in ballista, unlike a normal ballista which drops its ammo when destroyed. | Destroying a War Ship returns the ammo loaded in its ballista too. |
| It's possible to trigger ship customization and ballista mode while typing in a text box by pressing the G, H, K or T keys. T also opens the emote menu while you're looking at a ship's ballista. | OdinShip ignores these keys when you're typing, or when you have the map, radial menu or text viewer open. G is also Valheim's key for the radial menu, and it still works as a ship key. T no longer opens the emote menu while you're aiming at a supported ship's ballista. |
| If another player or the server took ownership of a FishPress while you were adding a fish to it manually, OdinShip would remove a fish from your inventory, even though the fish wasn't added to the press. | Before taking the fish, your game checks that the FishPress's current owner can handle the request, and returns the fish once you have room if it gets rejected. Unconfirmed deliveries aren't refunded automatically, and any pending refund is lost if you log out or restart. |
| Placing the Decorative Ship Construction piece on ground that was already raised (for example, 5 meters) raises the ground again by the same amount, and placing it in a HearthBelow cave can lower the ground above you and remove the roof of the cave. Its wooden supports also have no collision, so you walk right through them and can't hit them with the hammer. | Placing the piece no longer changes the ground, and its supports are now solid so you can't walk through them or miss them with the hammer. Previously placed pieces will be corrected the next time the area loads. |

[What's patched in OdinShip](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/OdinShip.md)

</details>

<details>
<summary><b>PlanBuild</b>: free materials from chests with AzuCraftyBoxes</summary>

**With AzuCraftyBoxes**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you add materials to a plan, PlanBuild can take them from the chests AzuCraftyBoxes finds nearby. PlanBuild doesn't save the chest afterwards though, so if another player or the server owns the chest, the materials show up in it again and you get them for free. | The chest is saved and the materials are used up. |

[What's patched in PlanBuild](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/PlanBuild.md)

</details>

<details>
<summary><b>PlantEasily</b>: planting grid cost and planting for free</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If the item you're planting uses more than one ingredient, the plant grid only multiplies the first ingredient by the number of plants and checks the rest as if you were only planting one. | The grid multiplies all of the ingredients across the grid and highlights the places where you can't afford to plant. |
| If something in your inventory changes while you hold the cultivator still, such as picking up a branch, PlantEasily resets the grid without re-checking it and treats every spot as plantable until you move or rotate. If you plant right then, you plant the whole grid anyway, even if you only had enough seeds for 1 or 2 plants, and even where nothing can grow. | The grid holds off on planting unchecked spots and checks every place again whenever it rebuilds, including after your inventory changes. |

[What's patched in PlantEasily](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/PlantEasily.md)

</details>

<details>
<summary><b>PlantEverything</b>: placement dust with NoBuildDust or NoCultivatorDust</summary>

**With NoBuildDust or NoCultivatorDust**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| PlantEverything rebuilds its bushes, pickables and decorative pieces after you join a server, which brings back the dust that NoBuildDust or NoCultivatorDust removed. | The dust is removed each time PlantEverything rebuilds those pieces, while still keeping the sound that plays when you place them. |

[What's patched in PlantEverything](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/PlantEverything.md)

</details>

<details>
<summary><b>Quick Stack - Store - Sort - Trash - Restock</b>: stale chest contents</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If another player recently changed a nearby chest, or its ownership recently changed, your game can still be using an old copy of what's in it when you quick stack or restock, so items can get skipped or moved against outdated chest contents. | CrossModCompat checks each nearby chest within Quick Stack's quick-stack or restock range for updated contents first whenever you quick stack or restock. |

[What's patched in Quick Stack - Store - Sort - Trash - Restock](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/QuickStack-Store-Sort-Trash-Restock.md)

</details>

<details>
<summary><b>QuickTeleport</b>: endless loading screen</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If there's no floor in front of a portal, Valheim waits 15 seconds and then puts you on top of the ground. QuickTeleport keeps resetting that timer, so you never leave the loading screen. | The timer runs out after 15 seconds like it normally would, and you come out on top of the ground once the area has loaded. |

[What's patched in QuickTeleport](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/QuickTeleport.md)

</details>

<details>
<summary><b>ReforgedPotential</b>: cancelled upgrades, free upgrades and chances with ImpactfulSkills</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you upgrade an item at the Forge of Potential, ReforgedPotential removes the item and runs the upgrade even if another mod has cancelled the craft or is still collecting ingredients from a chest. | ReforgedPotential waits until the craft actually goes through before it takes the item. The rules and chances are the same as before. |
| ReforgedPotential doesn't check if you still have the item and the ingredients when an upgrade finishes. If you drop your idol while the upgrade is running, you get the upgrade attempt for free. If you drop the item instead, you keep it and still get the result of the upgrade (such as an upgraded copy on success). | The upgrade is cancelled if the item or any of the ingredients are missing. |

**With ImpactfulSkills**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Both mods show their own upgrade chances at the Forge of Potential, leaving you with two different sets of chances for the same upgrade (ReforgedPotential's config odds even when Forging overrides them, or ImpactfulSkills' Forging odds even when ReforgedPotential's `Use Custom Chances` overrides them). | You only see the chances the forge actually uses, without a downgrade chance when the item can't lose a level. You'll still see how many materials you get back if the item breaks, whether levels can drop and whether you get your idols back. |

[What's patched in ReforgedPotential](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ReforgedPotential.md)

</details>

<details>
<summary><b>RuneMagic</b>: water-walking ice, portals, stalls and filling holes with HearthBelow</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Using the water-walking rune can cause nearby boats, carts, creatures, tames and loose items to disappear. Whenever the rune places ice under your feet, it starts the ice at a size of zero, which breaks the ice's collider and can affect the physics of anything nearby. | The ice starts at 0.1% of its full size instead, so the collider stays valid and doesn't break the physics around it. It still grows and decays as it normally would. Be aware this won't help you if you've already lost something to this bug. |
| If you and another player freeze the same spot at the same time, RuneMagic tries to remove one of the two pieces of ice. If another player owns that piece, RuneMagic only removes it locally so it keeps coming back, and a portal next to the ice never finishes loading. | Every player's game removes the same piece. |
| When an Ocean Currents or Decumberance rune sprite fades away, RuneMagic leaves its material in memory. If you're sailing with Ocean Currents, that adds up to about a thousand materials every second. If you also have Valheim Visuals installed with normal-map boosting or its particle settings on (both are on by default), the game can stall while scanning those materials, and the longer you play the longer those stalls can get. | The material is freed when its sprite fades away. |

**With HearthBelow**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Using the Foundation Rune from RuneMagic over a HearthBelow hole leaves the hole open, because HearthBelow reapplies the original saved hole over the updated ground. | The Foundation Rune also fills in the hole underneath and saves the fill, so it fills in and stays filled. |

[What's patched in RuneMagic](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/RuneMagic.md)

</details>

<details>
<summary><b>SeaAnimals</b>: creature drop ranges</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| If you set a custom drop amount for a creature to be a range (e.g. 1-3), SeaAnimals reads the maximum from the first number in the range, so it only ever reads the minimum. | SeaAnimals reads the second number too, so the creature uses the full drop range you set. |

[What's patched in SeaAnimals](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/SeaAnimals.md)

</details>

<details>
<summary><b>StarLevelSystem</b>: extra creatures in your base and the Love Potion with ValheimCommunityPatch</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| StarLevelSystem can add extra creatures next to one that has just appeared. Valheim normally keeps wild creatures out of your base, but StarLevelSystem doesn't check for a base when it adds those extra ones. | Extra creatures stay out of your base unless the first one is tamed or appeared inside your base too, so tamed animals can still get extra spawns at home when StarLevelSystem's tame multiplication is on. When ValheimCommunityPatch is installed, its unloaded-base protection counts too. |

**With ValheimCommunityPatch**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| The trolls that a Love Potion attracts are supposed to have at least one star. ValheimCommunityPatch handles that, but StarLevelSystem picks its own level for each troll afterwards. | Those trolls get at least one star. |

[What's patched in StarLevelSystem](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/StarLevelSystem.md)

</details>

<details>
<summary><b>SteadyFrame</b>: support while loading with ValheimPerformanceOptimizations and grass over HearthBelow holes</summary>

**With HearthBelow**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When GPU grass is enabled in FarLands or SteadyFrame, digging a hole with HearthBelow can leave the grass floating at the original ground height. | GPU grass uses the ground height from HearthBelow when it puts grass over the hole. GPU grass drawing and your grass distance setting still work. |

**With ValheimPerformanceOptimizations**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| SteadyFrame holds structural support while nearby pieces load. When ValheimPerformanceOptimizations manages object loading, SteadyFrame never starts the hold while pieces are still loading, leaving only Valheim's shorter built-in wait. | SteadyFrame waits for those pieces too. |

[What's patched in SteadyFrame](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/SteadyFrame.md)

</details>

<details>
<summary><b>TeleportBoats</b>: landing on the water after a portal</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| TeleportBoats gets the height of the waves wrong, and it's off by more the longer you've been playing. Your boat can fall from the sky, end up on the beach or not come along at all. | TeleportBoats uses the actual height of the water. |

[What's patched in TeleportBoats](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/TeleportBoats.md)

</details>

<details>
<summary><b>TeleportEverything</b>: hotkeys in the settings panel</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| TeleportEverything blocks movement and combat while its configuration panel is open, but hotkeys such as interact, the hotbar slots and the radial and emote menus still work, and so do hotkeys from mods like OdinShip. | Those hotkeys are blocked too. |

[What's patched in TeleportEverything](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/TeleportEverything.md)

</details>

<details>
<summary><b>UsefulPaths</b>: path effects and hauling with ImpactfulSkills</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| All characters share one update timer, so nearby creatures or players can stop a path effect from applying to or clearing from a player or an enabled tame. | Each character gets its own timer. |

**With ImpactfulSkills**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When you pull a cart onto a path or other surface UsefulPaths changes (such as floors, mud or snow), UsefulPaths clamps the cart's weight back up to its empty base weight, wiping out any part of your Hauling skill's weight reduction that brought it below that. | UsefulPaths applies its surface modifier and base-weight floor first, and then ImpactfulSkills applies your Hauling skill reduction on top of that. |

[What's patched in UsefulPaths](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/UsefulPaths.md)

</details>

<details>
<summary><b>Valheim Visuals</b>: normal maps with ValheimPerformanceOptimizations and sailing stalls with RuneMagic</summary>

**With RuneMagic**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| When an Ocean Currents or Decumberance rune sprite fades away, RuneMagic leaves its material in memory. If you're sailing with Ocean Currents, that adds up to about a thousand materials every second. If you also have Valheim Visuals installed with normal-map boosting or its particle settings on (both are on by default), the game can stall while scanning those materials, and the longer you play the longer those stalls can get. | The material is freed when its sprite fades away. |

**With ValheimPerformanceOptimizations**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Valheim Visuals' normal-map boost misses the material copies that ValheimPerformanceOptimizations renders with. | The affected material copies get the right normal-map baseline, so the boost and its removal reach them too. |

What's patched in [RuneMagic](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/RuneMagic.md) and [ValheimPerformanceOptimizations](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ValheimPerformanceOptimizations.md)

</details>

<details>
<summary><b>ValheimCommunityPatch</b>: creatures in an unloaded base, steps in the ground, the tab sound and StarLevelSystem</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ValheimCommunityPatch keeps creatures from appearing in your base before it has loaded, but it doesn't count the extra range from upgrades on workbenches and other base-protecting crafting stations, or the range from AzuWorkbenchTweaks. This means you can come home to wolves inside your walls. | ValheimCommunityPatch counts that range as well. |
| Digging along the line where two zones meet can leave a step in the ground when ValheimCommunityPatch's `Fix Terrain Height Seams` is turned on. The same setting can also cause an error while an area loads, which leaves the ground there unfinished. | There's no step, and the ground finishes loading. |
| ValheimCommunityPatch fixes the double click sound on the Craft and Upgrade tabs, but removes the controller vibration and sound cooldown reset from those two tabs. | CrossModCompat handles those two tabs instead, so the click sound still only plays once while keeping both controller vibration and the sound cooldown. |

**With StarLevelSystem**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| StarLevelSystem can add extra creatures next to one that has just appeared. Valheim normally keeps wild creatures out of your base, but StarLevelSystem doesn't check for a base when it adds those extra ones. | Extra creatures stay out of your base unless the first one is tamed or appeared inside your base too, so tamed animals can still get extra spawns at home when StarLevelSystem's tame multiplication is on. When ValheimCommunityPatch is installed, its unloaded-base protection counts too. |
| The trolls that a Love Potion attracts are supposed to have at least one star. ValheimCommunityPatch handles that, but StarLevelSystem picks its own level for each troll afterwards. | Those trolls get at least one star. |

[What's patched in ValheimCommunityPatch](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ValheimCommunityPatch.md)

</details>

<details>
<summary><b>ValheimPerformanceOptimizations</b>: grass and collision after ground edits, build previews, distant scenery, structural support, normal maps, animations and ValPerfMonitor</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Editing terrain while ValheimPerformanceOptimizations has `Threaded terrain collision baking enabled` turned on can make the grass float or sink, because the grass can rebuild against the old ground height while a nearby terrain collider is still updating. | The grass waits until every collider in range has finished updating before it rebuilds. |
| With `Threaded terrain collision baking enabled` turned on, if the ground changes again while ValheimPerformanceOptimizations is still updating its collision, the ground can keep its old collision. You'll then sink into the ground or stand above it until the ground is changed again. | The collision always uses the latest change. |
| While you're holding a build tool, ValheimPerformanceOptimizations turns the piece you're about to place off and back on again every frame, so anything that relies on the piece staying on never gets to run. With AdvancedTerrainModifiers, for example, precision tool overlays don't show up, and with the precision raise tool your mouse wheel does nothing and you can't see how high the ground will go. | The piece stays on. |

**With FarLands**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ValheimPerformanceOptimizations draws groups of building pieces together. When FarLands hides a building to show its distant version, ValheimPerformanceOptimizations keeps drawing the pieces in that group. | The pieces stay hidden until you get close to the building again, even if ValheimPerformanceOptimizations adds them to a group after FarLands has already hidden them. |
| FarLands keeps loaded building pieces, trees and rocks from disappearing early before its distant scenery takes over. When ValheimPerformanceOptimizations draws them in batches, it keeps the old cull distance, so they still disappear early as you move away. | ValheimPerformanceOptimizations updates its cull distances when FarLands changes them, so batched pieces, trees and rocks stay visible until FarLands takes over. |
| ValheimPerformanceOptimizations draws building pieces, rocks, trees and plants using copies of their materials. FarLands checks the original materials to recognize distant rocks, trees, leviathans, sea ice and understorey and to build distant building materials, so those objects can be missed, misclassified or look wrong in the distance. | FarLands checks the original materials instead of ValheimPerformanceOptimizations' copies, so distant buildings, rocks, trees, leviathans, sea ice and understorey are recognized and drawn properly. |

**With SteadyFrame**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| SteadyFrame holds structural support while nearby pieces load. When ValheimPerformanceOptimizations manages object loading, SteadyFrame never starts the hold while pieces are still loading, leaving only Valheim's shorter built-in wait. | SteadyFrame waits for those pieces too. |

**With Valheim Visuals**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Valheim Visuals' normal-map boost misses the material copies that ValheimPerformanceOptimizations renders with. | The affected material copies get the right normal-map baseline, so the boost and its removal reach them too. |

**With ValPerfMonitor**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Whenever ValPerfMonitor measures your mods (in any mode except Baseline, either a few seconds after you spawn if `Record on launch` is on or when you start a recording yourself), measuring ValheimPerformanceOptimizations breaks the way the game saves text on anything new, like a sign, a portal or your own character. If you leave a world and join again without restarting Valheim, your character keeps respawning over and over. | ValPerfMonitor skips the few parts of your mods it can't measure safely. Everything else ValPerfMonitor normally measures still works. |

**With Zen.ModLib**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Zen.ModLib's attack animation fix delays some animation changes, but ValheimPerformanceOptimizations treats those delayed changes as repeats and drops them before they reach the animator. | Zen.ModLib's fix runs first, allowing the delayed changes to reach the animator. |

[What's patched in ValheimPerformanceOptimizations](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ValheimPerformanceOptimizations.md)

</details>

<details>
<summary><b>ValheimTune</b>: turned off on clients</summary>

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| ValheimTune is a dedicated server mod, but it still loads on any client that has it installed, and some of its changes can apply there too. | ValheimTune is turned off on Windows clients after its configuration loads, while still keeping its changes on a dedicated server. If a player is hosting from the game client, ValheimTune is turned off for that player as well. |

[What's patched in ValheimTune](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ValheimTune.md)

</details>

<details>
<summary><b>ValPerfMonitor</b>: stuck respawning with ValheimPerformanceOptimizations</summary>

**With ValheimPerformanceOptimizations**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Whenever ValPerfMonitor measures your mods (in any mode except Baseline, either a few seconds after you spawn if `Record on launch` is on or when you start a recording yourself), measuring ValheimPerformanceOptimizations breaks the way the game saves text on anything new, like a sign, a portal or your own character. If you leave a world and join again without restarting Valheim, your character keeps respawning over and over. | ValPerfMonitor skips the few parts of your mods it can't measure safely. Everything else ValPerfMonitor normally measures still works. |

[What's patched in ValPerfMonitor](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/ValPerfMonitor.md)

</details>

<details>
<summary><b>Zen.ModLib</b>: attack animations with ValheimPerformanceOptimizations and world updates with Network</summary>

**With Network**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Network's `Adaptive ZDO Scheduler` and Zen.ModLib's `Network - Dedicated Server - SendToPeers Sync` setting both change how a dedicated server sends world updates to players, and they're on by default. Under normal pacing only Network sends updates, but when the server's send timer passes 50 ms (such as during a lag spike), Zen.ModLib makes the server look for updates a second time, adding extra work at the worst moment. | Zen.ModLib's version doesn't run while Network's scheduler is active. If you turn off `Adaptive ZDO Scheduler` or `Enable Networking Improvements` in Network's config, Zen.ModLib's version runs again as long as its own setting is still on. |

**With ValheimPerformanceOptimizations**

| Without CrossModCompat | With CrossModCompat |
| --- | --- |
| Zen.ModLib's attack animation fix delays some animation changes, but ValheimPerformanceOptimizations treats those delayed changes as repeats and drops them before they reach the animator. | Zen.ModLib's fix runs first, allowing the delayed changes to reach the animator. |

[What's patched in Zen.ModLib](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/Zen.ModLib.md)

</details>

<details>
<summary><b>Performance</b>: nothing you'll notice in-game, the game just does less work</summary>

- **Idle network sync.** Valheim repeatedly runs position and rotation sync checks on objects controlled by another player or the server, even after they have stopped moving. These checks are skipped for settled objects while nothing has changed, and resume whenever the object's state updates, ownership changes to or from your game, the object moves or its physics wakes back up.
- **UI text refresh.** Whenever visible UI text is refreshed, Valheim collects every label under the panel, including the hidden ones, before discarding all of the hidden ones. Now only the visible labels are collected, allowing the same labels to be refreshed with less work.
- **Ammo count on the hotbar.** Whenever the hotbar updates, My Little UI reformats and rewrites the ammo count text, even if the number hasn't changed. My Little UI now skips rewriting that text when the number is already the same. Bait still uses My Little UI's usual count.
- **Rune lookups.** Whenever RuneMagic checks whether a piece is one of its runes, it reads the name of that piece again for every rune it checks. RuneMagic now only has to read the name once.

What's patched in [Valheim](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/Valheim.md), [My Little UI](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/MyLittleUI.md) and [RuneMagic](https://github.com/Txlents/CrossModCompat/blob/main/docs/fixes/RuneMagic.md)

</details>

## Settings

The settings are in `BepInEx/config/CrossModCompat.cfg`.

| Section | Setting | Default | What it does |
| ------- | ------- | ------- | ------------ |
| `[Crafting]` | `Forge of Potential speed` | `true` | If this is on, the Forge of Potential uses AAA Crafting's `Crafting Speed` as long as AAA Crafting's `Override Crafting Speed` is on. Otherwise, the forge keeps its own upgrade time, which ReforgedPotential sets if you use it. |

ConditionalConfigSync gives the server control of this setting by default, but a server's ConditionalConfigSync policy can let each client choose. A change made in a configuration manager or received from the server will apply immediately.

## Coming from DeepNorthCompat

CrossModCompat is the successor to DeepNorthCompat under a new name. It has all of the same fixes, and your existing worlds and map pins carry over automatically, so filled pickaxe holes stay filled and pins keep their categories.

- **Remove DeepNorthCompat.** When you switch, take DeepNorthCompat out of your mod pack. If DeepNorthCompat is still installed, CrossModCompat skips all of its own fixes so they don't run twice.
- **Settings.** Settings are now read from `BepInEx/config/CrossModCompat.cfg`. If you changed anything in the old `DeepNorthCompat.cfg`, set it again in the new file.
- **Diagnostics.** If you used `/dnc_mark` or `/dnc_report` in an older version of DeepNorthCompat, those commands moved to a separate mod called DiagLayer as `/dl_mark` and `/dl_report`.

## Report a problem

To report a bug in CrossModCompat, open an issue at <https://github.com/Txlents/CrossModCompat/issues>.

