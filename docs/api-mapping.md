# Соответствие инструментов MCP и Renga API

Все члены API подтверждены библиотекой типов Renga 9.3.32980 (`docs/reference/renga-typelib-9.3.32980.txt`), которая совпадает с `tlb/RengaCOMAPI.tlb` официального Renga SDK (API v2.50). Константы взяты из SDK `Renga.NET8.PluginUtility` 2.50.32903. Код моста обращается к API только через сгенерированные дескрипторы (`RengaApi.<Интерфейс>.<Член>`); тест проверяет, что ни один используемый член не устарел по документации SDK и не требует COM-структур.

Для **всех** инструментов: реализуемость через внешний COM — **да**, выполнение внутри процесса Renga — **не требуется**. COM маршалирует вызовы в поток Renga; изменения выполняются внутри `IOperation`.

## 1. Чтение

| Инструмент (метод моста) | Назначение | Интерфейсы | Методы и свойства API | Входные параметры | Результат | Ограничения API |
|---|---|---|---|---|---|---|
| `renga_get_connection_status` (`connection.status`) | доступность Renga и проекта | ROT, `IApplication` | `GetRunningObjectTable`/моникеры; `HasProject` | `connect` | `renga_running`, `connected`, `has_project`, `process_id`, `api_version`, `instances[]`, состояние моста | версия API берётся из моникера ROT |
| `renga_get_application_info` (`application.info`) | сведения о приложении | `IApplication` | `ProductName`, `VersionS`, `GetCurrentLocale`, `Visible`, `Enabled`, `HasProject`, `ConnectedToServer` | — | строки и флаги | `Version` — структура, используется `VersionS` |
| `renga_get_project_info` (`project.info`) | сведения о проекте | `IProject`, `IProjectInfo`, `IBuildingInfo`, `ISiteInfo`, `IPostalAddress` | `FilePath`, `HasFile`, `ProjectType`, `HasUnsavedChanges`, `HasActiveOperation`, `Shared`; `Code`, `Name`, `Stage`, `Description`, `UniqueIdS`; `Number`, `GetAddress` | — | объект проекта, здания, участка | — |
| `renga_get_model_summary` (`model.summary`) | сводка модели | `IModelObjectCollection`, `IModelObject`, `ILevelObject`, `ILevel` | `GetIds`, `GetById`, `ObjectTypeS`, `GetInterfaceByName`, `LevelId`, `Elevation`, `LevelName` | `count_by_level` | число объектов по типам и этажам, уровни | полный проход модели Рамка модели — `IModel.GetBoundingBox`* (vtable, не проверено) |
| `renga_get_active_selection` (`selection.get`) | выделенные объекты | `ISelection` | `GetSelectedObjects` | `limit` | id и краткие данные | — |
| `renga_get_elements` (`elements.list`) | список объектов | `IModelObjectCollection`, `IModelObject`, `ILevelObject` | `GetIds`, `GetById`, `ObjectTypeS`, `Name`, `UniqueIdS`, `LevelId` | `types`, `level_ids`, `ids`, `name_contains`, `has_level`, `offset`, `limit` (≤1000), `count_total` | `elements[]` (id, unique_id, type, name, level), `total_matched`, `has_more` | — |
| `renga_get_element_by_id` (`elements.get`) | один объект подробно | + `IObjectWithMark`, `IObjectWithMaterial`, `IObjectWithLayeredMaterial`, `IHostObject` | `GetIdFromUniqueIdS`, `Pinned`, `Mark`, … | `element_id` или `unique_id`, `include[]` | объект и разделы | — |
| `renga_get_element_properties` (`elements.properties`) | свойства | `IPropertyContainer`, `IGuidCollection`, `IProperty`, `IPropertyManager`, `IPropertyDescription` | `GetIds`, `Count`, `GetS`; `IdS`, `Name`, `Type`, `HasValue()`, `Get<Type>Value(unit)`; `GetPropertyDescription2S`, `GetEnumerationItems`, `GetExpressionS` | `element_ids` (≤200), `include_expressions` | `properties[]`: id, name, type, value_kind, value, unit, writable, expression, enum_items | признака «только чтение» нет — вычисляемые свойства распознаются по выражению |
| `renga_get_element_parameters` (`elements.parameters`) | параметры | `IParameterContainer`, `IParameter`, `IParameterDefinition` | `GetIds`, `ContainsS`, `GetS`; `IdS`, `ValueType`, `HasValue`, `IsReadOnly`, `Get<Bool/Int/Double/String>Value`; `Name`, `Text`, `GroupText`, `ParameterType`, `EnumerationItemTexts`, `ReferencedEntityTypeS` | `element_ids`, `only_with_value` | `parameters[]`: id, sdk_name, display_name, group, type, value, unit, unit_confirmed, writable | единицы параметров не документированы (кроме длины) |
| `renga_get_element_quantities` (`elements.quantities`) | количества | `IQuantityContainer`, `IQuantity` | `GetS(id)` (null — не поддерживается), `Type`, `HasValue()`, `As…(unit)`, `Name` | `element_ids`, `quantities[]`, `probe_all` | `quantities[]`: id (SDK-имя), value, unit; `quantity_source` | перечисления id нет: запрашиваются количества, документированные для типа объекта в SDK («Entity types and their quantities», 41 тип); `probe_all` — все 57 |
| `renga_get_element_materials` (`elements.materials`) | материалы объекта | `IObjectWithMaterial`, `IObjectWithLayeredMaterial`, `ILayerCollection`, `ILayer`, `IMaterialManager`, `IMaterial`, `ILayeredMaterialManager`, `ILayeredMaterial`, `IMaterialLayerCollection`, `IMaterialLayer` | `HasMaterial`, `MaterialId`, `HasLayeredMaterial`, `LayeredMaterialId`, `GetLayers`, `GetQuantities`, `GetMaterial`, `GetLayeredMaterial`, `Layers`, `BaseLayerIndex`, `Thickness`, `Density` | `element_ids` (≤100) | материал, слои, количества слоёв | `Color` и `LayeredMaterialIdGroupPair` — структуры; плотность и толщина без документированных единиц |
| `renga_get_element_geometry` (`elements.geometry`) | геометрические характеристики | `ILevelObject`, `ILevel`, `IPlacement3D`, `ITransform3D`, `IQuantity`, `IHostObject`, `IBaseline2DObject`, `IBaseline3DObject`, `ICurve2D`, `ICurve3D`, `IDataExporter`, `IExportedObject3D`, `IMesh`, `IGrid` | `LevelId`, `VerticalOffset`, `PlacementElevation`, `ElevationAboveLevel`, `Elevation`, `GetPlacement`, `IsOrthogonal`, `GetTransformFrom`, `GetElement(row, column)`, `Origin`*, `GetBaseline`, `Curve2DType`, `GetBeginPoint`*, `GetEndPoint`*, `GetLength`, `GetObjects3D`, `ModelObjectId`, `MeshCount`, `GetMesh`, `GridCount`, `GetGrid`, `VertexCount`, `GetVertexComponents`*, габаритные количества, `GetDependentObjectIds` | `element_id` или `unique_id`, `with_bounding_box`, `max_vertices` | отметки (мм), `vertical_extent`, `placement_3d`, `baseline`, `bounding_box`, габариты, зависимые объекты | `placement_3d` проверено на Renga 9.3. * — вызов со структурой через vtable (`RecordCalls`); `baseline` и `bounding_box` — `unverified` до проверки. Сетки целиком не отдаются |
| `renga_get_levels` (`levels.list`) | уровни | `IModelObject`, `ILevel` | `ObjectTypeS` = `EntityTypes.Level`, `LevelName`, `Elevation` (мм) | `count_objects` | уровни по возрастанию отметки | — |
| `renga_get_spaces` (`rooms.list`) | помещения | `IRoom`, `IQuantityContainer` | `RoomName`, `RoomNumber`, `Automatic`; `NetFloorArea`, `GrossFloorArea`, `NetVolume`… | `level_ids`, `include_quantities`, страницы | `rooms[]` | `CalculateRegion` требует `Point2D` — не используется |
| `renga_get_categories` (`types.categories`) | типы объектов, категории | `IModelObject`, `IProject.*Categories`, `IEntity` | `ObjectTypeS`; `EquipmentCategories`… | `include_catalog`, `include_mep_categories` | типы с количеством, MEP-категории | «категорий» Revit в Renga нет |
| `renga_get_object_types` (`styles.list`) | стили | `IProject.*Styles`, `IEntityCollection`, `IEntity` | 26 коллекций; `GetIds`, `GetById`, `Name`, `UniqueIdS`, `TypeIdS` | `collections[]`, `limit_per_collection` | стили по коллекциям | — |
| `renga_get_materials` (`materials.list`) | материалы проекта | `IProject.Materials`, `IProject.LayeredMaterials`, менеджеры материалов | см. выше | `include_layers`, `limit` | материалы, многослойные материалы | см. выше |
| `renga_get_project_properties` (`project.properties`) | свойства проекта | `IPropertyManager`, `I*Info.GetProperties` | `PropertyCount`, `GetPropertyIdS`, `GetPropertyNameS`, `GetPropertyTypeS`, `IsPropertyAssignedToTypeS` | `include_assignments` | `registered_properties[]` с назначением типам | назначения проверяются для типов, присутствующих в модели |
| `renga_get_model_statistics` (`model.statistics`) | статистика | как `elements.list` + `IQuantity` | — | фильтры, `group_by[]`, `sum_quantities[]` (≤10) | группы, суммы с единицами, `with_value`/`without_value` | полный проход |
| `renga_search_elements` (`elements.search`) | поиск | как выше + свойства, параметры, количества | — | фильтры, `conditions[]` (≤20), `match`, `case_sensitive`, страницы | совпадения и сравниваемые значения | имя свойства → GUID через `IPropertyManager` |
| `renga_inspect_element` (`elements.interfaces`) | диагностика интерфейсов объекта | `IModelObject` | `GetInterfaceByName` для каждого интерфейса библиотеки типов | `element_id` или `unique_id` | список поддерживаемых интерфейсов | другие члены объекта не вызываются |
| `renga_get_ports` (`mep.ports`) | инженерные порты | `IEntityWithPorts`, `IPort`, `IPortPipeParams`, `IPortDuctParams` | `Count`, `GetByIndex`, `Name`, `FlowDirection`, `PortRole`, `AvailableSystemCategories`, `HasConnectionWithRoute`, `ConnectedRouteId`, `GlobalPlacement`*, `PortConnectionParams` | `element_id` или `unique_id` | `ports[]` или `null` | * — vtable; **не проверено на живой Renga** |
| `renga_get_element_geometry` — скаты кровли | `roof_slopes` | `IRoofSlopes` | `Count`, `GetRoofEdgeShape`, `GetSlopeAngle`, `GetSlopeLevel`, `GetOverhang` | — | `edges[]` | единицы (градусы, мм) по документации; **не проверено** |

## 2. Изменение модели

Все операции: проверка `HasActiveOperation` → `IModel.Id` (GUID, vtable) → `IProject.CreateOperationWithUndo(modelId)` (vtable; как в примерах SDK, только так изменение попадает в журнал отмены) → `IOperation.Start()` → изменения → `Apply()`, при исключении `Rollback()` → `IProject.GetUndoStack(modelId).HasUndo()` → раздел `undo` в ответе. Если `CreateOperationWithUndo` недоступна — `IProject.CreateOperation()` и `recorded_in_renga_undo: false`.

| Инструмент (метод моста) | Назначение | Интерфейсы | Методы API | Входные параметры | Результат | Ограничения |
|---|---|---|---|---|---|---|
| `renga_set_element_property`, `renga_set_element_properties` (`properties.set`) | значения свойств | `IPropertyContainer`, `IProperty`, `IPropertyManager` | `ContainsS`, `GetS`, `Set<Type>Value(value[, unit])`, `ResetValue`, `GetExpressionS`, `GetEnumerationItems` | `items[]` (≤500): `element_id`, `property`, `value`/`reset`; `mode`, `dry_run`, `confirm`, `request_id` | отчёт по каждому элементу: before/after, статус | вычисляемые свойства отклоняются; атомарность через Rollback |
| `renga_update_element` (`parameters.set`) | значения параметров | `IParameterContainer`, `IParameter` | `ContainsS`, `GetS`, `IsReadOnly`, `ValueType`, `Set<Bool/Int/Double/String>Value` | `element_id`, `parameters[]` (≤50), `mode`, `dry_run` | то же | единицы параметров (кроме длины) не документированы |
| `renga_create_element` (`elements.create`) | создание объекта | `IModel`, `INewEntityArgs`, `IApplication` | `CreateNewEntityArgs`, `TypeIdS`, `HostObjectId`, `StyleId`, `CreateObject`, `HasLastError`, `LastError` | `type`, `host_object_id`, `style_id`, `dry_run` | созданный объект | **`Placement3D`/`Placement2D` — структуры: размещение по умолчанию.** Для Equipment, MechanicalEquipment, PlumbingFixture нужен стиль (документировано). Типы и требование основы — по примеру SDK `ObjectCreation`; объекты чертежей и связанные файлы (`FilePath`) не поддерживаются |
| `renga_create_element` — координаты | стена по двум точкам; точка вставки | `IApplication`, `IMath`, `IBaseline2DObject`, `ILevelObject`, `ICurve2D` | `Math`, `CreateLineSegment2D`*, `SetBaseline`, `CreatePlacement3D`*, `SetPlacement`; перечитывание: `GetBaseline`, `GetBeginPoint`*, `GetEndPoint`*, `GetTransformFrom` | `baseline {start, end}` или `placement {x, y, z, rotation_deg}` (мм, градусы) | `verification` | * — vtable; **проверено на Renga 9.3** (раздел 5.2 отчёта) |
| `renga_move_elements` (`elements.move`) | перенос на dx, dy, dz | `IBaseline2DObject`, `ICurve2D`, `IMath`, `ILevelObject`, `IPlacement3D` | прямая ось: `GetBaseline` → новые точки → `CreateLineSegment2D`* → `SetBaseline`; точка вставки: `GetPlacement` → `GetCopy` → `Move`* → `SetPlacement` | `element_ids` (≤50), `dx`, `dy`, `dz`, `dry_run`, `confirm` | план, `verification` | закреплённые (`Pinned`) отклоняются; dz для объектов с осью — через параметр смещения; **не проверено на живой Renga** |
| `renga_connect_mep_system` (`mep.connect`) | соединение двух портов | `IProject`, `IEngineeringObjectConnector`, `IPipeSystemConnectionParameters`, `IDuctSystemConnectionParameters`, `IElectricalSystemConnectionParameters` | `EngineeringObjectConnector`, `Create<Pipe/Duct/Electrical>SystemConnectionParameters`, `Put_Height*`, `Put_Offset*`, `Put_ConsiderEnclosingStructures*`, `Add*Style*`, `Create<Pipe/Duct/Electrical>SystemConnection` | `system_category`, `source`, `target` (`element_id`, `port`), настройки, `preview`, `dry_run`, `confirm` | план, созданные объекты, подключение портов | новые объекты определяются сравнением списков id до и после; откат, если ничего не создано или порт свободен; **не проверено на живой Renga** |
| `renga_set_roof_slopes` (`roof.set_slopes`) | скаты кровли | `IRoofSlopes` | `SetRoofEdgeShape`, `SetSlopeAngle`, `SetSlopeLevel`, `SetOverhang` | `element_id`, `edges[]`, `dry_run`, `confirm` | скаты до и после | у фронтона нет угла и отметки; **не проверено на живой Renga** |
| `renga_set_element_style` (`styles.assign`) | смена стиля | `IModelObject`, `IParameterContainer`, `IParameter`, `IProject`, `IEntityCollection` | `GetParameters`, `GetS(<Type>StyleId)`, `SetIntValue`; проверка по `DoorStyles`/`WindowStyles`… `GetIds`, `GetById` | `element_ids` (≤50), `style` (имя, id, `none`), `dry_run`, `confirm` | стиль до и после | 0 = «нет стиля» (документировано); **не проверено через инструмент**, ручная установка `DoorStyleId` проверена |
| `renga_create_style` (`styles.create`) | новый стиль | `IEntityCollection`, `INewEntityArgs`, `IEntity`, `IParameterContainer` | `CreateNewEntityArgs`, `Create`, `GetInterfaceByName("IParameterContainer")`, `Set*Value` (`EntityName` и др.) | `collection`, `name`, `based_on`, `parameters[]` (≤50), `dry_run`, `confirm` | новый стиль и его параметры | коллекции — по списку документации `IEntityCollection::Create`; `ElementStyles` (нужен файл) не поддерживается; **не проверено на живой Renga** |
| `renga_delete_element` (`elements.delete`) | удаление | `IModel`, `IHostObject` | `DeleteObjectById`, `GetDependentObjectIds` | `element_ids` (≤50), `dry_run` (по умолчанию true), `confirm` | удалённые id, зависимые объекты | зависимые объекты удаляются вместе с основным (документировано) |
| `renga_create_custom_property` (`properties.register`) | новое свойство проекта | `IPropertyManager`, `IPropertyDescription` | `IsPropertyRegisteredS`, `CreatePropertyDescription`, `SetEnumerationItems`, `RegisterPropertyS2`, `AssignPropertyToTypeS` | `name`, `type`, `id`, `enum_items`, `assign_to_types`, `dry_run` | план, предупреждения, статус | последовательность как в официальном `create_properties.py` |
| `renga_assign_property` (`properties.assign`) | назначение типам | `IPropertyManager` | `IsPropertyAssignedToTypeS`, `AssignPropertyToTypeS` | `property`, `types[]`, `dry_run` | статус по типам | свойство назначается **типу**, а не объекту |
| `renga_save_project` (`project.save`) | сохранение | `IProject`, `IApplication` | `HasFile`, `Save`, `HasUnsavedChanges`, `LastError` | `confirm`, `dry_run` | путь, флаги | только для проекта с файлом (без «Сохранить как») |

## 3. Экспорт и аудит

| Инструмент (метод моста) | Назначение | Интерфейсы | Методы API | Входные параметры | Результат | Ограничения |
|---|---|---|---|---|---|---|
| `renga_export_ifc` (`project.export_ifc`) | экспорт проекта в IFC средствами Renga | `IApplication`, `IIfcExportSettings`, `IProject` | `CreateIfcExportSettings`; `Version`, `ParameterMappingFilePath`, `TypeMappingFilePath`, `LayerMappingFilePath`, `ApproximateCurves`, `VoidsAsReference`, `SplitObjectsWithLayeredMaterialIntoParts`, `GeometricRepresentationWithoutCutting`; `ExportToIfc2` (0 — успех) | `file_name`, `overwrite`, файлы сопоставления (по имени), опции, `dry_run` | путь, размер, длительность, план | только IFC4 (`IfcVersion` имеет одно значение); файл — только в `RENGA_MCP_EXPORT_DIR`, сопоставления — из `RENGA_MCP_IFC_MAPPING_DIR`; модель не меняется |

Метод моста `model.snapshot` отдаёт строки с запрошенными свойствами, параметрами, количествами и сводкой материалов, постранично (до 2000 строк). На стороне сервера по ним работают:

- `renga_export_data` — CSV и JSON, inline или в файл в `RENGA_MCP_EXPORT_DIR`;
- шесть инструментов аудита — чистый движок правил (`server/src/audit`) без доступа к Renga API.

## 4. Свойства, параметры, количества: классификация

| Категория из ТЗ | Как представлена в Renga API | Где в ответе |
|---|---|---|
| Системные свойства объекта | `IModelObject`: `Id`, `UniqueIdS`, `ObjectTypeS`, `Name`, `Pinned`; `ILevelObject.LevelId`; `IObjectWithMark.Mark` | `element`, `mark`, `pinned` |
| Свойства объекта / пользовательские свойства | `IProperty` — зарегистрированы в `IPropertyManager` и назначены типу объекта | `properties[]` (`source: "property"`) |
| Параметры объекта | `IParameter` — встроенные параметры типа объекта | `parameters[]` (`source: "parameter"`) |
| Свойства стиля | параметры стиля через `IEntity.GetInterfaceByName("IParameterContainer")` | **не реализовано** в 0.2.0 (следующий шаг) |
| Свойства материала | `IMaterial` (`Name`, `Density`), материалы как `IEntity` с `IPropertyContainer` | `materials` |
| Геометрические характеристики | `ILevelObject`, габаритные количества | `geometry` |
| Вычисляемые значения | свойства с выражением (`GetExpressionS`) | `expression`, `writable: false` |
| Количества | `IQuantity` | `quantities[]` (`source: "quantity"`) |

Каждое значение содержит: идентификатор (GUID), имя (у параметров — ещё SDK-имя и отображаемый текст), тип, значение, единицу, источник и признак изменяемости.

## 5. Единицы измерения

| Величина | Внутри API | На границе MCP | Как обеспечено |
|---|---|---|---|
| Длина (свойства, количества) | задаётся аргументом | мм | `LengthUnit_Millimeters` (1) |
| Отметка (`AsElevation`) | задаётся аргументом | мм | `LengthUnit_Millimeters` |
| Площадь | задаётся аргументом | м² | `AreaUnit_Meters2` (3) |
| Объём | задаётся аргументом | м³ | `VolumeUnit_Meters3` (3) |
| Масса | задаётся аргументом | кг | `MassUnit_Kilograms` (2) |
| Угол | задаётся аргументом | градусы | `AngleUnit_Degrees` (1) |
| `ILevel.Elevation` | мм (документировано; пример SDK `ModelObjects`) | мм | без пересчёта |
| `ILevelObject.ElevationAboveLevel`, `PlacementElevation`, `VerticalOffset` | мм: пример SDK `ModelObjects` печатает `ElevationAboveLevel` в мм; по справке `ElevationAboveLevel = PlacementElevation + VerticalOffset` | мм | без пересчёта; ответ содержит проверку суммы |
| Параметр типа Length | мм (пример в документации) | мм, `unit_confirmed: true` | без пересчёта |
| Прочие параметры (углы и др.), `Thickness`, `Density`, координаты `placement_3d` | не документировано | «сырое» значение, `unit: null` / поле `*_raw` / пометка в ответе | без пересчёта |

Единицы задаются в одном месте: `bridge/src/RengaMcp.Bridge/Services/Units.cs`. Smoke-тест проверяет единицы параметров: сравнивает `WallHeight` с `NominalHeight` (мм).

## 6. Идентификаторы

| Идентификатор | Источник | Формат | Уникальность и область | Стабильность |
|---|---|---|---|---|
| `id` | `IModelObject.Id` | int | «уникален в текущем экземпляре проекта» (документация) | между сеансами **не гарантирована** — документация молчит |
| `unique_id` | `IModelObject.UniqueIdS` | GUID (нижний регистр, без скобок) | «универсальный уникальный идентификатор» | рекомендуется для внешних ссылок |
| Поиск по `unique_id` | `IModel.GetIdFromUniqueIdS` | — | — | — |
| `type_id` | `IModelObject.ObjectTypeS` | GUID | константы `EntityTypes` SDK | стабилен |
| id свойства | `IProperty.IdS` | GUID | задаётся при регистрации | стабилен (можно задать свой) |
| id параметра | `IParameter.IdS` | GUID | константы `Parameters` SDK | стабилен |
| id стиля или материала | `IEntity.Id` | int | в пределах коллекции проекта | как у объектов |

## 7. Возможности, требующие исследования (не реализованы)

| Возможность | Препятствие | Путь решения |
|---|---|---|
| Координаты размещения | `Point3D`/`Placement3D` — структуры (VT_RECORD) | **решено для чтения**: `ITransform3D.GetElement`, проверено на Renga 9.3 (дверь и окно Cottage.rnp сверены с планом и отметками) |
| Изменение размещения | `IMath.CreatePlacement3D(Point3D, Vector3D, Vector3D)`, `IPlacement3D.Move(Vector3D)` | **реализовано (0.3.0)** через vtable: `renga_create_element` (`placement`), `renga_move_elements`; не проверено на живой Renga |
| Ограничивающая рамка модели | `IModel.GetBoundingBox` → `Cube` | **реализовано (0.3.0)** через vtable: `model_bounding_box` в `renga_get_model_summary`; не проверено |
| Геометрия (сетки) | `IDataExporter.GetObjects3D` → `IGrid.GetVertexComponents` (`[out]` float) | **частично (0.3.0)**: габариты по вершинам через vtable (`with_bounding_box`); сетки целиком не отдаются |
| Параметры стилей | `IEntity.GetInterfaceByName("IParameterContainer")` (есть в официальном примере) | добавить метод моста |
| Экспорт чертежей DWG/DXF и CSV средствами Renga | `IDrawing.ExportToDwg/Dxf` (через `IProject.Drawings2`), `IProject.ExportToCsv` | добавить инструменты с ограничением каталога (IFC уже реализован) |
| Отмена изменений из MCP | `CreateOperationWithUndo` требует GUID модели | **решено (0.3.0)**: GUID передаётся через vtable; Ctrl+Z проверен на Renga 9.3 |
| Трасса по произвольным точкам, уклон трассы | `IRoute`, `IMepRouteSlope` | не реализовано; по наблюдению rnpmcp, изменение уклона может изменить контур трассы |
