# Architecture Overview — Renga MCP Server

Структура документа повторяет шаблон проекта (`architecture.md`). Документ живой: обновляйте его вместе с кодом.

## 0. Архитектурное решение

### Сравнение вариантов

| Критерий | 1. Внешний COM (выбран) | 2. Плагин Renga + IPC |
|---|---|---|
| Официальная поддержка | ✅ документировано: ROT, `GetActiveObject`, локальный сервер | ✅ документировано: `IPlugin`, `.rndesc` |
| Покрытие API | весь API (тот же COM) | весь API |
| Выполнение в главном потоке Renga | обеспечивает COM: вызовы маршалируются в STA Renga | механизм диспетчеризации из фонового IPC-потока **не документирован** (нужен скрытый оконный трюк или события UI) |
| Установка | без прав администратора, в Renga ничего не ставится | запись в `C:\Program Files\Renga\Plugins` (права администратора), перезапуск Renga |
| Отказоустойчивость | падение моста не роняет Renga; мост перезапускается | ошибка плагина может уронить Renga вместе с моделью пользователя |
| Производительность | каждый вызов межпроцессный (~десятки мкс – мс) | вызовы внутри процесса, быстро |
| События (выделение и др.) | требуют приёма обратных вызовов | проще |
| Сборка | чистый .NET SDK, офлайн | interop-сборка из TLB (MSBuild из Visual Studio) |

**Вывод.** Для MVP выбран вариант 1: он официален, безопаснее для пользователя и проще в установке, а ТЗ просит не усложнять архитектуру без необходимости. Его минус — производительность — компенсируется постраничным выводом, фильтрацией на стороне моста и одним проходом на запрос. Слой сервисов моста работает с абстракцией `IComObject` и не зависит от способа доступа. Если понадобится скорость или события, тот же слой можно перенести внутрь плагина (см. раздел 9).

### Ключевые технические решения

1. **Мост — отдельный процесс, связь через stdin/stdout** (NDJSON). Сеть не используется, дочерний процесс доступен только родителю. Отдельный процесс изолирует COM: зависший вызов не блокирует MCP-сервер, мост можно перезапустить.
2. **Один STA-поток выполняет все вызовы Renga** — последовательно. Это даёт и корректную модель потоков COM, и защиту от одновременных изменений модели. На этом потоке зарегистрирован `IOleMessageFilter`: вызовы, отклонённые занятой Renga, повторяются до `RENGA_MCP_BUSY_RETRY_MS`.
3. **Позднее связывание через IDispatch конкретного интерфейса** (`RawDispatch`): `QueryInterface(IID)` → `GetIDsOfNames`/`Invoke` через vtable этого dual-интерфейса. Это доступ того же рода, что в официальных Python-примерах, но корректный для дополнительных интерфейсов: в .NET общий RCW направил бы вызов в `IDispatch` основного интерфейса.
4. **Вызовы со структурами COM — через vtable, по белому списку** (`Com/RecordCalls.cs`, `Com/VtableInvoker.cs`, с 0.3.0). Члены, принимающие или возвращающие `Point2D`, `Point3D`, `Vector3D`, `Cube` или `[out]`-скаляры, через IDispatch из .NET не вызвать. Для 15 членов (ось кривой, начало/оси размещения, `IPlacement3D.Move`, `IModel.GetBoundingBox`, `IGrid.GetVertexComponents`, `IMath.CreateLineSegment2D`, `IMath.CreatePlacement3D`) мост вызывает функцию прямо по слоту vtable dual-интерфейса. Слот берётся из библиотеки типов (`ComMember.VtableSlot`); перед первым вызовом он сверяется с живой информацией о типах (`IDispatch::GetTypeInfo` → vtable-половина → `FUNCDESC.oVft`), при расхождении вызов запрещается (`API_MISMATCH`). Renga работает в другом процессе, поэтому структуры упаковывает стандартный маршалер COM по зарегистрированной библиотеке типов. То, что Renga принимает структуры при раннем связывании, видно по открытому проекту renga_ai (comtypes).
5. **Имена API сгенерированы из библиотеки типов установленной Renga**, которая совпадает с `tlb/RengaCOMAPI.tlb` из Renga SDK (API v2.50), а константы — из SDK 2.50. Опечатка в имени не компилируется. Члены с GUID и структурами, а также устаревшие по документации SDK, помечены; тест по исходникам запрещает их использование. GUID передаются в формате примеров SDK.
6. **Единицы — в одном месте** (`Units.cs`), значения пересчитывает сама Renga по явному аргументу единицы.
7. **Аудит отделён от доступа к API**: мост отдаёт снимок (`model.snapshot`), правила — чистые функции TypeScript.

## 1. Project Structure

```
renga-mcp/
├── README.md                     # обзор и быстрый старт (RU)
├── docs/                         # architecture, sdk-analysis, api-mapping, installation, troubleshooting, security, development, final-report
│   └── reference/                # дамп библиотеки типов Renga 9.3 и API утилитарной библиотеки SDK
├── server/                       # MCP-сервер (TypeScript, Node.js ≥ 20)
│   ├── src/
│   │   ├── index.ts              # точка входа: stdio-транспорт, корректное завершение
│   │   ├── server.ts             # создание McpServer, регистрация инструментов, инструкции
│   │   ├── config/               # конфигурация из переменных окружения
│   │   ├── bridge/               # BridgeClient (процесс моста, протокол, тайм-ауты), protocol.ts
│   │   ├── tools/                # framework.ts (общий запуск, ошибки, запись), read/write/export/audit
│   │   ├── schemas/              # общие схемы zod (id, фильтры, условия, dry_run)
│   │   ├── audit/                # движок правил аудита (без доступа к Renga)
│   │   ├── export/               # формирование CSV и JSON
│   │   ├── errors/               # коды ошибок и подсказки
│   │   ├── logging/              # логгер в stderr, журнал изменений
│   │   └── util/                 # mutex, идемпотентность
│   ├── tests/                    # node:test — модульные, BridgeClient на поддельном процессе, e2e
│   └── scripts/                  # smoke.mjs (smoke-тест через MCP против живой Renga), bundle.mjs (сборка release/server)
├── bridge/                       # мост к Renga (C#/.NET 8, без NuGet)
│   ├── src/RengaMcp.Bridge/
│   │   ├── Program.cs            # режимы: сервис (по умолчанию), --smoke, --selftest, --version
│   │   ├── Methods.cs            # фиксированный список методов моста
│   │   ├── Protocol/             # разбор запросов, ограничение размера строк, запись ответов
│   │   ├── Dispatch/             # StaWorker (STA-поток, очередь), Dispatcher (тайм-ауты), RequestContext
│   │   ├── Connection/           # ROT, GetActiveObject, IOleMessageFilter, переподключение
│   │   ├── Com/                  # IComObject, RawDispatch, DispatchComObject, ComScope, Records/RecordCalls/VtableInvoker (структуры через vtable); Generated/ — из TLB и SDK
│   │   ├── Services/             # чтение и запись: элементы, свойства, параметры, материалы, структура, проект
│   │   ├── Models/               # DTO результатов
│   │   ├── Errors/               # коды ошибок, сопоставление HRESULT
│   │   └── Logging/              # журнал в stderr
│   └── tests/RengaMcp.Bridge.Tests/  # 90 тестов на поддельной объектной модели; режим --serve-fake для e2e
├── tools/                        # tlbdump.py, gen_renga_api.py, sdk-constdump (генерация API из артефактов Renga)
├── scripts/                      # build.ps1, install.ps1, uninstall.ps1, diagnose.ps1, smoke.ps1
├── release/                      # готовая сборка: server/renga-mcp-server.mjs, server/renga-mcp-smoke.mjs (esbuild), bridge/RengaMcp.Bridge.dll
└── examples/                     # конфигурации клиентов, пример набора правил аудита, примеры запросов
```

Каталог `plugin/` из исходного плана не создан: плагин не нужен (раздел 0).

## 2. High-Level System Diagram

```
[Пользователь] ⇄ [Claude Code / Claude Desktop]
                     │ MCP JSON-RPC (stdio)
                     ▼
            [renga-mcp-server, Node.js]
             ├─ валидация (zod), подтверждения, идемпотентность
             ├─ журнал изменений (JSONL)
             ├─ аудит / экспорт (по снимку модели)
             │ NDJSON v1 по каналам дочернего процесса (нет сети)
             ▼
            [RengaMcp.Bridge.exe, .NET 8]
             ├─ очередь → один STA-поток, тайм-ауты, IOleMessageFilter
             ├─ сервисы (только разрешённые операции)
             │ COM вне процесса: ROT → IApplication → … (IDispatch по IID)
             ▼
            [Renga.exe с открытым проектом]
```

### Поток запроса

1. Клиент вызывает `tools/call`. Сервер проверяет аргументы по схеме zod и правила записи: включена ли запись, есть ли `confirm`, не повторяется ли `request_id`.
2. `BridgeClient` при необходимости запускает мост, ждёт событие `ready`, отправляет `{v,id,method,params,timeout_ms}` и ставит жёсткий тайм-аут (`timeout + 3 с`).
3. Мост проверяет запрос (формат, размер ≤ 1 МиБ, известный метод) и ставит его в очередь (до 16) STA-потока. Ответ — ровно один: результат, ошибка или `TIMEOUT`.
4. На STA-потоке создаются `RequestContext` и `ComScope`. Сервис обращается к Renga через `IComObject`; по завершении все полученные RCW освобождаются.
5. Сервер оформляет результат как `structuredContent` и дублирует его JSON-текстом. Ошибки возвращаются с `isError: true`, кодом, подсказкой и деталями.

### Протокол моста (v1)

```
→ {"v":1,"id":"7","method":"elements.list","params":{"types":["Wall"]},"timeout_ms":60000}
← {"v":1,"id":"7","ok":true,"result":{...},"meta":{"duration_ms":42}}
← {"v":1,"id":"7","ok":false,"error":{"code":"NOT_FOUND","message":"...","details":{...}}}
← {"v":1,"event":"ready","bridge_version":"0.2.0","platform_supported":true,"pid":1234}   (один раз при старте)
```

Поля в snake_case, UTF-8 без экранирования кириллицы. Ограничения: запрос ≤ 1 МиБ, ответ ≤ 16 МиБ (иначе `LIMIT_EXCEEDED`), id ≤ 64 символа, имя метода проверяется регулярным выражением. Методы моста: `system.ping`, `connection.status`, `application.info`, `project.info`, `project.properties`, `model.summary`, `model.statistics`, `model.snapshot`, `selection.get`, `elements.list/get/search/properties/parameters/quantities/materials/geometry`, `levels.list`, `rooms.list`, `types.categories`, `styles.list`, `materials.list`; запись — `properties.set/register/assign`, `parameters.set`, `elements.create/delete`, `project.save`.

## 3. Core Components

### 3.1. MCP-сервер (`server/`)

- **Назначение:** реализация MCP (stdio) и 44 инструментов: схемы, единый формат ответов и ошибок, правила безопасности записи, аудит, экспорт.
- **Технологии:** TypeScript 5.9 (strict, `noUncheckedIndexedAccess`), Node.js ≥ 20, `@modelcontextprotocol/sdk` 1.32.1 (`registerTool`), `zod` 4.6.7. Других зависимостей нет.
- **Важное:** в stdout пишет только транспорт MCP; все логи идут в stderr. Инструменты записи регистрируются, только если `RENGA_MCP_ALLOW_WRITES=1`.

### 3.2. Мост (`bridge/`)

- **Назначение:** единственный компонент, обращающийся к Renga.
- **Технологии:** C# 12, .NET 8, встроенный COM interop Windows, `unsafe` только в `RawDispatch.cs`; анализаторы `8.0-recommended`, предупреждения считаются ошибками; NuGet не используется.
- **Режимы:** сервис (по умолчанию), `--smoke [--launch] [--project PATH] [--keep-open]`, `--selftest`, `--version`.

### 3.3. Модель ошибок

| Источник | Пример | Код |
|---|---|---|
| Renga не запущена | ROT пуст | `RENGA_NOT_RUNNING` |
| Нет проекта | `HasProject() == false` | `NO_PROJECT` |
| Renga занята (модальное окно) | `RPC_E_CALL_REJECTED` после повторов | `RENGA_BUSY` |
| Renga закрыта или упала | `RPC_S_SERVER_UNAVAILABLE`, `RPC_E_DISCONNECTED` | `RENGA_DISCONNECTED` (соединение сбрасывается, следующий запрос переподключается) |
| Идёт операция пользователя | `HasActiveOperation()` | `OPERATION_IN_PROGRESS` |
| Член API отсутствует | `DISP_E_UNKNOWNNAME` | `API_MISMATCH` |
| Неверный тип значения | проверка или `DISP_E_TYPEMISMATCH` | `TYPE_MISMATCH` |
| Превышено время | тайм-аут запроса | `TIMEOUT` (для записи: «изменение могло примениться») |
| Мост недоступен или упал | старт или выход процесса | `BRIDGE_UNAVAILABLE` |

Полный список кодов — `server/src/errors/codes.ts` и `docs/troubleshooting.md`.

## 4. Data Stores

| Хранилище | Тип | Назначение |
|---|---|---|
| Модель Renga | внешний процесс | единственный источник данных; сервер ничего не кэширует между запросами — данные всегда актуальны |
| Журнал изменений | JSONL, `%LOCALAPPDATA%\RengaMcp\changes.jsonl` (ротация при 20 МБ) | аудит применённых изменений со значениями до и после |
| Кэш идемпотентности | память процесса сервера (500 ключей, 6 ч) | защита от повторного применения `request_id` |
| Кэш DISPID | память моста | (IID, имя) → DISPID, экономит вызов `GetIDsOfNames` |

## 5. External Integrations / APIs

| Сервис | Назначение | Метод интеграции |
|---|---|---|
| Renga COM API 9.3 | чтение и изменение модели | COM вне процесса (ROT / `GetActiveObject`), IDispatch по IID |
| MCP-клиенты | Claude Code, Claude Desktop | MCP по stdio |

## 6. Deployment & Infrastructure

- Локальная установка на рабочую станцию Windows, где запущена Renga. Облака и сети нет.
- Сборка — `scripts/build.ps1`, регистрация — `scripts/install.ps1`. Плагин в Renga и права администратора не нужны.
- Мониторинг — stderr (журналы MCP клиента, например `%APPDATA%\Claude\logs\mcp-server-renga.log`) и журнал изменений.

## 7. Security Considerations

Подробно — в `docs/security.md`. Кратко: по умолчанию только чтение; разрешён фиксированный список операций без выполнения кода; сетевых портов нет; ограничены размеры сообщений и пакетов; удаление и сохранение требуют `confirm`; запись файлов возможна только в настроенный каталог; регулярные выражения пользователя ограничены.

## 8. Development & Testing Environment

- Руководство разработчика — `docs/development.md`.
- Тесты без Renga: 106 тестов моста (поддельная объектная модель, проверяющая правила API: операции, единицы, интерфейсы, формат GUID SDK) и 84 теста сервера (`node:test`), включая e2e: MCP-клиент → сервер → настоящий процесс моста с поддельным проектом.
- С Renga: `scripts/smoke.ps1` (мост и MCP, с пробами недокументированного поведения `sdk_probe.*`) и `RengaMcp.Bridge --selftest`.

## 9. Future Considerations / Roadmap

- Проверить на живой Renga вызовы со структурами (самотест `record_call`, smoke `sdk_probe.records`), затем запись: создание по координатам и перенос, Ctrl+Z.
- Поворот существующих объектов (`IPlacement3D.Rotate`: единицы угла не документированы — сначала проба), выгрузка сетки в OBJ/glTF, `IUndoStack`.
- Параметры и свойства стилей, экспорт чертежей в DWG/DXF и CSV средствами Renga, `outputSchema` для ключевых инструментов.
- Режим плагина (тот же слой сервисов внутри Renga) для больших моделей и событий выделения.

## 10. Project Identification

- Project Name: Renga MCP Server (`renga-mcp-server` 0.3.0, `RengaMcp.Bridge` 0.3.0)
- Repository URL: локальный проект (не опубликован)
- Primary Contact/Team: —
- Date of Last Update: 2026-10-17

## 11. Glossary / Acronyms

- **MCP** — Model Context Protocol.
- **ROT** — Running Object Table, таблица запущенных COM-объектов Windows.
- **STA** — однопоточная модель COM (single-threaded apartment).
- **RCW** — runtime callable wrapper, обёртка .NET над COM-объектом.
- **IDispatch / DISPID** — интерфейс позднего связывания COM и идентификатор члена в нём.
- **Dual-интерфейс** — интерфейс, доступный и через vtable, и через IDispatch.
- **Свойство (Renga)** — пользовательский атрибут, зарегистрированный в проекте и назначенный типу объекта (`IProperty`).
- **Параметр (Renga)** — встроенный атрибут объекта (`IParameter`), например `WallHeight`.
- **Количество (Renga)** — вычисляемая величина (`IQuantity`), например `NetVolume`.
- **Стиль (Renga)** — аналог типа семейства Revit.
- **IOperation** — механизм изменения модели Renga (Start → Apply/Rollback).
