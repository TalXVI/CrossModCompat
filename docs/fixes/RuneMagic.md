# RuneMagic

Covers RuneMagic 1.5.1 with Valheim 1.0.32. The leaked sprite materials also affect Valheim Visuals 1.5.1 when its material or particle scans are enabled.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Water-walking ice starts at zero scale and breaks nearby physics

Fix group: `RuneMagic.Ice`. Runs on clients and the server.

**What you see.** Using the water-walking rune can make nearby boats, carts, creatures, tames, and loose items disappear.

**What RuneMagic does.** `ValheimMod.Monobehaviours.IceTimedDestruction.Awake` stores `maxScale = transform.localScale` and then sets `transform.localScale = new Vector3(0f, 0f, 0f)` with `currentScaleFactor = 0f`. Spawning a piece with a zero-scale collider gives PhysX a degenerate collider on its initial step, and that collider can corrupt nearby rigidbody physics.

**What CrossModCompat changes.** CrossModCompat postfixes `IceTimedDestruction.Awake` to set `transform.localScale = maxScale * 0.001f` (0.1% of full size). `IceTimedDestruction.Update` still grows and decays the ice normally.

**A fix in RuneMagic.** Initialize `transform.localScale` to a small non-zero scale (such as `maxScale * 0.001f`) in `IceTimedDestruction.Awake` instead of `Vector3.zero`.

## Duplicate water-walking ice keeps coming back and stalls nearby portals

Fix group: `RuneMagic.IceCopies`. Runs on clients and the server.

**What you see.** When two players freeze the same spot at the same time, one of the duplicate ice pieces keeps coming back on your screen, and a portal next to the ice never finishes loading.

**What RuneMagic does.** `IceTimedDestruction.ensureUniqueness` tracks one ice piece per grid key (`"{cellX} {cellZ} {icebergIndex}"`) in the static `cellMapping` dictionary. If a second piece spawns in the same cell, it hits `cellMapping.ContainsKey(text)` and calls `DestroyNow()` on itself, which runs `ZNetScene.instance.Destroy(gameObject)`. Each peer can receive the two ZDOs in a different order. `ZNetScene.Destroy` removes a networked object globally only when its owner calls it. On any other peer, `ZNetScene.Destroy` destroys only the local GameObject, so Valheim keeps respawning the remote ZDO and stalling nearby portal loads.

**What CrossModCompat changes.** CrossModCompat transpiles `IceTimedDestruction.ensureUniqueness` right before `DestroyNow()`. CrossModCompat compares the arriving piece and the existing `cellMapping` entry by `(ZDOID.UserID, ZDOID.ID)`, where the lower pair wins. That comparison avoids `ZDOID.CompareTo`, which depends on local peer order, so every peer picks the same piece to remove. If the arriving piece wins, CrossModCompat copies `currentScaleFactor` from the standing piece, updates `cellMapping`, and targets the standing piece for removal instead. Before `DestroyNow()` runs, CrossModCompat calls `m_nview.ClaimOwnership()` on the piece being removed so `ZNetScene.Destroy` deletes it for everyone.

**A fix in RuneMagic.** In `ensureUniqueness`, pick the duplicate to destroy deterministically by `(ZDOID.UserID, ZDOID.ID)`. Transfer `currentScaleFactor` if you replace the standing piece, and call `m_nview.ClaimOwnership()` before `DestroyNow()`.

## Fading rune sprites leak materials and stall Valheim Visuals

Fix group: `RuneMagic.SpriteMaterials`. Runs on clients and the server.

**What you see.** Ocean Currents and Decumberance rune sprites leak a material instance every time a sprite fades away, reaching around a thousand leaked materials a second while sailing with Ocean Currents. With Valheim Visuals installed and normal-map boosting or particle settings enabled, the game stalls more and more as those materials pile up.

**What RuneMagic does.** `ValheimMod.Monobehaviours.SpriteFadeInOut.Awake` reads `sprite.material` to read and animate `_EmissionColor` or `_Color`. Reading `sprite.material` calls `Renderer.material`, which clones a new `Material` per sprite. When `Update` destroys the GameObject after `lifeTime`, Unity doesn't destroy the cloned `Material`. Valheim Visuals' `ValheimVisuals.LoadedMaterials.Get()` calls `Resources.FindObjectsOfTypeAll<Material>()` for `ValheimVisuals.Materials` and `ValheimVisuals.Particles`, so scanning thousands of leaked materials causes growing stalls.

**What CrossModCompat changes.** CrossModCompat transpiles `SpriteFadeInOut.Awake` to wrap the `sprite.material` read. The wrapper captures `renderer.sharedMaterial` before reading `renderer.material`. When `material` is non-null and differs from that captured reference, CrossModCompat attaches a `RuneSpriteMaterial` component that holds a non-serialized reference to the cloned material and destroys it in `OnDestroy()`.

**A fix in RuneMagic.** Keep a reference to the cloned `Material` in `SpriteFadeInOut` and call `Object.Destroy` on it in `OnDestroy()`, or animate color through a `MaterialPropertyBlock` on `sharedMaterial` instead of calling `sprite.material`.

## Piece name allocated on every entry during rune lookups

Fix group: `RuneMagic.RequirementLookup`. Runs on clients.

**What RuneMagic does.** `ValheimMod.UnlockManager.isUnlockable(Piece piece)` loops through `ValheimMod.ValheimMod.runemagicPieceConfigs` and calls `runemagicPieceConfig.pieceName.Equals(piece.gameObject.name)` on every iteration. Accessing `UnityEngine.Object.name` crosses into native Unity and allocates a fresh `string` on every entry checked.

**What CrossModCompat changes.** CrossModCompat transpiles `UnlockManager.isUnlockable` to read `piece.gameObject.name` once into a local variable right after the null check and compare against that variable inside the loop.

**A fix in RuneMagic.** Store `piece.gameObject.name` in a local `string` variable before the `foreach` loop in `UnlockManager.isUnlockable`.

## Related fixes on other pages

- **Foundation Rune over HearthBelow holes.** Covered under `Terrain.HearthBelow` in [HearthBelow](HearthBelow.md#surface-edits-over-a-dug-hole-leave-the-hole-open).
