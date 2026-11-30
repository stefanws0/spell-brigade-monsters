# Spawn research: custom EnemyType 1000/1001

Read-only static analysis of the game build in the `test` profile interop (2026-11-30).
Tools: SbProbe `types` / `xref` / `dis` (RVAs are GameAssembly.dll), the xref dump `character-research\dumps\xref_runtime_all.txt`, and AssetRipper YAML.
Tags: **[asm]** disassembly, **[xref]** call graph, **[yaml]** asset data, **[infer]** reasoned but not verified.
Field offsets are il2cpp object offsets. Use the interop properties in mod code, not the offsets.

## 1. Spawn pipeline

**EnemySpawner** (`: Singleton<EnemySpawner>`, reach it with `EnemySpawner.Instance`).
- Fields:
  - `enemyPrefabRegistry` (+0x20)
  - `Dictionary<EnemyType,NetworkObject> enemyTypeToPrefab` (+0x38)
  - `maxNumberOfConcurrentEnemies`, `currentWave`, `trackedElitesWithSpawnMultipliers`
- There is only ONE `SpawnEnemy` overload: `SpawnEnemy(NetworkObject enemy, Vector3 position, EnemySpawnRotation rot) : NetworkObject`.

`EnemySpawner` methods:
- `Awake` calls `Singleton.Awake`, then `CreateEnemyTypeToPrefabDictionary` [xref]. Awake runs on every peer that has the scene object, clients included [infer].
- `CreateEnemyTypeToPrefabDictionary` @290F4D0 [asm] does `enemyTypeToPrefab = new Dictionary()`, then loops over `enemyPrefabRegistry.Entries` calling `dict.Add(entry.Type, entry.Prefab)`. The Add uses `TryInsert` with behaviour 2 = ThrowOnExisting (stub @1D71090), so a duplicate Type in `Entries` would throw.
- `GetRandomEnemyForWave(WaveConfiguration wave)` @290FC90 [asm]:
  1. `list = wave.EnemyProbabilitiesForSelectedWorld.Where(p => HasCapacityForEnemyType(p.Type)).ToList()`
  2. `idx = RandomWithProbability.GetItemByProbability(list.Select(p => p.Probability))`
  3. `return enemyTypeToPrefab[list[idx].Type]`. This is a **throwing get_Item**: an unknown type gives KeyNotFoundException.

  Weights are raw floats, not normalised: the Mole event uses 1000 next to 10–80.
- `SpawnRandomEnemy(wave, pos)` calls `GetRandomEnemyForWave`, then `SpawnEnemy`.
- `<SpawnRandomEnemiesCoroutine>d__28.MoveNext` is the real wave loop. It uses:
  - `EnemySpawnPointManager.GetRandomSpawnPointPattern`
  - `ObjectiveDirector.GetEnemySpawningMultiplier`
  - `GetEliteSpawnMultiplier`
  - `NumberOfEnemiesPerSpawnForCycle`
  - `SessionManager.GetNumberOfPlayers`
  - `TryGetSpawnPosition`
  - `GetRandomEnemyForWave`
  - `SpawnEnemy`

  `SpawnWaveCoroutine` drives it with `SpawnIntervalInSecondsForDifficultyAndCycle` and `HasExceededMinNumberOfConcurrentEnemies` [xref].
- `SpawnEnemy` @2910B70 [asm]: `GetSpawnRotation`, then `NetworkManager.Singleton.SpawnManager.InstantiateAndSpawn(prefab, ownerClientId 0, destroyWithScene true, isPlayerObject false, forceOverride false, pos, rot)`. It does no EnemyType lookup and no pooling.
- `SpawnGroupAsync(EnemyGroupSpawnConfig)`, `<SpawnGroupAsync>d__16.MoveNext` @291B0B0 [asm]: `enemyTypeToPrefab.TryGetValue(config.EnemyType, out p)`. If the type is missing it logs `"No prefab registered for enemy type '{0}'."` via `Logger.LogError` and returns. **Safe.** Its caller is `HealthThresholdSpawner+<TriggerSpawnRoutine>d__26` (boss adds).
- Elites go `SpawnEliteEnemies` → `EliteEnemyConfiguration.BuildSpawnBatch` → `SpawnEliteBatchRoutine`. The lambda `_SpawnEliteBatchRoutine_b__18_0` does `enemyTypeToPrefab[type]` (**throwing**) → `SpawnEliteEnemy` → `SpawnEnemy`.

**HasCapacityForEnemyType(EnemyType)** @2910260 [asm], the per-type caps:
- `count = <static enemy list>.Count(e => e.enemyType == type)`. The list is `Enemy.AllEnemies` [infer: TypeInfo static, lambda compares Enemy+0x90].
- `cap = <Singleton>.Instance.<list>.Count`. This is probably the player count [infer].
- `switch (type)`:

  | Type | Rule |
  |---|---|
  | Buffer 9, BufferFast 31, Hoarder 35 | `count < cap` |
  | SneakyBug 11 | `< 4·cap` |
  | FlyingManta 14 | `< 3·cap` |
  | Mole 15, Stinkbug 20, MindFlayer 42 | `< 2·cap` |
  | default | `true` |

  **1000/1001 always have capacity, so they have no cap.** Jump table decoded at 2910484.

**EnemyPrefabRegistry** (`ScriptableObject`).
- `List<Entry> Entries`.
- `GetPrefab(EnemyType)` uses a LINQ `First` over `Entries` (DisplayClass5_0). It has no callers [xref].
- `EnemyPrefabRegistry+Entry` is a **struct** (`Type`, `Prefab : NetworkObject`, auto-props).
- The only asset is `EnemyPrefabRegistry` (file 11, pathId 149346), with 39 entries [yaml].
- At runtime, read it as `EnemySpawner.Instance.enemyPrefabRegistry`. It is not a singleton and is not loaded from Resources.
- An unrelated class `EnemyPrefab {Type, Prefab}` exists, with no use found.

**WaveConfiguration** (`ScriptableObject`).
- Fields: `minNumberOfConcurrentEnemies`, `spawnIntervalInSeconds`, `numberOfEnemiesPerSpawn`, `EnemySpawnPatternStrategy`, `List<EnemyProbability> EnemyProbabilities` (+0x30).
- `get_EnemyProbabilitiesForSelectedWorld` @27A5C10 [asm] = `EnemyProbabilities.Select(p => p.ToProbabilityForSelectedWorld()).ToList()`. It builds a **fresh list on every call**.
- Callers [xref]:
  - `EnemySpawner.GetRandomEnemyForWave`: every spawn, host only.
  - `RunManager.DisplayWaveInfo`: a debug text block, "EnemyProbabilities:".
- The assets are shared. There are 55 `WaveConfiguration` assets, referenced from `RunConfiguration.Waves` and `WavesAfterFirstCycle` across 4 runs. For example, wave_13/15/17/19/20 are each referenced 8 times (waves.csv). Appending once per asset is therefore enough. Guard against appending twice, because SOs live for the whole process unless they are unloaded [infer].

**WaveConfiguration+EnemyProbability** (class).
- Fields: `EnemyType Type` (+0x10), `float Probability` (+0x14).
- `ToProbabilityForSelectedWorld()` @2788C40 [asm]: if the world is selected and `currentWave >= EnemyVariantSpawnConfigurationRepository.GetWaveToStartSpawningVariantEnemies()`, it returns a new probability whose type comes from `switch(Type-4)` (a range check of 0..5). Otherwise it returns `this`.
- `GetEnemyTypeForSelectedWorld(EnemyType)` @27889D0 uses the same mapping:

  | Base type | World | Variant |
  |---|---|---|
  | TeethyWorm 4 | 1 | 33 |
  | ShieldCrab 5 | 4 | 43 |
  | ExplodingTick 6 | 2 | 30 |
  | Crablodon 7 | — | (not in the table) |
  | Spitter 8 | 0 | 32 |
  | Buffer 9 | 3 | 31 |

  **Types ≥ 10 pass through unchanged, so 1000/1001 are safe.**

**AverageExperienceForWaveCalculator**.
- Its `experiencePerEnemyType` dictionary is created **empty** in both `.ctor` and `GetExperiencePerEnemyType` @25DEA70 [asm].
- `_GetAmountOfExperienceForEnemies_b__6_0` uses a throwing get_Item, so it would throw for *any* type in this build.
- Its only consumer is `DebugFastForwardController` (debug input) [xref]. It is **not used in normal play**, so ignore it.

**Hook recommendation**
- (a) Prefab resolution: Harmony **postfix on `EnemySpawner.CreateEnemyTypeToPrefabDictionary`**: `__instance.enemyTypeToPrefab[(EnemyType)1000] = prefabNO` (use the indexer set, not Add). This covers `GetRandomEnemyForWave`, `SpawnGroupAsync` and the elite lambda with a single patch. It runs in Awake, so the prefabs must already exist when the gameplay scene loads. Do not append to `Entries`: it is a struct list, and duplicates make Awake throw.
- (b) Wave mix, either:
  - a **postfix on `WaveConfiguration.get_EnemyProbabilitiesForSelectedWorld`** that appends `new EnemyProbability { Type = (EnemyType)1000, Probability = w }` to `__result` (the list is fresh, so no SO mutation). You can gate it on `__instance.name`, world or wave.
  - or append once to each SO's `EnemyProbabilities`, with an idempotency check.

  Add a postfix on `HasCapacityForEnemyType` if you want a concurrency cap for type ≥ 1000. Set `Enemy.enemyType = 1000` on the cloned prefab so the count works.

## 2. What breaks for EnemyType 1000/1001

| Call site | Behaviour | Runs on |
|---|---|---|
| `EnemySpawner.GetRandomEnemyForWave`: `enemyTypeToPrefab[type]` | **KeyNotFound** if not registered | host (spawn coroutine) |
| `EnemySpawner._SpawnEliteBatchRoutine_b__18_0`: `enemyTypeToPrefab[type]` | **KeyNotFound**, only if added to `EliteEnemyConfiguration.weightedEnemies` | host |
| `EliteEnemyConfiguration.BuildSpawnBatch` | throwing get_Item on a count map built from the same `weightedEnemies` list, so it is consistent | host |
| `AverageExperienceForWaveCalculator._GetAmountOfExperienceForEnemies_b__6_0` | KeyNotFound (empty dict, any type) | debug only |
| `EnemySpawner+<SpawnGroupAsync>`: `TryGetValue` | LogError and skip | host |
| `HasCapacityForEnemyType` switch | default → true | host |
| `EnemyProbability.ToProbabilityForSelectedWorld` / `GetEnemyTypeForSelectedWorld` switch | range-checked pass-through | host |
| `PlayerHealthContainer.LogPlayerDeathEvent` @26C9C30: `EnemyType.ToString()` → `Enum.Parse<CauseOfDeath>` | "1000" parses as a numeric value, so **no throw**. Analytics gets CauseOfDeath 1000 [infer from .NET Enum.Parse semantics] | the dying player's peer [infer] |
| `RunManager.DisplayWaveInfo`, `EnemyGroupSpawnConfig.PrintMembers` | ToString gives "1000" | debug text |
| Equality checks only (safe): `HomingProjectile.HasHitSquid` / `OnTriggerEnter` (==10), `PullInEnemiesVariant.IsEventEnemy` (range 0x11..), `IsNotEnemyTypeStatement.Evaluate`, `EnemyTrackingAudioSource` filter, `DodgeBossAsSunMageChallengeTracker` (10/19/29), `DodgeFatalHitChallengeTracker` (no type check) | safe | all |

How this list was built:
- A full-disassembly scan (all Runtime methods) found only four methods that box EnemyType (TypeInfo #46022): `PrintMembers`, `SpawnGroupAsync`, `LogPlayerDeathEvent` and `DisplayWaveInfo`.
- The switch/compare scan on `Enemy+0x90` found only the equality sites above.
- No `Enum.GetValues(typeof(EnemyType))`. The GetValues callers are store, save-migration and artifact code.
- No arrays indexed by EnemyType. No other `Dictionary<EnemyType,…>` exists in Runtime: the only ones are on EnemySpawner, EliteEnemyConfiguration and AverageExperience.

## 3. Persistence

- **Save data (`PlayerSaveData`)** has no EnemyType or kill-per-type field. It holds challenges, upgrades, ranks, worlds, elements, objectives and artifacts [types].
- **Kill stats** (`PlayerGameplayStats`, `GameplayStatType`) only keep totals (EnemyKills 5, …). `EnemyKillsTracker.OnEnemyKilled(OnEnemyKilledEventData{DamageSourceClientId})` carries no type. `EnemyKilledEventArgs` / `EnemyKilledByPlayerEventArgs` carry an `EnemyHealthContainer`, not a type.
- **Challenges / Steam achievements** check boss kills with `BossType` (`KillHydra/Squid/ToadChallengeTracker.OnBossDefeated`), or equality on specific EnemyTypes. ChallengeManager stringifies `ChallengeId`, never EnemyType.
- There is no bestiary or compendium.
- **Analytics leak only:** `PlayerHealthContainer.LogPlayerDeathEvent` sends a `PlayerDeathEvent{CauseOfDeath = (CauseOfDeath)1000}` to Unity Analytics. `PlayerDeathUnityEvent.FromAnalyticsEvent` turns it into the string "1000".
- Optional minimal patch: a prefix on `PlayerHealthContainer.LogPlayerDeathEvent(DamageInfo)` that returns false when `damageInfo.TryCast<EnemyDamageInfo>()?.EnemyType >= 1000`. Nothing reaches ES3 or Steam stats.

## 4. Enemy-side runtime

- **Speed.** There is no per-EnemyType or difficulty speed table.
  - `EnemyNavigationController.navigatorPrefab` (a GameObject, for example `Enemy_Crabling_Navigator`) holds a `NavMeshAgent` (Crabling `m_Speed 2.52`, `m_Acceleration 360`, `m_AngularSpeed 360`, `m_Radius 0.25`) [yaml] and a `NavMeshEnemyNavigator`.
  - `NavMeshEnemyNavigator.Initialize` @2931310 [asm] sets:
    - `baseSpeed = agent.speed`
    - `baseAngularSpeed`
    - `randomSpeedMultiplier = Random.Range(0.9, 1.1)`
    - `agent.radius *= Random.Range(1.0, 1.5)`
    - `waveSpeedMultiplier =` a call through the `runManager` interface [infer: wave speed]
  - `SetSpeedMultiplier(m)` @2931750 sets `agent.speed = m·baseSpeed·random·wave` (and angular speed the same way). The slow and freeze stacks feed `m` through `NetworkBehaviourWithSlowDown` and `EnemyBuffer.GetBuffMultiplier`.
  - For a faster or slower enemy, change `m_Speed` on the cloned navigator prefab's NavMeshAgent.
- **Navigator is host-only.**
  - `EnemyNavigationController.OnNetworkSpawn` @29270E0 [asm], on the server only (`IsServer` byte at +0x26): it takes an id from a pool (uint16 `EnemyId`), calls `RegisterEnemy` and `NotifyEnemyIdOnNotServerRpc`, then `Object.Instantiate(navigatorPrefab, pos, rot)` and `GetComponent<IEnemyNavigator>`.
  - On clients it only creates an `EnemyMovementPredictor` chosen by `predictionType` (0/1) and interpolates snapshots.
  - So the navigator prefab only needs to exist on the host. It is not a NetworkObject.
- **HP.**
  - `EnemyHealthContainer.Initialize` → `CalculateMaxHealth` @2908340 = `maxHealth` (prefab) × (1 + 0.5·(players−1) if `shouldScaleWithAmountOfPlayers`) × World (1.0–1.35) × Difficulty (1.10/2.05/3.0) × (1 + CycleExtra) × `GetWaveDifficultyMultiplier`. There is an optional run-progression term (×(1 + 6·progress)), and `shouldIgnoreEnemyDifficultyParameters` drops World × Difficulty. See balance/scaling.md §1.
  - The result is replicated by `HealthContainer.SyncedMaxHealth` / `SyncedCurrentHealth` (NetworkVariable<float>).
  - There is no per-type term.
- **Contact damage.**
  - `Enemy.Start` / `OnDamageMultiplierChanged` → `SetDamageInfo` @2913A30 [asm]: `DamageInfo = new EnemyDamageInfo{EnemyType = enemyType}`, `Damage = contactDamage(+0xA8) × World × Difficulty × (1 + 0.125·CycleExtra) × runManager wave factor × damageMultiplier.Value`.
  - `Enemy.OnTriggerEnter` collects player `Hitbox`es. `Enemy.Update` calls `Hitbox.Hit` on them.
- **Per-type data tables.** None keyed by EnemyType were found.
  - `EnemyVariantSpawnConfiguration` holds only `spawnBiomeSpecificEnemiesStartingFromWave`.
  - `EliteEnemyConfiguration.weightedEnemies` is opt-in.
  - XP comes from the prefab's `EnemySpawnPickupsOnDeath.numberOfExperience`.
  - Everything else is serialized on the prefab.
  - Crabling components [yaml]: NetworkObject, Enemy, EnemyHealthContainer, HitEffectVisualizer, EnemySpawnPickupsOnDeath, EnemyNavigationController, SpellTarget, CorruptedEnemyAttacker, DamageMutliplier, EnemyBuffer, EnemyDespawnOnDeath, Hitbox.

## 5. Netcode

- Enemies are plain NGO spawns: `InstantiateAndSpawn(prefab)` on the host.
- Clients resolve the object through NGO's `NetworkPrefabs` list (`GlobalObjectIdHash`). No game code on the client looks anything up by EnemyType.
- No `NetworkPrefabHandler.AddHandler` and no enemy pool were found [xref: `GameObjectPool` (string-keyed) is only used by spells, turret and XP-orb artifact].
- **Requirement:** the modded prefab must be registered as a network prefab with an identical `GlobalObjectIdHash` on host and on every client before they connect. For example, clone a vanilla enemy at startup, assign a deterministic hash, and call `NetworkManager.AddNetworkPrefab`. Otherwise clients fail to spawn it. [infer: standard NGO behaviour]
- Clients run `Enemy.Awake/Start/SetDamageInfo`, HealthContainer sync and the movement predictor. All of these work with type 1000.
- `EnemySpawner.Awake` runs on clients too. The dictionary postfix is harmless there.

## 6. Debug hotkey spawn (host only)

```csharp
if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer && EnemySpawner.Instance != null)
    EnemySpawner.Instance.SpawnEnemy(myPrefabNO, pos, EnemySpawnRotation.TowardsClosestPlayer); // enum: TowardsClosestPlayer 0, Random 1
```

Alternative (async, through the dictionary, logs instead of throwing):

`EnemySpawner.Instance.SpawnGroupAsync(new EnemyGroupSpawnConfig((EnemyType)1000, count, originTransform, minR, maxR, minDur, maxDur, EnemySpawnRotation.Random))`
