# WIP — Трекер исправлений `COTL-COOP`

Перед началом работы обновите [общую таблицу в ветке `coordination/wip`](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/blob/coordination/wip/WIP.md). Поставьте `[~]`, укажите ветку и автора в Active Locks и отправьте бронь в Git до правок кода. Если другой агент успел занять ID, выберите свободную задачу. Подробный порядок описан в [`AGENTS.md`](AGENTS.md). Локальный разбор проблем находится в `docs/desync-audit-p49.md`.

## Легенда статусов

- `[ ]` — открыто (`open`)
- `[~]` — в работе (`in_progress`, обязательно указать ветку и автора в таблице ниже)
- `[x]` — исправлено и проверено (`fixed`, указать ветку/коммит и запись в журнале)
- `[-]` — отклонено / уже не воспроизводится (`invalid` / `already_fixed`, с коротким пояснением)

## В работе сейчас (Active Locks)

| Ветка | Кто | ID задач | Затрагиваемые файлы / подсистемы | Начато | Заметки |
|---|---|---|---|---|---|
| *(свободно)* | — | — | — | — | — |

## Чеклист находок из аудита (Protocol 49 / коммит `6531478`)

### 1. Движение, переходы, OOB, камера, транспорт (`M-*`)

- [x] `M-P0-01` [P0] Перестановка между `SceneChange` (Lane 1 bulk) и игровыми переходами/эпохами (Lane 0) *(дедуп. с `S-P0-02`)* *(ветка `fix/scene-room-sync`)*
- [x] `M-P0-02` [P0] Удалённая кукла триггерит `RoomLockController.OnTriggerExit2D`, телепортируя локального игрока и захлопывая двери *(ветка `fix/scene-room-sync`)*
- [x] `M-P0-03` [P0] Вечный deadlock `Transitioning`, преждевременный `remote.EndGoToAndStop()` и разрушение коллбэков в `DungeonSync` *(ветка `fix/scene-room-sync`)*
- [x] `M-P0-04` [P0] `BaseRoomSync.OnBaseRoom` поднимает `MpSession.RoomEpoch` до буферизации и оставляет Гостя на чужой эпохе *(ветка `fix/scene-room-sync`)*
- [x] `M-P0-05` [P0] Ошибочные AABB-границы комнат и origin-raycast `PointWithinIsland` *(ветка `fix/scene-room-sync`)*
- [ ] `M-P1-01` [P1] Перегенерация этажа (`BiomeGenerator.Regenerate` / `SetRoom`) не повышает `RoomEpoch`
- [x] `M-P1-02` [P1] Тряска физики/скорости/анимаций `PlayerPuppet` и выбросы `SnapshotSmoother` *(ветка `fix/scene-room-sync`)*
- [x] `M-P1-03` [P1] `InferEntryDirection` и игнорируемый `HostSpawn` ломают телепорт-спавны (Boss/Respawn/BaseDoor) *(ветка `fix/scene-room-sync`)*
- [x] `M-P1-04` [P1] `FirstEntryWalk` досрочно запускает `GoToCallback` Ламба на Госте *(ветка `fix/scene-room-sync`)*
- [x] `M-P1-05` [P1] `SceneSync.OnSceneRequest` игнорирует `clientEpoch`; `BaseRoomSync.OnBaseRoomRequest` срывает диалоги/переноску тел *(ветка `fix/scene-room-sync`)*
- [ ] `M-P1-06` [P1] Угон `PlayerGoTo`, устаревший `ReleaseWalk`, `CameraHudPatches`, `Unstick` и `TimeScaleSync`
- [ ] `M-P2-01` [P2] `MapSync` без эпох, портит `BiomeGenerator.Instance.Seed` и сбрасывает куклу
- [ ] `M-P2-02` [P2] `DungeonSync.OnRoomRequest` отбрасывает двери `DungeonFirstRoom` и `Exit`
- [ ] `M-P2-03` [P2] Глобальная FIFO-очередь `RoomRandom` сдвигается при отмене/перекрытии `GenerateRoom.Generate`
- [ ] `M-P2-04` [P2] Мелкие дыры `GoopDoorSync`, `Checkpoints`, `CameraSync` и `LocalUdpTransport`

### 2. НПС, последователи, база, структуры, взаимодействия (`N-*`)

- [ ] `N-P0-01` [P0] Софтлок Гостя и угон камеры/игрока Хоста при `GuestAction` (`ReapSouls`, `Prison.ReEducate`, `TraitManipulator`, `Ranch`, `Fisherman`)
- [ ] `N-P0-02` [P0] Перехват магазина Gofernon патчит неверную перегрузку `UIManager.ShowItemSelector`
- [ ] `N-P0-03` [P0] Ghost-последователи на не-проходимых локациях (`Missionary`/`Demon`/`Dungeon`) и не-эпохированный `FollowerAnim`
- [ ] `N-P0-04` [P0] Ранчо (`Interaction_Ranchable`), `FollowerPet`, криттеры и world NPC полностью не синхронизируются
- [ ] `N-P1-01` [P1] `FollowerMovePatches` не блокирует `FixedUpdate`/`EnsureWithinBounds`/`TimedAction` и не согласован с `DrivesLocalPath`
- [ ] `N-P1-02` [P1] `UILogisticsMenuController.ConfirmLogistics` всегда перезаписывает последний слот
- [ ] `N-P1-03` [P1] `FollowerRosterSync.OnRoster`/`OnInfos` мутируют списки посреди `RitualSync.Active`; `GuestTick` перетирает 9 списков ID без side effects
- [ ] `N-P1-04` [P1] `StructureSync` теряет `OnPlaced`/`OnBuildComplete`/`OnProgress` во время `SaveHandoff`/`SceneSync`, а `ResetForSave` не чистит `Deferred`
- [ ] `N-P1-05` [P1] `StructureDataSync` стопорит обновления при любом открытом меню или Хосте в данже
- [ ] `N-P1-06` [P1] `FollowerCommandSync` глушит DoF Хоста глобально на 30s и пропускает async `OnConversationNew/End/ShowBW/Pause`
- [ ] `N-P2-01` [P2] `FollowerSync.HostRecruited`/`HostReindoctrinated` отправляют без проверки `MpSession.IsHost`
- [ ] `N-P2-02` [P2] Неполные `ResetForSave` в `FollowerMoveSync`, `FollowerRosterSync` и `FollowerSync`
- [ ] `N-P2-03` [P2] `CultSync.GuestAskQuestionRoutine` утекает `SkipNextStoneDecrement = true` и не валидирует `PlayerTreeUpgrade`
- [ ] `N-P2-04` [P2] `StructureStateSync.Tick` пропускает новые структуры на первом тике; `RitualSync.OnStart` молча дропается вне `Church`
- [ ] `N-P2-05` [P2] `InteractSync`: покупки магазинов спавнятся на полу у Хоста; нет синхронизации `TraderTracker.BuyOffset`
- [ ] `N-P2-06` [P2] `ScanAnimations` без троттлинга, shallow-copy в `CopyInto`, неполный `Look()`

### 3. Диалоги, катсцены, выборы, туториалы, софтлоки (`D-*`)

- [ ] `D-P0-01` [P0] `ConversationSync.OnPlay` вырезает `ActionCallBack`/`EventCallBack`/`CallBack`/`DoctrineResponses`; босс-интро обходят `DoClose` через `Destroy + ClearConversation`
- [ ] `D-P0-02` [P0] `ConversationSync.OnPlay` передаёт `SetPlayerInactiveOnStart = true`; для `CallOnConversationEnd == false` нет watchdog без `LetterBox`
- [ ] `D-P0-03` [P0] Нет `convoId` эпохи: старый `_pendingCutsceneEnd` убивает Conv 2; коллизия `_peerOpening`; dual-advance
- [ ] `D-P0-04` [P0] `SimpleConversationPatches.Share` теряет non-Spine диалоги; `CameraScope.NearLocal` морозит камеру Гостя
- [ ] `D-P0-05` [P0] `UITarotChoiceOverlayController` отсутствует в `ChoiceMenuSync.KindOf`
- [ ] `D-P0-06` [P0] Дедлоки ввода: `AllowInputOnlyFromPlayer`, `ForceBlockMenus`, `GameManager.InMenu`, `DialogueWheel` и `Unstick.Free`
- [ ] `D-P0-07` [P0] Софтлоки `RespawnRoomManager` (`case 8` / `case 9`, итератор `FollowerConsumed`)
- [ ] `D-P1-01` [P1] `RoutineReplay` (`SinOnboarding`) игнорирует `Feature.Conversations = false`, висит на `DoctrineController.Play` и портит `PlayerFarming.Instance`
- [ ] `D-P1-02` [P1] `ConversationSync.Tick` (0.85s) двойным `ShowNextLine(true)` скипает строку 0 и показывает `SpeechBubble` поверх доктрин
- [ ] `D-P1-03` [P1] `TutorialSync` теряет очереди (`_pendingTopic` скаляр), шлёт лишний `open:false` для `-1` и дропает реплеи
- [ ] `D-P1-04` [P1] `ChoiceMenuSync` отслеживает только одно `_menu` (ломается на стеках меню и `RoutineReplay`)
- [ ] `D-P1-05` [P1] `RitualSync`: эхо-утечка в `CutsceneSync.CanSend`, гонка `_replaySeq`, преждевременный `OnConversationEnd()`
- [ ] `D-P1-06` [P1] `RelicLessonSync` спавнит врагов поверх открытого `UIRelicMenuController` (`Time.timeScale = 0f`)
- [ ] `D-P1-07` [P1] `OnboardingSync.Apply` делает `SetActive(false)` посреди диалога и игнорирует `Feature.Conversations = false`
- [ ] `D-P1-08` [P1] `SimPauseSync` морозит мир Гостя на приватных диалогах Хоста и блокирует паузу Гостя
- [ ] `D-P2-01` [P2] `CutscenePatches.ConversationNew`/`ConversationEnd` игнорируют `__runOriginal`; `StillFrozenCheck` выходит навсегда; хрупкий `StackTrace`
- [ ] `D-P2-02` [P2] Один общий `_anchor`, `NearbySkeleton` возвращает родительский контейнер, `ConversationStart` без эпохи, неполный `OnStopped`
- [ ] `D-P2-03` [P2] `WriteEntry`/`ReadEntry` меняют местами Host/Guest и теряют VO; `Advanced` шлёт на пустых кликах
- [ ] `D-P2-04` [P2] `_pendingCutsceneEnd` / `_letterboxStuckSince` переживают смену комнаты/сцены и `Unstick.Free`

### 4. Боёвка, враги, боссы, союзники, FX, HP/ревайв, награды (`C-*`)

- [x] `C-P0-01` [P0] Глобальное 0.5s окно `VisualSync._mirroringUntil` отравляет реальные снаряды, заклинания и пул Хоста *(ветка `fix/visual-mirror-pool`, `fb60fb6`)*
- [ ] `C-P0-02` [P0] Зеркальные проклятия (`Spell_Teleport`, `BarrierAbility`, `BlastPush`, `Vortex`, `Fireball`/`Tentacle`/`ProjectileAOE`) пробивают изоляцию
- [x] `C-P0-03` [P0] (`fix/explosion-pool-sync`) Пулы `Explosion` / `LightningRingExplosion` навсегда отравлены в `VisualSync.Mirrored` на Госте
- [x] `C-P0-04` [P0] Бесконечный loop спавна и загрязнение `Health.team2` в `AllySync.OnSpawn` *(ветка `fix/enemy-ally-puppets`, `de8b6c2`)*
- [x] `C-P0-05` [P0] `EnemyPuppetPatches` пропускает `Awake`/`OnEnable` pre-base, `OnHit`/`OnDie`, `damageColliderEvents` и `Spine.Event` *(ветка `fix/enemy-ally-puppets`, `de8b6c2`)*
- [ ] `C-P0-06` [P0] Рассинхрон `ReviveStateMachine`: тихий KO Хоста, потеря реальных KO и снос i-frames в `WakeFully`
- [ ] `C-P0-07` [P0] `SharedRewards`: рассинхрон RNG сундуков и вечная блокировка подиумов на Run 2 (нет `RoomEpoch`/run ID)
- [ ] `C-P1-01` [P1] `MiniBossSync`: зависание не-`FirstMiniBossIntro`, сброс `_host`, удаление закопанного босса
- [x] `C-P1-02` [P1] `EnemyMatchRegistry.ReconcileAll`: `pass2` воскрешает `HiddenAsOrphan`, `bossFallback` мешает боссов с обычными *(ветка `fix/enemy-ally-puppets`, `de8b6c2`)*
- [x] `C-P1-03` [P1] `EnemySync.OnDied` без `BreakBlocking`, `ForceKill` и сброса `InActive` *(ветка `fix/enemy-ally-puppets`, `de8b6c2`)*
- [ ] `C-P1-04` [P1] Многочастные боссы: коллизии `PathOf`, капы 4/96, джиттер `OnPartMove`, пробелы `Resend` и утечка `SpawnPuppet`
- [ ] `C-P1-05` [P1] `HealthSync.OnDamageRequest`: `dealDamageImmediately: false`, нет эпохи для `b==0`, `Slots.Remote` self-reflection
- [ ] `C-P1-06` [P1] Гонки `PlayerHealth` vs `PlayerHearts`: `_holdHostUntil`, двойной срез `totalHP`+`HP`, 1s blackout, отмена wipe
- [ ] `C-P1-07` [P1] Ревайв от Гостя списывает сердца с Хоста и даёт бесплатные 2.5s i-frames; утечка `HealthSync.Bypass`
- [ ] `C-P1-08` [P1] `AllySync`: порча пулов, неблокируемые `IEnumerator`, нет `Silence` и нет `Demon`/`Familiar`/`AddCharm`
- [ ] `C-P1-09` [P1] Ловушки и бомбы: `TrapRockFall`, `ForgetPrefabOwners`, `BombTargets`, `FleshBomb`/`PoisonBomb`, `CreateExplosionCustomFX`, `TrapLava`, `EffectSync.OnBomb`
- [ ] `C-P1-10` [P1] `SharedRewards`: 2s таймаут, безусловный `ChestPatches.Skip`, двойной `Interaction_Tarot`, залипший reroll на Госте
- [ ] `C-P2-01` [P2] `EnemySync`: чанки >40 врагов отключают `RoomRosterCoverage`, не обнуляется `rb.velocity`, `EnsurePuppetVisibleAndClean` сбрасывает `invincible`/`untouchable`
- [ ] `C-P2-02` [P2] `TrapEffectPatches.Beam` шлёт двойной `BeamPlay` при первой async-загрузке
- [ ] `C-P2-03` [P2] `AllySync` и `HazardSync` без `RoomEpoch`, сброса на `OnBiomeLeftRoom` и flip-scale
- [ ] `C-P2-04` [P2] `CursePatches.NoAimSlowMotionOnline` пропускает `PlayerSpells.SlowMo()` и перетирает `Time.timeScale = 1f`
- [ ] `C-P2-05` [P2] `VisualSync`: нет `RoomEpoch` на `CurseCast`/`Swipe`/`PlayerTrack`/`ProjectileGone`, неполная кинематика, reorder-дроп чанков и пробелы `Swipe`
- [ ] `C-P2-06` [P2] `TrinketSync` / `LookSync` / `TweakerBridge`: дропы при `Slots.Remote == null`, NRE, `LastChance` и утечка fleece
- [ ] `C-P2-07` [P2] Краевые случаи `PodiumSync` Floor 1 / Relic и `HealthPatches.IgnoreStaleWake` / `_wipedSlot`

### 5. Сессия, SaveHandoff, wire, Harmony, тесты (`S-*`)

- [x] `S-P0-01` [P0] `MpSession.Stop()` вызывает `OnStopped` при живых флагах сессии и без `try/catch` по подписчикам *(ветка `fix/scene-room-sync`)*
- [-] `S-P0-02` [P0] *(дубль `M-P0-01`)* Двухполосная гонка `ModSaves` и `SceneChange(withSave=false)` vs `SaveBegin..SaveEnd` — отслеживать через `M-P0-01`
- [ ] `S-P1-01` [P1] `DlcOwnershipPatches.MirrorHostOwnership` отбрасывает `appId` и выдаёт все 29 DLC
- [ ] `S-P1-02` [P1] Частичные сбросы в `SaveHandoff.Reset()` и `SaveHandoff.Apply()`
- [ ] `S-P1-03` [P1] `KnucklebonesSync`: глобальный перехват `BoolUtilities.RandomBool()`, 60s мёртвые циклы, нет эпохи/фичи
- [ ] `S-P1-04` [P1] Проверить очистку `ExpectedFiles` при обрыве и повторной отправке файлов редактора. Сборка блоков вынесена в [#11](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/11). В `SaveHandoff` уже проверяются порядок и остаток буфера.
- [ ] `S-P1-05` [P1] `ApiParity.OnTable` падает без `'_'` и `SaveRemap.WalkDictionary` молча теряет коллизии
- [ ] `S-P1-06` [P1] `tools/verify_patches.ps1` пропускает 8 динамических `TargetMethod(s)` классов и не ловит конфликты/приоритеты
- [ ] `S-P1-07` [P1] `tests/COTL_MP_Steam.Tests` покрывает только `COTL_MP_Steam.Core`
- [ ] `S-P2-01` [P2] `LocalUdpTransport.Close` сбрасывает полосы раньше отправки `Bye`
- [ ] `S-P2-02` [P2] `SavePatches` не блокирует `SaveMetaData` и `MakeBaseGameBackUpSave`
- [ ] `S-P2-03` [P2] `Diagnostics._nextReport` не сбрасывается в `OnStopped`
- [x] `S-P2-04` [P2] `FlightRecorder.TryComputeBounds` использует AABB `CompositeCollider2D.bounds` *(ветка `fix/scene-room-sync`)*
- [ ] `S-P2-05` [P2] `ModParity.Diff` бросает `ArgumentException` на дубликатах GUID плагинов
- [ ] `S-P2-06` [P2] `Rejoiner` запускает Steam-поллинг `FriendLobbies.FindLobby` даже в `LocalUdpTransport`
- [ ] `S-P2-07` [P2] Мелочи lifecycle и стиля: `PingSync`, `ModdedSaves`, `SessionEnd.cs:79`
- [ ] `S-P2-08` [P2] Мёртвые опкоды `MsgId` и отсутствие `HarmonyPriority`

### 6. Расширение онлайн-сессии до 3–4 игроков (`P-*`, задача пользователя)

- [x] `P-P0-04` [P0] Восстановление группы после смены сцены, ограниченное ожидание перед дверями (`fix/party-dungeon-ready`).
- [x] `P-P1-09` [P1] Имена и расцветки по сетевым слотам (`fix/party-dungeon-ready`).
- [x] `P-P0-01` [P0] Лобби Steam и транспорт допускают только 2 участников: `CreateLobby(FriendsOnly, 2)`, `MaxLinks = 1`, `CreateLobby` в `SteamLobby`, `MaxGuests = 1` в `MpSession`
- [x] `P-P0-02` [P0] Выдача слотов гостям ограничена слотом 1: `MpSession.FreeSlot()` перебирает только `1..1`, `Slots` знает только `Local`/`Remote`, `Slots.RemoteIndex` всегда 1 или 0
- [x] `P-P0-03` [P0] `Slots.EnsureRemoteSlot`/`ReleaseRemoteSlot` рассчитаны на одного удалённого игрока и вызывают `CoopManager.SpawnCoopPlayer(1, ...)` / `RemovePlayerFromMenu()` без учёта числа гостей
- [x] `P-P1-01` [P1] `PlayerSync` и `PlayerPuppet` синхронизируют позицию/анимацию только одного `Slots.Remote` (один `_puppetOwner`, один снапшот-канал); для нескольких гостей нужен канал на каждого пира
- [x] `P-P1-02` [P1] `FishingCatchSync` и патчи `Interaction_Fishing` проверяют только `Slots.Remote` (второй игрок), а при 3–4 игроках нужен любой удалённый игрок-гость
- [x] `P-P1-03` [P1] При подключении следующего гостя ContentManifest и начальный SaveHandoff уходят всей группе. Локальная песочница поддерживает одного гостя и не проверяет ретрансляцию между гостями. *(ветка `fix/scene-room-sync`)*

- [x] `R-023` Выпуск 0.2.3
- [x] `R-024` Участники проекта

- [x] `R-025` Авторство Swarm

### Приоритетные задачи в GitHub Issues

- [#6 Зависание управления после диалогов и вступления босса](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/6) — D-P0-01, D-P0-02, D-P0-03, D-P0-06
- [#7 Проверить нокаут хоста и воскрешение каждого гостя в группе](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/7) — C-P0-06
- [#8 Награды и подиумы во втором походе без перезапуска сессии](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/8) — C-P0-07, C-P1-10
- [#9 Исключить повторное применение зеркальных проклятий](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/9) — C-P0-02
- [#10 Покупка гостя у Gofernon проходит мимо сетевого обработчика](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/10) — N-P0-02
- [#11 Разделить одновременные передачи редактора по отправителям и освобождать незавершённые данные](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/11) — S-P1-04

## Новые найденные проблемы

- [x] `P-P1-05` [P1] Сбор подношений в сетевой игре *(ветка `fix/offering-fishing-position`, `1cbe412`)*
- [x] `P-P1-06` [P1] Рыбалка и получение улова гостем *(ветка `fix/offering-fishing-position`, `1cbe412`)*
- [x] `P-P1-07` [P1] Расхождение позиции второго игрока и его сетевой копии *(ветка `fix/offering-fishing-position`, `1cbe412`)*
- [x] `P-P1-08` [P1] Запуск зимнего DLC после подношения грибов у обоих игроков *(ветка `fix/offering-fishing-position`, `1cbe412`)*
- [x] `M-P1-07` [P1] Если карта у пентаграммы закрылась без обработчика отмены и перехода в другую сцену, локальный игрок оставался в `CustomAnimation`. Исправлено в `fix/pentagram-return`.
- [x] `P-P1-04` [P1] При трёх игроках `Interaction_DLCShrine.Update` выбрасывает `IndexOutOfRangeException` каждый кадр на хосте и у обоих гостей (S08). *(ветка `fix/scene-room-sync`)*

## Журнал изменений (Changelog)

> **Правило:** свежие записи добавлять **сверху**, сразу после этого шаблона.
>
> ```markdown
> ### YYYY-MM-DD — <ветка / коммит> — <автор / модель>
> - **Закрытые ID:** `M-P0-02`, ...
> - **Что изменено:** какие файлы изменены и суть принятого решения.
> - **Изменения протокола:** нет / повышен `Protocol.Version` до N (что поменялось в wire).
> - **Проверка:** какие команды/тесты/сценарии прогнаны и их результат.
> ```

### 2027-01-02 — `fix/editor-transfer` — Codex (flipflapov)
- **Прогресс** — [PR #12](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/pull/12), часть S-P1-04, [#11](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/issues/11). Осталось проверить ExpectedFiles при отмене и повторной отправке.
- **Что изменено** — EditorTransfers.cs, EditorSync.cs и EditorTransfersTests.cs. Сборка по соединению и номеру, проверка непрерывности, очистка при отключении и после 60 секунд без прогресса.
- **Изменения протокола** — нет, 52. Отправитель уже использует последовательные фрагменты в одной надёжной очереди.
- **Проверка** — Release, 130/130 xUnit, 442 статические привязки Harmony, flight_diff 13/13 и udp_chaos_proxy 2/2. CultTweaker в игре не запускался.

### 2027-01-02 — `docs/ratix-attribution` — flipflapov
- **Закрытые ID** — R-025.
- **Что изменено** — автор проекта уточнил, что подпись COTL-COOP Swarm принадлежит @Ratix1. Обновлены README.md и .mailmap без переписывания истории.
- **Изменения протокола** — нет, 52.
- **Проверка** — git check-mailmap и git shortlog объединяют 21 коммит Swarm и первый коммит Ratix1.

### 2027-01-02 — `docs/contributors` — flipflapov
- **Закрытые ID** — R-024.
- **Что изменено** — в README.md перечислены авторы коммитов main. Сохранена коллективная подпись COTL-COOP Swarm.
- **Изменения протокола** — нет, 52.
- **Проверка** — git shortlog и GitHub Contributors API, проверка ссылок на профили.

### 2027-01-02 — v0.2.3-protocol52 — flipflapov
- **Закрытые ID** — R-023.
- **Что изменено** — версия плагина и сборки в Plugin.cs, AssemblyInfo.cs и README.md. Включены исправления P-P0-04 и P-P1-09 из PR #3.
- **Изменения протокола** — нет, 52.
- **Проверка** — сборка Release, xUnit, проверка Harmony и упаковка.
- сделано by flipflapov

### 2027-01-02 — `fix/party-dungeon-ready` — Codex (funma)
- **Закрытые ID** — P-P0-04, P-P1-09.
- **Что изменено** — PlayerSync и Slots восстанавливают недостающих участников на хосте и гостях. PartyArrival, ArrivalWindow, DungeonSync и BaseRoomSync ждут свежих состояний до 12 секунд перед следующей дверью. SpawnPointResolver разделяет точки входа. PartySync, MpSession, Presence и NameTag показывают имена и цвета по слотам. Добавлены тесты, диагностика FlightRecorder, сценарий S12 и документация.
- **Изменения протокола** — нет, 52.
- **Проверка** — до исправления в Dungeon1 у хоста 2 персонажа, у гостей по 3. После исправления S12 с тремя локальными клиентами пройден до соседней комнаты. 121/121 xUnit, 442 статических патча без ошибок, flight_diff 13/13, udp_chaos_proxy 2/2. Долгое первое подключение на базе достигало лимита ожидания, вход продолжался. Отдельный софтлок в Steam не воспроизведён. В финальном прогоне 653 сравнения без расхождений. Проверка логов сначала отклонила дубликаты LaptureRegular.asset в BepInEx. Повторный аудит тех же логов прошёл с предупреждениями после устранения двойного учёта.

### 2027-01-02 — `main` (`2dfdb28`, тег `v0.2.2-protocol52`) — Antigravity (Gemini)
- **Закрытые ID:** объединённый релиз **0.2.2** (`fix/offering-fishing-position` `1cbe412`: `P-P1-05..08`; `fix/enemy-ally-puppets` `de8b6c2`: `C-P0-04`, `C-P0-05`, `C-P1-02`, `C-P1-03`; `fix/visual-mirror-pool` `fb60fb6`: `C-P0-01`).
- **Что изменено:** все три завершённые ветки влиты в `main` без конфликтов по исходному коду, синхронизирован `WIP.md`, создан и запушен тег `v0.2.2-protocol52`, опубликован GitHub Release с архивом `COTL-COOP-protocol52.zip` (`SHA-256: 54acc2d1f8911dcd936b003488096f842454190076e864af4f9fd0f5375d0943`), выполнен деплой в Steam-установку игры (`deploy_mod.ps1 -Deploy`).
- **Изменения протокола:** `Protocol.Version = 52`, версия мода `0.2.2` (из `1cbe412`).
- **Проверка:** `.\tools\deploy_mod.ps1 -Build -Package` — 0 ошибок, 0 предупреждений; xUnit `113/113`; `verify_patches.ps1` `442/442` (0 проблем); `flight_diff.py` `13/13`; `udp_chaos_proxy.py` `2/2`. На объединённом `main` в двухклиентной песочнице с 0 расхождений и 0 ошибок в логах пройдены: `S07_EnemyVisibility` (357 кадров), `S10_CoopActivities` (290 кадров), `S11_FirstSnow` (307 кадров). SHA-256 установленных в игру DLL сверены.

### 2027-01-02 — `fix/offering-fishing-position` (`1cbe412`) — Codex + Antigravity (Gemini)
- **Закрытые ID:** `P-P1-05`, `P-P1-06`, `P-P1-07`, `P-P1-08`.
- **Что изменено:**
  - **Статуи подношений (`P-P1-05`):** `ResourceChestSync`, `InteractSync`, `StructureDataSync` — `Interaction_OfferingShrine` переведён на хост-авторитетный сбор (`CollectResources` с per-peer `RoomActionSequence` и адресным `GuestActionResult`), добавлено обновление визуала `shrine.ShowItem()` при синхронизации `StructureData` на госте.
  - **Рыбалка (`P-P1-06`):** `StructurePatches`, `FishingCatchSync`, `CutsceneSync` — расширен массив `states` до 4 и ограничен цикл отмены (`LimitFishingCancel`), добавлена защита повторного `OnInteract` (`ProtectActiveCast`), `HarmonyPriority(Priority.First)` на `InventoryItem.Spawn`, fallback-поиск активной точки рыбалки на хосте и `FishingCatchSync.IsLocalFishing`, блокирующий ложный `letterbox-autofree` (через 7 с, т.к. `UIFishingOverlayController._addToActiveMenus == false`) и сброс `OnConversationEnd`/`LetterBoxHide` во время вываживания.
  - **Позиции игроков (`P-P1-07`):** `WalkableRoom`, `SnapshotSmoother`, `PlayerPuppet`, `PlayerSync`, `WalkOrderPatches` (`HubEntryWalk`), `FlightRecorder` — отключён ошибочный клэмп по водному коллайдеру `HubShore` и по строительной сетке вне подземелий (`PuppetBounds`), `PlayerPuppet` перенесён в `LateUpdate` с компенсацией половины RTT и более точными параметрами сглаживания (`snapDistance=2.25`, `followSharpness=34`), исправлено прореживание частоты отправки (`_nextSnapshot`) и порог скорости (`dt >= 0.008`), добавлен `HubEntryWalk` для `HubManager.DelayPlayerGoToAndStop` (кукла больше не убегает локально при входе в хабы), и `awaitingPlacement` в `FlightRecorder` учитывает `MMTransition.IsPlaying`/`SceneSync.HasPending`.
  - **Событие Woolhaven и первый снег (`P-P1-08`):** `WoolhavenSync`, `ProgressSync`, `CutsceneSync`, `WeatherWire` (`Core`), `DayTimeSync`, `GuestMirror` — зеркалирование первого подношения 5 грибов (`WoolhavenSync.CutsceneOp = 11`: анимация грибов, общий `CutsceneSync.OpenShared`, мгновенная отправка инвентаря/прогресса `YngyaOffering`/`RevealedBaseYngyaShrine`/`DisableYngyaShrine`, `RefreshShrine`, первый снег и SFX); исправлено знаковое кодирование `WeatherStrength` (`Dusting = -1` больше не превращается в `255` при тиках `DayTimeSync`).
  - **Тесты и инструменты:** добавлены `Protocol52Tests`, `GameplayProbe`, сценарии `S10_CoopActivities` (включая удержание вываживания 8,5 с) и `S11_FirstSnow` (с проверкой сохранения `Snowing(Dusting)`), поддержка `HarmonyTranspiler` в `verify_patches.ps1`, обновлён `README.md`.
- **Изменения протокола:** повышен `Protocol.Version` с 51 до 52, версия мода 0.2.2 (`Plugin.cs`, `AssemblyInfo.cs`, `COTL_MP_Steam.Core.csproj`). Добавлен опкод `CutsceneOp = 11` (`WoolhavenSync`) в `MsgId.Cutscene`; поле силы погоды в `MsgId.DayTime` интерпретируется как знаковый байт (`sbyte`, `Dusting = -1`).
- **Проверка:** `deploy_mod.ps1 -Build -Package` — 0 ошибок и 0 предупреждений, xUnit `107/107`, Harmony `428/428`, `flight_diff.py` `13/13`, `udp_chaos_proxy.py` `2/2`, `ExplosionPool` 100 циклов; собран `local/release/COTL-COOP-protocol52.zip`. В двух-/трёхклиентной песочнице с 0 расхождений пройдены: `S10_CoopActivities` (283/283 кадра, статуя + 8,5 с вываживание + улов + пирс), `S11_FirstSnow` (301/301 кадр, 5 грибов + `Snowing(Dusting)` + диалог + декор), `S02_BaseDoors -Chaos` (189/189 кадров, RTT 120 мс / 5% потерь), `S06_BaseResources` (321/321 кадр), `S08_PartyJoin -PartySize 3` (1119/1119 кадров, 3 игрока в допуске 0,25 ед.). В логах `S10`/`S11` 0 ошибок и предупреждений. Реальные Steam-приглашения не проверялись.

### 2027-01-02 — `fix/visual-mirror-pool` (`fb60fb6`) — Antigravity (Gemini)
- **Закрытые ID:** `C-P0-01`.
- **Что изменено:**
  - `MirroredEffectPool.cs` (`COTL_MP_Steam.Core`): добавлен реэнтерабельный call-stack scope (`EnterMirrorScope`/`ExitMirrorScope`) вместо глобального 0.5s окна и одноразовый снимок исходных флагов пула `ProjectilePoolSnapshot` (`IsProjectilesParent`, `Explosive`, `canParry`, `CanKnockBack`, `homeInOnTarget`, `temporaryHomeInOnTarget`, `angleNoiseAmplitude`) на время аренды.
  - `MirroredEffectLease.cs`, `VisualSync.cs`, `MirroredEffectPatches.cs`: удалён `VisualSync._mirroringUntil`; синхронные спавны проклятий и гостевых клонов снарядов помечаются внутри `EnterMirrorScope()`, отложенные эффекты (включая `Spell_Fireball_Swarm`) определяются по удалённому владельцу (`IsRemoteOwnedEffect` + перехваты `Projectile.Start` и `SetOwner` для `Projectile`/`Tentacle`/`MortarBomb`/`MegaSlash`/`BlastPush`/`BarrierAbility`). При `ProjectileDisabled`, `OnDisable`/`OnDestroy` (через `MirroredEffectLease`), `OnProjectileGone`, повторной активации и `OnStopped` зеркальная метка снимается и флаги `Projectile` восстанавливаются **и на Хосте, и на Госте**; `HostProjectileTick` дополнительно пропускает `Mirrored`.
  - `MirroredEffectPoolTests.cs`: добавлены xUnit-тесты на отсутствие утечки за пределы scope и 100 циклов переиспользования пула с восстановлением флагов.
- **Изменения протокола:** нет (`Protocol.Version` остаётся 51).
- **Проверка:** `.\tools\deploy_mod.ps1 -Build` (Release) — 0 ошибок, 0 предупреждений; xUnit `103/103`; `verify_patches.ps1` — `422/422` статических Harmony-патчей (0 проблем) + статическая проверка `14/14` динамических целей `MirroredEffectPatches` по `Assembly-CSharp.dll`; `flight_diff.py` `13/13`, `udp_chaos_proxy.py` `2/2`. В двухклиентной песочнице с `0` расхождений и `0` ошибок/предупреждений в логах BepInEx пройдены: `S07_EnemyVisibility` (359 сверенных кадров, 4/4 `Enemy Forest Scamp` совпали и восстановились после `HIDE_GUEST_BODY`/`RECYCLE_GUEST_ENEMY`, 8 с стабильности) и `S04_Revive` (360 сверенных кадров, 1 ревайв, `Host HP=2.0`, `Guest HP=2.0`). Реальные Steam-приглашения не проверялись.

### 2027-01-02 — `fix/enemy-ally-puppets` (`de8b6c2`) — Antigravity (Gemini)
- **Закрытые ID:** `C-P0-04`, `C-P0-05`, `C-P1-02`, `C-P1-03`.
- **Что изменено:**
  - `AllySync.cs`, `EnemySync.cs`, `EnemyPatches.cs`, `EnemyPuppetRoutinePatches.cs`: добавлен реэнтерабельный guard `_spawningDepth` вокруг `ObjectPool.Spawn`, ранняя пометка `AllySync.MarkPuppetEarly` до срабатывания `OnEnable`/`EnemySync.OnEnemyEnabled`/`AllySync.OnUnitEnabled` (убран бесконечный loop спавна), перевод заспавненного союзника из `Health.team2` в `Health.Team.PlayerTeam` через `Health.AddToTeam` с безопасным восстановлением исходной команды/флагов перед возвратом в пул и блокировка корутин союзных кукол.
  - `EnemyPatches.cs`, `EnemyPuppetPatches.cs`, `EnemySync.cs`: добавлены ранние префиксы `OnEnable` (121 подкласс `UnitObject`) до `base.OnEnable()`, подавление локального ролла модификаторов на Госте в `UnitObject.Awake`/`MiniBossController.Awake`/`DoubleMinibossController.Awake` + идемпотентный `ApplyModifierSafe`, блокировка `UnitObject.OnHit`/`OnDie` и 112 подклассовых `OnHit` на куклах, подавление `ColliderEvents` (`SetActive`/триггеры/коллизии) и `Spine.AnimationState.add_Event` для кукол.
  - `EnemyMatchRegistry.cs`, `EnemyMatchRegistryTests.cs`: `ReconcileAll` больше не воскрешает `HiddenAsOrphan`, ограничивает `pass2` радиусом `DefaultPass2MaxRadius = 18f`, требует совпадения `local.IsBoss == host.IsBoss` в `pass1`/`bossFallback`/`pass2`, а `ShouldHideOrphan` согласован с этим условием.
  - `EnemySync.cs`: `OnDied` переведён на общий `ForceKillHealth` с `BreakBlocking: true`, `Health.AttackFlags.ForceKill`, сбросом `StateMachine.State.InActive` и `IsCharmedBuffer`, нейтральным `attacker = health.gameObject`, сохранением предыдущего `HealthSync.Bypass` и откатом `value.Died = false` при `CurrentHP > 0f`.
- **Изменения протокола:** нет (`Protocol.Version` остаётся 51).
- **Проверка:** `.\tools\deploy_mod.ps1 -Build` (Release) — 0 ошибок, 0 предупреждений; xUnit `103/103` (включая 3 новых регрессионных теста `EnemyMatchRegistryTests`); `verify_patches.ps1` — `436/436` статических Harmony-патчей (0 проблем) + статическая проверка `121` динамического `OnEnable` и `112` `OnHit` по `Assembly-CSharp.dll`; `flight_diff.py` `13/13`, `udp_chaos_proxy.py` `2/2`. В двухклиентной песочнице с `0` расхождений и `0` ошибок/предупреждений в логах BepInEx пройдены: `S07_EnemyVisibility` (356 сверенных кадров, 5/5 живых `EnemyChaser`/`EnemyBat` совпали по моделям/скейлу и восстановились после `HIDE_GUEST_BODY`/`RECYCLE_GUEST_ENEMY`, 8 с стабильности) и `S03_DungeonEntry -Chaos` (264 сверенных кадра, RTT 120 мс / 5% потерь, `dropped=265`, `reordered=280`, `duplicated=91`). Реальные Steam-приглашения не проверялись.

### 2027-01-02 — `fix/pentagram-return` — Codex
- **Закрытые ID:** `M-P1-07`.
- **Что изменено:** `PentagramReturn`, `PentagramPatches` и `SceneSync` связывают выход с конкретной картой и игроком. Закрытие карты без штатной отмены запускает возврат один раз. Открытая карта, смена комнаты и переход в другую сцену защищены от запоздалого возврата. `DevBridge`, `FlightRecorder`, `InputPatches` и `run_dual_sandbox.ps1` добавляют S09 с управлением через тестовый сценарий. Обновлены `README.md`, версия `COTL_MP_Steam.Core.csproj` и тесты `PentagramReturnTests`.
- **Изменения протокола:** отсутствуют относительно `ac78ddf`. Версия мода 0.2.1, протокол 51.
- **Проверка:** исходная версия S09 воспроизвела зависание хоста в `CustomAnimation` дольше 25 секунд при закрытой карте. После исправления пройдены S09 на двух и четырёх локальных клиентах. В финальном прогоне на четырёх клиентах у каждого гостя ровно одна загрузка, при сравнении хоста с первым гостем 1733 кадра без расхождений, в конце все четыре записи показывают одинаковые координаты игроков. S03 после отмены открытых карт через DevBridge прошёл на двух клиентах, 722 сравнения без расхождений. В логе игры предупреждение о шрифте `LaptureRegular.asset`. `deploy_mod.ps1 -Build -Package` без ошибок и предупреждений, xUnit 100/100, Harmony 422/422, `flight_diff.py` 13/13 и `udp_chaos_proxy.py` 2/2. Приглашения Steam не проверялись.

### 2027-01-02 — `fix/scene-room-sync` — Codex
- **Закрытые ID:** `M-P0-01`, `M-P0-02`, `M-P0-03`, `M-P0-04`, `M-P0-05`, `M-P1-02`, `M-P1-03`, `M-P1-04`, `M-P1-05`, `S-P0-01`, `S-P2-04`, `P-P1-03`, `P-P1-04`.
- **Что изменено:** объединены изменения `30fd06c` и `e2a43cf`. `SceneHandoff`, `SceneSync`, `SaveHandoff`, `ModdedSaves`, `NetReader` связывают переход с сохранением и откладывают команды до загрузки. `DungeonSync`, `BaseRoomSync`, `RoomTransitionStateMachine`, `NetTypes`, `WalkableRoom`, `DungeonPatches`, `PuppetWorldPatches` и `WalkOrderPatches` проверяют двери, точки появления и границы, сохраняют обработчики окончания движения. `PlayerSync`, `PlayerPuppet`, `PuppetPatches`, `SnapshotSmoother` и `Slots` разделяют движение и анимации по игрокам. `MpSession`, `RemotePeer`, `ContentSync` адресуют начальную загрузку новому гостю и изолируют очистку сессии. `CoopPatches` расширяет массив анимаций святилища. `LocalUdpTransport`, `FlightRecorder`, `flight_diff.py` и `run_dual_sandbox.ps1` позволяют подключить нескольких гостей и сверить их позиции по общим часам ПК. Добавлены `Protocol51Tests`, обновлены `README.md`, `Plugin.cs`, `AssemblyInfo.cs`.
- **Изменения протокола:** `Protocol.Version` в `Protocol.cs` повышен с 50 до 51, версия мода 0.2.1. `SceneChange` передаётся по полосе 0 без `withSave`, `SaveBegin` содержит эпоху, `ModSaves` входит в поток сохранения по полосе 1. `RoomChange` передаёт признак телепорта и опциональную позицию хоста. Анимации и их ретрансляция содержат эпоху и номер снимка.
- **Проверка:** `deploy_mod.ps1 -Build -Package` без предупреждений и ошибок, xUnit 95/95, Harmony 417/417, `flight_diff.py` 13/13, `udp_chaos_proxy.py` 2/2, `ExplosionPool` 100 циклов. В локальной песочнице пройдены S02 с `-Chaos`, S03 и S08 с хостом и двумя гостями. Каждый гость загрузил мир один раз и создал ровно одну копию другого гостя. В S08 проверены координаты всех троих с допуском 0,25 после движения. Отдельно проверено завершение сессии при выходе хоста. Реальные лобби Steam и четыре одновременных игрока не проверялись.

### 2027-01-02 — `fix/explosion-pool-sync` — Codex (funma)
- **Закрытые ID** — C-P0-03.
- **Что изменено** — EffectSync.cs и ExplosionMirror.cs снимают метку копии при отключении взрыва и повторной выдаче локальному игроку. Общий путь для Explosion и LightningRingExplosion.
- **Изменения протокола** — нет, 49.
- **Проверка** — Release без ошибок и предупреждений, 411 статических патчей Harmony без замечаний, xUnit 68/68, `dotnet run --project tests/ExplosionPool` 100 циклов с имитацией пула. В игре не проверялось.

### 2027-01-02 — `feat/online-4-players` (`16a76e6`, PR #2) — Claude (LegendaryGnom)
- **Закрытые ID:** `P-P0-01`, `P-P0-02`, `P-P0-03`, `P-P1-01`, `P-P1-02`
- **Что изменено:** ветка `feat/online-4-players` (PR #2): лобби на 4, слоты 1..3 (`PartySlots`/`PartyLayout`), лимиты транспорта, `PartySync` + ретрансляция снапшотов/анимаций/треков через хоста, рыбалка от любого гостя.
- **Изменения протокола:** повышен `Protocol.Version` 49 → 50; новые `PartyRoster` (170), `PlayerSnapshotRelayed` (171), `PlayerTrackRelayed` (172), `PlayerAnimationRelayed` (173); байт слота отправителя в `PlayerSnapshot`/`PlayerAnimation`/`PlayerTrack`/`FishingCatch`.
- **Проверка:** сборка 0 ошибок, тесты 81/81, verify_patches 412/0. В игре не проверялось (нужны 3–4 клиента Steam).

### 2027-01-02 — `main` (`6531478`) — Инициализация WIP и аудита
- **Закрытые ID:** —
- **Что изменено:** добавлены `AGENTS.md`, `WIP.md` и аудит `docs/desync-audit-p49.md` (90 уникальных подтверждённых находок без предписанных решений: 24 P0, 37 P1, 29 P2; `S-P0-02` дедуплицирован с `M-P0-01`).
- **Изменения протокола:** нет (`Protocol.Version = 49`).
- **Проверка:** код мода не менялся.
