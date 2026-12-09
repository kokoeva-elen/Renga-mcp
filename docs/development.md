# Руководство разработчика

## 1. Окружение

- .NET SDK 8+ (сборка моста и тестов; NuGet не нужен).
- Node.js 20+ (сервер).
- Python 3 — только для перегенерации API (`tools/`).
- Для интеграционной проверки — Windows с Renga 9.3.

Сборку и модульные тесты можно запускать и в Linux: мост собирается под `net8.0`, а все обращения к COM изолированы и помечены `[SupportedOSPlatform("windows")]`.

## 2. Команды

```bash
# мост
dotnet build bridge/src/RengaMcp.Bridge -c Release
dotnet run --project bridge/tests/RengaMcp.Bridge.Tests -c Release          # все тесты моста
dotnet run --project bridge/tests/RengaMcp.Bridge.Tests -c Release -- Write  # фильтр по имени

# сервер
cd server
npm ci
npm run build          # tsc → dist/
npm run typecheck      # src + tests без вывода файлов
npm test               # tsc → dist-test/, node --test (модульные, BridgeClient, e2e)
```

E2E-тесты сервера запускают `dotnet bridge/tests/.../RengaMcp.Bridge.Tests.dll --serve-fake`, то есть настоящий процесс моста с поддельным проектом, и собранный мост. Если сборок нет, тесты пропускаются и называют причину.

## 3. Как устроен доступ к Renga API

1. **Генерация.** `tools/gen_renga_api.py` читает три файла из `tools/api/` и пишет `bridge/src/RengaMcp.Bridge/Com/Generated/*.g.cs`:
   - `renga-typelib-9.3.32980.json` — дамп библиотеки типов; совпадает с `tlb/RengaCOMAPI.tlb` из Renga SDK (API 2.50);
   - `renga-sdk-constants-2.50.32903.json` — константы из `Net/Renga.NET8.PluginUtility.dll` SDK; совпадают с заголовками C++ SDK;
   - `renga-sdk-docs-2.50.json` — таблица «тип объекта → количества» и список устаревших членов из документации SDK.

   Сгенерированные файлы хранятся в репозитории.
2. **Дескрипторы.** `RengaApi.IProperty.GetLengthValue` — это `ComMember`: интерфейс, имя, вид вызова, число параметров, возвращаемый интерфейс, признак `LateBindingSafe` и пометка `Deprecated` (из списка устаревших членов SDK). У каждого интерфейса есть `InterfaceId` (IID). `RengaSdkConstants.QuantitiesByEntityType` — количества, документированные для каждого типа объекта.
3. **Вызов.** `IComObject.Invoke(member, args)`:
   - `ComMemberGuard` проверяет интерфейс, число аргументов и `LateBindingSafe`;
   - `DispatchComObject` выполняет `QueryInterface(IID)`, затем `IDispatch::GetIDsOfNames/Invoke` через vtable этого интерфейса (`RawDispatch`). Методы и чтение свойств вызываются с флагами `DISPATCH_METHOD | DISPATCH_PROPERTYGET` (`DispatchFlags`) — так делает `win32com` в официальных Python-примерах SDK;
   - результаты-интерфейсы оборачиваются в `DispatchComObject` с именем из дескриптора;
   - члены со структурами COM вызываются только через `IComObject.InvokeRecord` и только из белого списка `RecordCalls.Whitelist` (сигнатура задаётся `RecordShape`). `VtableInvoker` берёт слот из `ComMember.VtableSlot` (генерируется из `vtable_offset` библиотеки типов) и перед первым вызовом сверяет его с `FUNCDESC.oVft` живой Renga. Чтобы добавить член: новая запись в `Whitelist` (при новой сигнатуре — `RecordShape` и ветка в `VtableInvoker.Call`), обработчик в `FakeComObject` и тест; тест `ComLayerTests` не пропустит член со структурой вне списка;
   - все RCW учитываются в `ComScope` запроса и освобождаются по его окончании.
4. **Дополнительные интерфейсы**: `obj.QueryInterfaceByName("ILevelObject")` (через `GetInterfaceByName` у `IModelObject` и `IEntity`) возвращает `null`, если интерфейс не поддерживается.
5. **GUID-аргументы** передаются строкой через `*S`-методы в едином формате SDK: `GuidArg.Braced(g)` — в фигурных скобках, верхний регистр (пример SDK `CreateProperty.py`). Поддельная модель в тестах принимает только этот формат. Строки GUID, прочитанные из Renga, нормализуются (`NormalizeGuid`).
6. **Устаревшие члены и члены со структурами** запрещены тестом `Every_bridge_member_reference_is_late_binding_safe_and_not_deprecated`: он сканирует исходники моста и проверяет каждую ссылку `RengaApi.I….Член`.

**Нельзя:** вызывать члены по строковому имени, использовать `Type.InvokeMember` (неверный IDispatch для дополнительных интерфейсов), передавать массив в `params object[]` без приведения к `object` (C# развернёт его в несколько аргументов; тест `Register_property_follows_official_sample_sequence` это ловит).

### Перегенерация для другой версии Renga

```bash
# 1. Взять RengaCOMAPI.dll из каталога установки Renga
python3 -I tools/tlbdump.py RengaCOMAPI.dll tools/api/renga-typelib-<версия>.json docs/reference/renga-typelib-<версия>.txt
# 2. Константы из Renga SDK (Net/Renga.NET8.PluginUtility.dll)
dotnet run --project tools/sdk-constdump -- "<RengaSDK>/Net/Renga.NET8.PluginUtility.dll" tools/api/renga-sdk-constants-<версия>
# 3. Таблицы и список устаревших членов из документации SDK
python3 -I tools/sdk_docs_extract.py "<RengaSDK>/Docs" <версия API>
# 4. Обновить имена файлов в tools/gen_renga_api.py и запустить
python3 -I tools/gen_renga_api.py
dotnet build bridge/src/RengaMcp.Bridge -c Release   # ошибки компиляции = изменившиеся члены API
```

## 4. Как добавить инструмент

1. **Проверьте API** в `docs/reference/renga-typelib-*.txt`: член должен существовать и не использовать GUID или структуры (или иметь `*S`-вариант).
2. **Мост.** Добавьте метод сервиса в `bridge/src/RengaMcp.Bridge/Services/…`:
   - параметры читайте через `ctx.Params` (`GetInt`, `GetStringArray` с пределами);
   - к Renga обращайтесь через `ctx.Renga` (`RengaSession`) и дескрипторы `RengaApi`;
   - в циклах вызывайте `s.Check()` (тайм-аут);
   - единицы — только через `Units`;
   - ошибки — `BridgeException` с кодом из `ErrorCodes`;
   - изменения — только через `OperationRunner.Run` или `BatchWriter.Execute` и с поддержкой `dry_run`.
3. **Регистрация.** Зарегистрируйте метод в `Methods.cs` (`.Read(...)` или `.Write(...)`).
4. **Тесты моста.** Добавьте тест на `FakeModel`, при необходимости расширив подделку правилами API.
5. **Сервер.** В `server/src/tools/<группа>.ts` добавьте `defineTool({...})`:
   - `kind: "read" | "write" | "local"`;
   - схема zod — из `schemas/common.ts`;
   - описание с единицами и ограничениями;
   - запись — через `runWrite(...)`: идемпотентность и журнал.
6. **Тесты сервера** — в `server/tests/tools.test.ts` (сопоставление аргументов, ошибки).
7. **Документация.** Обновите `README.md` (таблица инструментов) и `docs/api-mapping.md`.

## 5. Соглашения

- TypeScript: `strict`, `noUncheckedIndexedAccess`, без `any`; зависимости зафиксированы точными версиями.
- C#: анализаторы `8.0-recommended`, `TreatWarningsAsErrors`; подавление предупреждений — только с комментарием (сейчас одно: `SYSLIB1054` для P/Invoke с COM-интерфейсами).
- stdout сервера и моста — только протокол; логи идут в stderr (`Logger`, `Log`).
- Нет пустых `catch`: каждый перехват сужен по коду ошибки и либо возвращает документированное «нет данных», либо логирует.
- Никаких заглушек и фиктивных данных в рабочем коде. Поддельная модель живёт только в тестовой сборке. Режим `--serve-fake` есть только у `RengaMcp.Bridge.Tests`.

## 6. Тестирование

| Набор | Где | Что покрывает |
|---|---|---|
| Протокол моста | `ProtocolTests` | разбор запросов, неверный JSON, версии, ограничение размера строк, запись ответов, парсер моникеров ROT, `Params` |
| Диспетчеризация | `DispatchTests` | неизвестный метод, сопоставление исключений, жёсткий и кооперативный тайм-аут, последовательное выполнение, переполнение очереди, истечение срока в очереди |
| Слой COM | `ComLayerTests` | охранник вызовов, дескрипторы, перечисления против официального примера, коды HRESULT, каталоги, единицы, формат GUID SDK, флаги IDispatch, **сканирование исходников: нет ссылок на устаревшие члены и члены со структурами** |
| Сервисы чтения | `ReadServiceTests` | фильтры и страницы, пустая модель, нет проекта, свойства с единицами, параметры, количества по таблице SDK и полным перебором, геометрия (отметки ILevelObject в мм, размещение через `ITransform3D`, распознавание соглашения матрицы), сводка, статистика, поиск, снимок, отмена, проба smoke-теста |
| Сервисы записи | `WriteServiceTests` | `dry_run`, атомарность и откат, `best_effort`, вычисляемые свойства, повторы в пакете, сброс, активная операция, пределы, параметры «только чтение», удаление с зависимыми, создание (правила примера SDK `ObjectCreation`), регистрация и назначение свойств, сохранение |
| Экспорт | `ExportServiceTests` | IFC: настройки как в примере SDK `ExportIfcDwgDxf`, файлы сопоставления, `overwrite`, проверка путей, код ошибки Renga и `LastError` |
| Хост | `HostTests` | сквозной обмен по каналам, мусор и большие строки, **точный список из 30 методов**, журнал в stderr |
| Сервер | `server/tests/*.test.ts` | протокол и конфигурация, логгер, mutex и идемпотентность, BridgeClient на скриптуемом поддельном процессе (готовность, тайм-ауты, падение, мусор, большие строки, ограничения), каталог и аннотации инструментов, валидация и сопоставление, правила записи (подтверждения, `request_id`, журнал), экспорт данных и IFC (каталоги, файлы сопоставления по имени), аудит, e2e (в том числе IFC-экспорт через настоящий процесс моста) |
| Интеграция с Renga | `scripts/smoke.ps1`, `RengaMcp.Bridge --selftest`, `RengaMcp.Bridge --smoke` (пробы `sdk_probe.*`: форматы GUID, полнота таблицы количеств, размещение) | **выполняются только на Windows с Renga** |
