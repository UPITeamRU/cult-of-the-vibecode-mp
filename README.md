# COTL-COOP

Мод для совместной игры в Cult of the Lamb по сети: хост и до трёх гостей (2–4 игрока). Версия этой ветки **0.2.1**, сетевой протокол **51**. Проект основан на восстановленном из DLL коде COTL MP Steam 0.1.0 (InfernoDragon0).

У всех игроков должны совпадать версии игры, COTL_API и обеих DLL мода. Сборки с протоколами 49 и 50 несовместимы с этой версией.

## Скачивание

Для протокола 51 соберите `local/release/COTL-COOP-protocol51.zip` командой `./tools/deploy_mod.ps1 -Build -Package`. Сборка `COTL-COOP-protocol50.zip` в [Releases](https://github.com/UPITeamRU/cult-of-the-vibecode-mp/releases) относится к версии 0.2.0.

## Начало работы

```powershell
git clone --branch fix/scene-room-sync https://github.com/UPITeamRU/cult-of-the-vibecode-mp.git
cd cult-of-the-vibecode-mp
dotnet test tests/COTL_MP_Steam.Tests/COTL_MP_Steam.Tests.csproj -c Release
```

Для тестов ядра достаточно .NET SDK 10. Они проверяют сетевую логику без запуска игры. Для сборки плагина понадобятся библиотеки из вашей установки игры и модов.

| Каталог | Содержимое |
| --- | --- |
| `src/COTL_MP_Steam.Core` | Сопоставление объектов, синхронизация состояния и обработка сетевых задержек |
| `src/COTL_MP_Steam` | Плагин BepInEx, патчи Harmony, сетевые сообщения и интерфейс |
| `tests/COTL_MP_Steam.Tests` | Тесты xUnit и имитация сетевых сбоев |
| `tools` | Скрипты сборки, проверки и локальной отладки |

## Установка

1. Закройте игру и сохраните копию старой папки мода вне `BepInEx/plugins`.
2. Распакуйте `COTL-COOP-protocol51.zip` из `local/release/` в `BepInEx/plugins`. Внутри `COTL_MP_Steam` должны оказаться `COTL_MP_Steam.dll`, `COTL_MP_Steam.Core.dll` и `Assets/Localization/English.language`. Проверьте, что в других подпапках plugins нет второй копии мода.
3. Хост загружает базу и открывает лобби. Гости подключаются из главного меню. В информации о сборке должен отображаться протокол 51.

Число игроков задаёт хост: `[Multiplayer] MaxPlayers` в `BepInEx/config/InfernoDragon0.cotl.COTL_MP_Steam.cfg` — 2, 3 или 4 (по умолчанию 4; ключ появляется после первого запуска).

В разделе `[Gameplay]` настроек мода флаги `GuestCanTriggerDoors` и `GuestCanUseBaseMenus` разрешают гостю запрашивать переходы и пользоваться поддерживаемыми меню. По умолчанию оба включены. Часть сюжетных решений остаётся у хоста. Запись диагностических трасс включается через `[Diagnostics] FlightRecorder = true`.

## Сборка и проверка

Сборка проверена под Windows с .NET SDK 10, Cult of the Lamb 1.5.26.1060, BepInEx 5.4.23.6 и COTL_API 0.3.4. Проект ищет `COTL_API.dll` в `BepInEx/plugins/io.github.xhayper.COTL_API`. Если игра установлена в другой библиотеке Steam, передайте путь к её папке через `-GameDir`.

Для упаковки скопируйте папку `Assets` из оригинального COTL MP Steam в `COTL_MP_Steam/Assets` в корне проекта. Скрипт также может взять `Assets/Localization/English.language` из установленного плагина. Игровые DLL, ресурсы и готовые архивы в репозиторий не входят. Без локализации можно запустить `./tools/deploy_mod.ps1 -Build` без параметра `-Package`.

```powershell
./tools/deploy_mod.ps1 -Build -Package
python -I tools/flight_diff.py --self-test
python -I tools/udp_chaos_proxy.py --self-test
```

Команда сборки запускает тесты ядра, проверяет статические патчи Harmony по метаданным DLL и создаёт архив. Установка в Steam выполняется отдельно через `-Deploy`. Параметр `-Status` сверяет файлы, `-Restore` восстанавливает исходную DLL из `backup/COTL_MP_Steam_orig`.

## Несколько клиентов на одном ПК

Обычные сценарии запускают две копии игры с локальным UDP. В `S08_PartyJoin` к хосту по очереди подключаются два или три гостя. У каждой копии свой каталог сохранений и логов в `local/sandbox/`. Для подготовки без запуска доступен `-PrepareOnly`. В песочнице есть ссылки на игровые ресурсы, их содержимое нельзя редактировать.

```powershell
./tools/run_dual_sandbox.ps1 -Scenario S01_HandshakeAndBaseSync
./tools/run_dual_sandbox.ps1 -Scenario S02_BaseDoors -Chaos
./tools/run_dual_sandbox.ps1 -Scenario S03_DungeonEntry
./tools/run_dual_sandbox.ps1 -Scenario S04_Revive
./tools/run_dual_sandbox.ps1 -Scenario S06_BaseResources
./tools/run_dual_sandbox.ps1 -Scenario S07_EnemyVisibility
./tools/run_dual_sandbox.ps1 -Scenario S08_PartyJoin -PartySize 3 -TimeoutSeconds 300
```

| Сценарий | Что проверяется |
| --- | --- |
| S00_MainMenu | Запуск обоих клиентов до главного меню и перенаправление хранилища |
| S01_HandshakeAndBaseSync | Передача мира, два игрока на базе, локальное управление и синхронизация движения гостя |
| S02_BaseDoors | Хост входит в зал дверей, гость инициирует обратный переход |
| S03_DungeonEntry | Вход в первое подземелье и переход в соседнюю комнату |
| S04_Revive | Принудительный нокаут гостя в первой комнате, воскрешение хостом и сверка здоровья |
| S05_CultReturn | Покупка улучшения и проверка прогресса после возврата на базу |
| S06_BaseResources | Временная лесопилка, повторный сбор семи брёвен, трава, благословение, романтика и позиции последователя |
| S07_EnemyVisibility | Отключение рендерера и возврат врага в пул у гостя, затем сверка числа живых врагов и видимых моделей в течение восьми секунд |
| S08_PartyJoin | Последовательный вход гостей, одна начальная загрузка на гостя и сверка координат каждого игрока на всех клиентах. По умолчанию три игрока, для четырёх укажите `-PartySize 4`. Параметр `-Chaos` доступен только для двух игроков. |

По умолчанию создаётся временный мир быстрого старта. Для S03 и S04 в нём заранее открыта первая дверь похода. Тест вызывает игровые обработчики дверей программно. Для собственного тестового мира используются `-SaveFixtureDir` и `-SaveSlot`. Параметр `-Chaos` добавляет задержку, потери, дубли и перестановки пакетов. Локальные прогоны не проверяют приглашения Steam и прохождение кампании.

## Совместная разработка

Перед новой задачей обновите `main` и создайте ветку. Например, для работы над синхронизацией боссов можно использовать такие команды.

```powershell
git switch main
git pull --ff-only
git switch -c fix/boss-sync
```

После проверки закоммитьте изменённые исходники, выполните `git push -u origin HEAD` и откройте pull request в `main`. В описании укажите, кто был хостом, что сделал гость и как воспроизвести проблему. Перед публикацией фрагментов журналов удалите имена игроков, идентификаторы Steam и личные пути.
