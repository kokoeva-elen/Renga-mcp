# Примеры запросов к Claude

## Подключение и обзор
- «Проверь подключение к Renga» → `renga_get_connection_status`
- «Что за проект открыт? Покажи сводку модели» → `renga_get_project_info`, `renga_get_model_summary`
- «Какие этажи в модели и их отметки?» → `renga_get_levels`

## Объекты и данные
- «Покажи все двери второго этажа» → `renga_get_levels`, затем `renga_get_elements` с `types: ["Door"]` и `level_ids`
- «Что выделено в Renga? Покажи свойства, параметры и материалы» → `renga_get_active_selection`, `renga_get_element_by_id` с `include: ["properties","parameters","materials"]`
- «Какой объём бетона в стенах по этажам?» → `renga_get_model_statistics` с `types: ["Wall"]`, `group_by: ["level"]`, `sum_quantities: ["NetVolume"]`
- «Список помещений с площадями» → `renga_get_spaces`
- «Какие стили дверей есть в проекте?» → `renga_get_object_types` с `collections: ["DoorStyles"]`
- «Какие свойства зарегистрированы в проекте и каким типам назначены?» → `renga_get_project_properties`

## Поиск
- «Найди стены выше 3,5 м» → `renga_search_elements`, условие `{field:"parameter", key:"WallHeight", op:"gt", value:3500}`
- «Найди объекты без марки» → `{field:"mark", op:"empty"}`
- «Найди окна, у которых свойство "Тип остекления" не заполнено» → `{field:"property", key:"Тип остекления", op:"empty"}`

## Аудит
- «Проверь, что у стен, перекрытий и колонн заполнены свойства "Код классификатора" и "Марка"» → `renga_audit_missing_properties`
- «Есть ли повторяющиеся марки дверей?» → `renga_audit_duplicate_values` с `field: {field:"mark"}`, `types: ["Door"]`
- «Проверь коды классификатора по формату NN.NN.NN и что у одинаковых стилей одинаковый код» → `renga_audit_element_classification`
- «Найди конструкции без материала» → `renga_audit_materials`
- «Запусти набор правил из файла basic.json» → `renga_run_custom_audit` с `rules_file` (нужен `RENGA_MCP_RULES_DIR`)

## Экспорт
- «Выгрузи все стены с объёмом и маркой в CSV» → `renga_export_data` с `types: ["Wall"]`, `quantities: ["NetVolume"]`
- «Сохрани ведомость помещений в файл rooms» → `renga_export_data` с `destination: "file"`, `file_name: "rooms"` (нужен `RENGA_MCP_EXPORT_DIR`)
- «Выгрузи модель в IFC с файлом сопоставления export_attr_qto_pset.json» → `renga_export_ifc` с `file_name`, `parameter_mapping_file: "export_attr_qto_pset.json"` (нужны `RENGA_MCP_EXPORT_DIR` и `RENGA_MCP_IFC_MAPPING_DIR`); сначала можно `dry_run: true`

## Геометрия
- «На какой отметке над этажом стоит колонна 812 и где она находится?» → `renga_get_element_geometry`: отметки в мм; низ и верх от ±0.000 — `vertical_extent` (уровень + смещение по вертикали, + высота); точка вставки в плане — `placement_3d.origin` (мм от начала проекта)

## Изменения (нужен `RENGA_MCP_ALLOW_WRITES=1`)
- «Создай свойство "Статус" (перечисление: Проект, Утверждено) и назначь его стенам» → `renga_create_custom_property`
- «Поставь всем стенам 1-го этажа "Статус" = "Проект". Сначала покажи план» → `renga_search_elements` или `renga_get_elements`, затем `renga_set_element_properties` с `dry_run: true`, потом с `dry_run: false` и `confirm: true`
- «Увеличь высоту стены 123 до 3300 мм» → `renga_update_element` с `parameters: [{parameter:"WallHeight", value:3300}]`
- «Удали объекты 501, 502» → `renga_delete_element`: сначала план, в том числе зависимые объекты, затем `confirm: true`
- «Добавь дверь в стену 345» → `renga_create_element` с `type: "Door"`, `host_object_id: 345` (основа обязательна; размещение по умолчанию)
- «Сохрани проект» → `renga_save_project` с `confirm: true`

## Новое в 0.3.0 (не проверено на живой Renga)

- «Где начинается и где заканчивается выделенная стена?» → `renga_get_active_selection`, затем `renga_get_element_geometry` (`baseline`).
- «Какие габариты у выделенной двери по её 3D-геометрии?» → `renga_get_element_geometry` с `with_bounding_box: true`.
- «Какие интерфейсы API есть у выделенного объекта?» → `renga_inspect_element`.
- «Создай на этаже 1 стену от (0; 0) до (6000; 0)» → `renga_create_element` с `baseline` (сначала `dry_run`; нужна включённая запись).
- «Сдвинь выделенные колонны на 500 мм по X» → `renga_move_elements` с `dx: 500` (сначала план, затем `confirm: true`).

## Порты, инженерные соединения, кровли (не проверено на живой Renga)

- «Какие порты у выделенной раковины и какие из них свободны?» → `renga_get_active_selection`, затем `renga_get_ports`.
- «Подключи раковину к водонагревателю холодной водой на высоте 300 мм» → `renga_get_ports` у обоих объектов, затем `renga_connect_mep_system` с `system_category: "DomesticColdWater"`: сначала `dry_run`, затем `preview: true` (Renga строит и откатывает), затем `dry_run: false`, `confirm: true`.
- «Сделай у кровли фронтон по второму ребру, остальные скаты 30°» → `renga_get_element_geometry` (`roof_slopes`, `baseline`), затем `renga_set_roof_slopes` (сначала `dry_run`).
