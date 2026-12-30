# Zen.ModLib

Covers Zen.ModLib 1.15.3 with Valheim 1.0.32. The world update entry also needs Network 1.1.1.

Fix group names match `BepInEx/LogOutput.log`. Back to the [README](../../README.md).

## Double world updates with Network

Fix group: `Network.SendLoop`. Runs on dedicated servers. Needs Network.

**What you see.** Network's `Adaptive ZDO Scheduler` and Zen.ModLib's `Network - Dedicated Server - SendToPeers Sync` are both on by default. Both change how a dedicated server sends world updates to players. Under normal pacing, only Network sends updates. When the server's send timer passes 50 ms, such as during a lag spike, Zen.ModLib makes the server run a second update pass and adds extra work at the worst moment.

**What the two mods do.** Both mods attach a Harmony prefix to `ZDOMan.SendZDOToPeers2(float dt)` that suppresses vanilla's one-peer-per-frame loop, and neither checks whether the other already ran:

- Network's `PeerSendRate.ServeEveryPeerOnAnInterval.Prefix` runs when `Network.ImprovementEnabled(Network.adaptiveZdoScheduler)` is `true` (both `Enable Networking Improvements` and `Adaptive ZDO Scheduler` set to `On`). It budgets peers across frames with `SendBudget.Take`, calls `SendZDOs` for each due peer, resets `__instance.m_sendTimer = 0f` and `__instance.m_nextSendPeer = -1`, and returns `false`. When `SendBudget.Take` returns `0`, the prefix returns `false` without resetting `m_sendTimer`.
- Zen.ModLib's `OptimizeNetworkZDOManSendToPeers2.ZDOMan_SendZDOToPeers2` runs on dedicated servers (`ZNet.instance.IsDedicated()`) when `Network - Dedicated Server - SendToPeers Sync` (`ModLib.Configs.OptimizeNetworkSendToPeersSync.Value`) is `true`. HarmonyX runs every prefix on a method and skips the original only after checking the combined `__runOriginal` value, so Zen.ModLib's prefix still runs even after Network's prefix returns `false`. Zen.ModLib's prefix takes `ref bool __runOriginal` without checking its incoming value. It sets `__runOriginal = false` and adds `dt` to `__instance.m_sendTimer`. Whenever `__instance.m_sendTimer > 0.05f`, it resets `m_sendTimer = 0f` and calls `SendZDOs(peer, false)` for every peer in `__instance.m_peers`. On a lag spike where `dt > 0.05f`, or whenever `m_sendTimer` climbs past `0.05f` between Network's send frames, Zen.ModLib runs a full send pass over every peer on top of Network's scheduler.

**What CrossModCompat changes.** CrossModCompat attaches a prefix to `OptimizeNetworkZDOManSendToPeers2.ZDOMan_SendZDOToPeers2` during preparation. During startup verification, it confirms that Network's and Zen.ModLib's prefixes are the sole prefixes from each mod on `ZDOMan.SendZDOToPeers2`. It then forces HarmonyX to rebuild `ZDOMan.SendZDOToPeers2` so Mono does not keep an inlined copy of Zen.ModLib's prefix inside the wrapper. CrossModCompat's prefix checks `Network.ImprovementEnabled(Network.adaptiveZdoScheduler)` live and returns `false` while Network's scheduler is active. If you turn off `Adaptive ZDO Scheduler` or `Enable Networking Improvements` in Network's config, Zen.ModLib's send loop resumes right away while `Network - Dedicated Server - SendToPeers Sync` stays enabled.

**A fix in Zen.ModLib.** Order `OptimizeNetworkZDOManSendToPeers2.ZDOMan_SendZDOToPeers2` after `org.bepinex.plugins.network` or at a lower priority, and check `if (!__runOriginal) return;` at the top. Alternatively, check Network's live scheduler state inside the prefix so config changes take effect without a restart.

## Related fixes on other pages

- **Delayed attack animation changes dropped with ValheimPerformanceOptimizations.** Covered under `VPO.Animation` in [ValheimPerformanceOptimizations](ValheimPerformanceOptimizations.md#delayed-attack-animation-changes-dropped-with-zenmodlib).
