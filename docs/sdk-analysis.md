# Исследование Renga, SDK и референсного проекта

Дата исследования: 2026-10-14; сверка с Renga SDK: 2026-10-17. Документ фиксирует, что прочитано и проверено, а что **недоступно или не подтверждено**.

## 1. Источники и их доступность

| Источник | Статус | Что использовано |
|---|---|---|
| <https://help.rengabim.com/api/> | ✅ доступен (API v2.50) | Обзор и общие принципы; how-to: ROT, local server, dynamic languages, implement a plugin, properties, parameters, quantities, selection, create/delete objects, project operations; справка по `IModelObject`, `IOperation`, `IProperty`, `IParameter`, `ILevelObject`, `ILevel`, `IMaterialLayer` |
| <https://rengabim.com/sdk/> | ❌ страница была недоступна при разработке | SDK получен от пользователя (папка `RengaSDK`, раздел 3) |
| **Renga SDK** (локальная копия, API v2.50) | ✅ изучен 2026-10-17 | `tlb/RengaCOMAPI.tlb`; `Net/Renga.NET8.PluginUtility.dll` 2.50.32903; `C++/Include/Renga/*.h`; документация `Docs/` (руководства how-to, таблицы «тип объекта → параметры/количества», список устаревших членов, справка по интерфейсам); примеры C# (29), C++ (23), Python (2) |
| <https://github.com/RengaSoftware> | ✅ | `ModelExplorer` (официальный C++-плагин, MIT): чтение параметров, свойств, количеств, материалов и уровней, `IOperation`. `SampleScripts` (Python): `create_properties.py`, `export_topic_drawings.py` — внешний доступ через `win32com` |
| <https://github.com/LuDattilo/revit-mcp-server> | ✅ (лицензия MIT) | Архитектура (раздел 9). Код не копировался |
| <https://modelcontextprotocol.io/specification/2025-11-25/server/tools> | ✅ | Определение инструментов, `structuredContent`, `outputSchema`, `isError`, аннотации |
| `@modelcontextprotocol/sdk` 1.32.1 (npm) | ✅ | Изучены типы `McpServer.registerTool`, `StdioServerTransport`, проверка входных данных и `structuredContent` |
| Microsoft Learn (COM interop, IOleMessageFilter, GetActiveObject) | ✅ | Встроенный COM interop в .NET 5+ (только Windows), `IOleMessageFilter` для `RPC_E_CALL_REJECTED`. `Marshal.GetActiveObject` отсутствует в .NET 5+ — вместо него P/Invoke |

## 2. Установленная Renga

| Факт | Значение | Как установлено |
|---|---|---|
| Продукт | Renga Professional | `C:\Program Files\Renga Professional` |
| Версия | **9.3.32980.0** | ресурс версии `RengaCOMAPI.dll` |
| Среда .NET | .NET 8 + WindowsDesktop 8 | `runtimeconfig.json` установки |
| Плагины | BCFier (.NET), BimClassifier, LuchRender (.NET8), ModelExplorerPlugin (C++), PMManager, RengaBri4ka, RengaPack, SelectMaster и др. | каталог `Plugins` |
| COM-регистрация | ProgID `Renga.Application.1` → CLSID `{C94A380A-02F2-427B-8FD3-7D6572E16556}`, `LocalServer32`, TypeLib `{0EC5D324-8B9F-4D30-84ED-AB711618D1C1}` | ресурс `REGISTRY` в `RengaCOMAPI.dll` |

## 3. SDK: что найдено и как использовано

### 3.1. Renga SDK (API v2.50) — основной источник с 2026-10-17

| Что проверено | Результат |
|---|---|
| `tlb/RengaCOMAPI.tlb` против библиотеки типов из установленного `RengaCOMAPI.dll` 9.3.32980 | **совпадают** по всем 210 типам (тот же разбор `tools/tlbdump.py`). Все дескрипторы моста подтверждены официальным SDK |
| `Net/Renga.NET8.PluginUtility.dll` | версия **2.50.32903** (до этого использовалась 2.45.26639 из каталога плагина LuchRender). 593 константы вместо 541: +28 типов объектов, +26 параметров; типов `ReinforcementStyle` и `ReinforcementUnitTemplate` в 2.50 нет. Значения общих констант не изменились. Мост перегенерирован на 2.50 |
| `C++/Include/Renga/*.h` | все константы (`EntityTypes`, `Parameters`, `Quantities`, категории, `MeshTypes`, `ProfileIds`) **совпадают** с .NET-библиотекой 2.50 |
| `Docs/deprecated.html` | 11 устаревших членов, 1 интерфейс, 1 перечисление. Мост **не использует ни один** (проверяется тестом по исходникам) |
| `Docs/group___entity_type_by_quantities.html` | количества для 41 типа объектов (до 20 на тип) — теперь мост запрашивает только их вместо перебора всех 57 |
| Руководства how-to (ROT, локальный сервер, динамические языки, свойства, параметры, количества, создание и удаление, экспорт IFC/DWG) и примеры | сверены с реализацией, см. раздел 7 |

### 3.2. Артефакты установленной Renga (использовались до получения SDK)

| Артефакт | Содержимое | Использование |
|---|---|---|
| `RengaCOMAPI.dll` → ресурс `TYPELIB` (формат MSFT, 142 КБ) | LIBID `0ec5d324-…`; 146 dispatch-интерфейсов (141 интерфейс API + 5 интерфейсов событий), 42 перечисления, 19 структур, coclass `Application` | Разобран собственным парсером `tools/tlbdump.py` → `tools/api/renga-typelib-9.3.32980.json`, текстовый дамп — `docs/reference/renga-typelib-9.3.32980.txt` |
| `Renga.NET8.PluginUtility.dll` 2.45.26639 (из `Plugins\LuchRender`) | `IPlugin`, `ActionEventSource`, `SelectionEventSource`, классы констант `EntityTypes` (118), `Parameters` (269), `Quantities` (57), `SystemCategories` и др. — всего 541 GUID | прежний источник констант; **заменён** версией 2.50.32903 из SDK |
| `Renga.NET.PluginUtility.dll` 2.44 (из `Plugins\BCFier`) | те же 541 константа | сверка |
| `Interop.Renga.dll` в плагинах | interop-сборки, сгенерированные сторонними авторами | **не используются** (сторонний артефакт) |

**Проверка парсера библиотеки типов.** Значения `PropertyType`, полученные парсером (Double=1, String=2, …, Volume=11), совпали с таблицей из официального скрипта `create_properties.py`. GUID типа `Room` совпал с GUID в официальном `properties.json`.

**Генерация кода.** `tools/gen_renga_api.py` создаёт:

- `RengaApi.g.cs` — 994 дескриптора членов 141 интерфейса: имя, вид вызова (метод / propget / propput), число параметров, возвращаемый интерфейс, IID. 172 члена помечены как недоступные для позднего связывания (GUID или структуры), 13 — как устаревшие по документации SDK.
- `RengaEnums.g.cs` — 42 перечисления.
- `RengaConstants.g.cs` — константы SDK 2.50 и таблица `QuantitiesByEntityType`.

Код моста обращается к API **только** через эти дескрипторы: несуществующее имя не скомпилируется.

## 4. Механизм плагинов (документирован, в проекте не используется)

- Плагин — DLL (C++) или .NET-сборка плюс файл описания `.rndesc` в `[Renga]\Plugins\<Имя>\<Имя>.rndesc`.
- Теги `.rndesc`: `Name`, `Version`, `Copyright`, `RequiredAPIVersion`, `PluginFilename`, `Vendor` (обязательны) и `PluginType` (`net`, `net8`, `cpp`).
- .NET-плагин реализует `Renga.IPlugin` (`bool Initialize(string pluginFolder)`, `void Stop()`) и создаёт `new Renga.Application()`; ссылается на `RengaCOMAPI.tlb` с `Embed interop types = False` и на `Renga.NET8.PluginUtility.dll`.
- Плагины загружаются при старте Renga и выгружаются при выходе. Журнал загрузки — `%LOCALAPPDATA%\Renga Software\Renga\AecApp.log`.
- Путь установки ищется в реестре: `HKLM\…\Uninstall\{AD5DA106-F1CF-453A-9E44-510164E2F932}` (Professional), `{5129DC7E-FC1E-45DD-B9C9-82940798C85E}` (Standard), значение `InstallLocation`.

## 5. Внешний доступ через COM (используется)

- Каждая запущенная Renga регистрирует `IApplication` в Running Object Table под двумя моникерами: `!Renga Application, ver: <API>, pid: <PID>` и `!{C94A380A-…}`. Освобождение ссылки Renga не закрывает.
- `GetActiveObject("Renga.Application.1")` возвращает первый найденный экземпляр. В .NET 5+ это делается через P/Invoke `oleaut32!GetActiveObject`.
- Локальный сервер: `CoCreateInstance(CLSCTX_LOCAL_SERVER)` запускает **невидимую** Renga (документировано); видимость включается через `Visible`, закрытие — `Quit()`. Один экземпляр `Application` на процесс.
- Python-примеры Renga используют позднее связывание (`win32com.client.Dispatch`).
- Для динамических языков есть `GetInterfaceByName()` (у `IModelObject` и `IEntity`) и строковые варианты методов с суффиксом `S` (`GetS`, `ObjectTypeS`, `RegisterPropertyS2`…). Методы со структурами (UDT) из динамических языков могут не работать — для этого есть альтернативы.

## 6. Ключевые интерфейсы (подтверждены библиотекой типов 9.3)

| Интерфейс | Члены, используемые мостом |
|---|---|
| `IApplication` | `HasProject`, `Project`, `Selection`, `VersionS`, `ProductName`, `GetCurrentLocale`, `Visible`, `Enabled`, `ConnectedToServer`, `LastError`, `HasLastError`, `OpenProject`, `CloseProject`, `Quit` |
| `IProject` | `FilePath`, `HasFile`, `Model`, `PropertyManager`, `MaterialManager`, `LayeredMaterialManager`, `ProjectType`, `HasUnsavedChanges`, `Save`, `CreateOperation`, `HasActiveOperation`, `Shared`, `ProjectInfo`, `BuildingInfo`, `SiteInfo`, `Materials`, `LayeredMaterials`, коллекции стилей (`DoorStyles`, `WindowStyles`, …, 26 шт.) и категорий (10 шт.) |
| `IModel` | `GetObjects`, `GetIdFromUniqueIdS`, `CreateNewEntityArgs`, `CreateObject`, `DeleteObjectById` |
| `IModelObjectCollection` | `GetIds`, `GetById`, `Count` |
| `IModelObject` | `Id`, `UniqueIdS`, `ObjectTypeS`, `Name`, `GetProperties`, `GetParameters`, `GetQuantities`, `GetInterfaceByName`, `Pinned` |
| Дополнительные интерфейсы объекта | `ILevelObject` (`LevelId`, `VerticalOffset`, `PlacementElevation`, `ElevationAboveLevel`), `ILevel` (`Elevation` в мм, `LevelName`), `IRoom` (`RoomName`, `RoomNumber`, `Automatic`), `IObjectWithMark` (`Mark`), `IObjectWithMaterial` (`MaterialId`, `HasMaterial`), `IObjectWithLayeredMaterial` (`LayeredMaterialId`, `HasLayeredMaterial`, `GetLayers`), `IHostObject` (`GetDependentObjectIds`) |
| `IPropertyContainer` / `IProperty` | `GetIds`, `ContainsS`, `GetS`; `IdS`, `Name`, `Type`, `HasValue()`, типизированные Get/Set с единицами, `ResetValue` |
| `IPropertyManager` | `PropertyCount`, `GetPropertyIdS`, `GetPropertyNameS`, `GetPropertyTypeS`, `IsPropertyRegisteredS`, `IsPropertyAssignedToTypeS`, `AssignPropertyToTypeS`, `CreatePropertyDescription`, `RegisterPropertyS2`, `GetPropertyDescription2S`, `GetExpressionS` |
| `IParameterContainer` / `IParameter` / `IParameterDefinition` | `GetIds`, `ContainsS`, `GetS`; `IdS`, `ValueType`, `HasValue` (свойство!), `IsReadOnly`, Get/Set Bool/Int/Double/String; `Name`, `Text`, `GroupText`, `ParameterType`, `EnumerationItemTexts`, `ReferencedEntityTypeS` |
| `IQuantityContainer` / `IQuantity` | `GetS` (null — не поддерживается); `Type`, `HasValue()`, `AsCount/AsLength/AsArea/AsVolume/AsMass/AsAngle/AsElevation(unit)`, `Name` |
| `IOperation` | `Start`, `Apply`, `Rollback` |
| `IEntityCollection` / `IEntity` | `GetIds`, `GetById`, `Count`; `Id`, `Name`, `UniqueIdS`, `TypeIdS`, `GetInterfaceByName` |
| `IMaterialManager` / `IMaterial` | `GetMaterial(id)`; `Id`, `Name`, `Density` |
| `ILayeredMaterialManager` / `ILayeredMaterial` / `IMaterialLayer` | `GetLayeredMaterial(id)`; `Name`, `Layers`, `BaseLayerIndex`; `Id`, `Thickness`, `Material` |
| `ISelection` | `GetSelectedObjects` |

**Особенность:** `HasValue` — метод у `IProperty` и `IQuantity`, но свойство (propget) у `IParameter`. Дескрипторы это различают, а тест закрепляет.

## 7. Важные находки, повлиявшие на реализацию

1. **DISPID зависят от интерфейса.** В библиотеке типов `ILevelObject.LevelId` и `IModelObject.ObjectType` имеют одинаковый DISPID = 1. В .NET один объект COM представлен одной обёрткой RCW, а `Type.InvokeMember` идёт через `IDispatch` по умолчанию, то есть через основной интерфейс. Поэтому члены дополнительных интерфейсов через `InvokeMember` недоступны. Решение — `Com/RawDispatch.cs`: `QueryInterface(IID)` нужного dual-интерфейса и вызовы `IDispatch::GetIDsOfNames/Invoke` через его собственную vtable.
2. **`dotnet build` не поддерживает `COMReference`** (нужен MSBuild из Visual Studio). Поэтому interop-сборка не используется, а мост собирается чистым .NET SDK офлайн.
3. **Передача GUID и структур через IDispatch** из .NET без interop-сборки невозможна. Используются строковые `*S`-методы. Функции, требующие `Placement3D`, `Cube` и т. п., не реализованы.
4. **Формат строковых GUID** взят из официальных примеров: id свойств и параметров — без фигурных скобок (`GetS("3B7FDF99-…")`, `RegisterPropertyS2`); типы объектов в `AssignPropertyToTypeS` — в фигурных скобках, верхний регистр.
5. **Одновременно может быть активна только одна операция** (документация `IOperation`) — перед записью мост проверяет `HasActiveOperation`.
6. Охранник вызовов в тестах поймал ошибку C#: `string[]`, переданный в `params object[]`, разворачивался в несколько аргументов. Исправлено и покрыто тестом.

### 7.1. Сверка с Renga SDK 2.50 (2026-10-17)

| Находка в SDK | Что изменено в мосте |
|---|---|
| Руководство «динамические языки» и пример `CreateProperty.py` передают **все** GUID в `*S`-методы в фигурных скобках и верхнем регистре (`RegisterPropertyS`, `AssignPropertyToTypeS`, `GetS`) и сравнивают `ObjectTypeS` с такой строкой | Единый формат SDK для всех GUID-аргументов (раньше id передавались без скобок, по старому SampleScripts). Прочитанные GUID нормализуются. Smoke-проба `sdk_probe.guid_format` проверит на живой Renga, какие формы принимает `GetS` |
| Пример C++ «obtain quantities» читает `IQuantity.HasValue` как свойство, а в библиотеке типов это `[func]` | Методы и чтение свойств вызываются с флагами `DISPATCH_METHOD \| DISPATCH_PROPERTYGET`, как в `win32com` (Python-примеры SDK); такое расхождение не ломает вызов |
| Пример `ModelObjects` печатает `ILevelObject.ElevationAboveLevel` в **мм**; справка `ILevelObject`: «отметка объекта = отметка размещения + вертикальное смещение» | `vertical_offset_mm`, `placement_elevation_mm`, `elevation_above_level_mm` вместо «сырых» значений; ответ содержит проверку суммы |
| `IPlacement3D.GetTransformFrom()` → `ITransform3D` (4×4) с `GetElement(row, column)` → double — без структур | Чтение начала координат и осей размещения (`placement_3d`; порядок элементов в SDK не описан, на Renga 9.3 подтверждено: перенос в последней строке, Z без смещения по вертикали) |
| Пример `ObjectCreation`: типы, требующие объект-основу (двери, окна, проёмы, отверстия, воздуховоды, трубы, MEP-аксессуары и фитинги, электрооборудование); список создаваемых типов; `LastError` после неудачи | Проверка основы до вызова Renga; создание только типов из примера (без объектов чертежей и связанных файлов, которым нужен `FilePath`); `last_error` в ошибке |
| Руководство «экспорт IFC/DWG» и внешний пример `ExportIfcDwgDxf`: `IApplication.CreateIfcExportSettings` → `IIfcExportSettings` → `IProject.ExportToIfc2`; `ExportToIfc` устарел | Новый инструмент `renga_export_ifc` (IFC4, файлы сопоставления параметров, типов и слоёв, опции экспорта) |
| Список устаревших членов (`IModel.CreateOperation`, `IProject.ExportToIfc`, `*StyleManager`, `Drawings` и др.) | Тест сканирует исходники моста: ни одной ссылки на устаревший член |
| Таблица «тип объекта → количества» | Количества объекта запрашиваются по таблице (до 20 вызовов вместо 57); `probe_all: true` — полный перебор; smoke-проба `sdk_probe.quantity_table` сравнит оба способа на живой модели |
| Внешние примеры собираются через `COMFileReference` (MSBuild Visual Studio, .NET Framework 4.8) | Подтверждает выбор позднего связывания: чистый .NET SDK не строит interop-сборку |
| Документированные единицы параметров: только длина (`WallHeight + 1000` — «на 1 метр», `PipeOutsideDiameter + 100`) | Без изменений: единицы остальных параметров (углы и др.) по-прежнему не подтверждены |

## 8. Перечень реализуемых возможностей

| Возможность | Через внешний COM | Статус |
|---|---|---|
| Чтение проекта, объектов, уровней, помещений, свойств, параметров, количеств, материалов, стилей, выделения | да | реализовано |
| Изменение свойств и параметров, регистрация и назначение свойств, создание и удаление объектов, сохранение | да | реализовано (создание — без координат) |
| Координаты размещения объекта | да: `ILevelObject.GetPlacement` → `IPlacement3D.GetTransformFrom` → `ITransform3D.GetElement` | **реализовано и проверено на Renga 9.3** (чтение) |
| Рамки и сетки (`IModel.GetBoundingBox`, `IExportedObject3D`/`IGrid`) | да, через структуры COM | **реализовано в 0.3.0** вызовами через vtable (рамка модели, габариты объекта по вершинам); не проверено на живой Renga |
| Ось линейных объектов, создание по координатам, перенос (`ICurve2D.GetBeginPoint`, `IMath.CreateLineSegment2D`, `IMath.CreatePlacement3D`, `IPlacement3D.Move`) | да, через структуры COM; способ создания стены — как в открытом проекте renga_ai | **реализовано в 0.3.0** через vtable; создание проверено на Renga 9.3, перенос — нет |
| Порты и инженерные соединения (`IEntityWithPorts`, `IPort`, `IEngineeringObjectConnector`) | да; подход — как в открытом проекте rnpmcp | **реализовано** (`renga_get_ports`, `renga_connect_mep_system`); не проверено на живой Renga |
| Скаты кровли (`IRoofSlopes`) | да | **реализовано** (`renga_set_roof_slopes`, `roof_slopes`); не проверено на живой Renga |
| Цвет материала (`IMaterial.Color` — структура) | то же | не реализовано |
| Отмена через `CreateOperationWithUndo` (параметр GUID) | то же | **реализовано** через vtable; Ctrl+Z проверен на Renga 9.3 |
| Экспорт IFC средствами Renga (`ExportToIfc2` + `IIfcExportSettings`) | да | **реализовано** (`renga_export_ifc`) |
| Экспорт чертежей в DWG/DXF (`IDrawing.ExportToDwg/Dxf`), CSV (`IProject.ExportToCsv`) | да | не реализовано (следующий шаг) |
| События (выделение, закрытие проекта) | требуют обратных вызовов | не реализовано |
| Изменение размещения (`ILevelObject.SetPlacement`) | да, через `IPlacement3D.Move`; запрещено для дверей, окон, проёмов, помещений, точек трасс, ограждений по объектам, арматуры и объектов с зависимыми | **реализовано** (`renga_move_elements`); запрет для окон и дверей подтверждён на Renga 9.3 |

## 9. Референсный проект `revit-mcp-server`

| Аспект | В референсе | Решение для Renga |
|---|---|---|
| Архитектура | MCP-сервер TS ↔ TCP `localhost:8080` (JSON-RPC 2.0) ↔ плагин Revit ↔ набор команд | Мост — дочерний процесс по stdio; плагин не нужен (внешний COM официален) |
| Определение инструментов | устаревший `server.tool(...)`, по файлу на инструмент, 139 инструментов | `registerTool` (актуальный API), декларативные определения, общий обработчик, 36 инструментов |
| Передача команд | `ExternalEvent` в главный поток Revit | COM сам маршалирует вызовы в STA-поток Renga; мост держит один STA-поток |
| Ошибки | текст `isError` | коды ошибок, подсказки, `structuredContent.error`, детали |
| Подключение | мьютекс + повторы с паузой | очередь на одном потоке, `IOleMessageFilter` для занятой Renga, перезапуск моста при зависании |
| Безопасность | `send_code_to_revit` (выполнение произвольного кода), открытый TCP-порт | **отказ** от выполнения кода и от сетевых портов |
| Тесты | тесты команд под Revit | тесты без Renga (поддельная объектная модель с правилами API) + e2e через настоящий процесс моста |
| Лицензия | MIT | код не копировался, заимствованы только идеи |

**Различия объектных моделей Revit и Renga, учтённые явно**

| Revit | Renga |
|---|---|
| `ElementId` (long), `UniqueId` | `IModelObject.Id` (int, уникален в экземпляре проекта), `UniqueIdS` (GUID) |
| Категории (`BuiltInCategory`) | Типы объектов (`ObjectType`, константы `EntityTypes`); у MEP-оборудования — сущности категорий |
| Типы семейств | Стили (`DoorStyles`, `BeamStyles`…), на них ссылаются параметры `*StyleId` |
| Параметры экземпляра и типа | Параметры (`IParameter`, встроенные) и свойства (`IProperty`, пользовательские, назначаются **типам объектов**) |
| `Transaction` | `IOperation` (Start/Apply/Rollback) |
| Внутренние единицы — футы | Свойства и количества читаются с явной единицей; параметры — «сырые» значения |
