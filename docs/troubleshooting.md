# Диагностика и коды ошибок

Начните с `scripts\diagnose.ps1`, затем запустите `bridge\bin\RengaMcp.Bridge.exe --selftest` (готовая сборка: `dotnet release\bridge\RengaMcp.Bridge.dll --selftest`).

## Где смотреть журналы

| Журнал | Путь |
|---|---|
| MCP-сервер и мост (stderr) в Claude Desktop | `%APPDATA%\Claude\logs\mcp-server-renga.log`, общий `mcp.log` |
| Claude Code | `/mcp` и вывод `claude --debug` |
| Журнал изменений модели | `%LOCALAPPDATA%\RengaMcp\changes.jsonl` |
| Журнал Renga (загрузка плагинов, ошибки приложения) | `%LOCALAPPDATA%\Renga Software\Renga\AecApp.log` |

Подробный вывод включается переменной `RENGA_MCP_LOG_LEVEL=debug`.

## Коды ошибок

| Код | Причина | Что делать |
|---|---|---|
| `RENGA_NOT_RUNNING` | Renga не найдена в Running Object Table | Запустите Renga. Если она запущена «от имени администратора», а клиент — без, COM-доступ между ними невозможен: запускайте оба на одном уровне прав |
| `NO_PROJECT` | в Renga не открыт проект | откройте проект |
| `RENGA_BUSY` | Renga отклоняет вызовы: открыто модальное окно, идёт команда или долгий расчёт | закройте диалоги, завершите команду; увеличьте `RENGA_MCP_BUSY_RETRY_MS` |
| `RENGA_DISCONNECTED` | Renga закрыта или упала во время работы | запустите Renga снова — сервер переподключится сам |
| `OPERATION_IN_PROGRESS` | в Renga активна операция редактирования (пользователь редактирует объект) | завершите редактирование (Enter/Esc) и повторите |
| `PLATFORM_NOT_SUPPORTED` | мост запущен не в Windows | COM API Renga доступен только в Windows |
| `BRIDGE_UNAVAILABLE` | мост не собран, не найден или упал на старте | `scripts\build.ps1`; проверьте `RENGA_MCP_BRIDGE_PATH` и наличие .NET 8 runtime (`dotnet --list-runtimes`) |
| `BRIDGE_BUSY` | очередь запросов заполнена | подождите и повторите |
| `TIMEOUT` | Renga не ответила вовремя | сузьте запрос (фильтры, `limit`) или увеличьте `RENGA_MCP_TIMEOUT_MS`. **Для записи:** изменение могло примениться — проверьте модель, прежде чем повторять |
| `API_MISMATCH` | установленная версия Renga не содержит члена API | версия Renga отличается от 9.3; сообщите версию (`renga_get_application_info`) |
| `COM_ERROR` | Renga вернула ошибку | смотрите `details.hresult` и `details.com_message` |
| `NOT_FOUND` | объекта, свойства или параметра нет | проверьте id (`id` действует только в текущем сеансе проекта) или используйте `unique_id` |
| `READ_ONLY` | параметр только для чтения или свойство вычисляется выражением | изменяйте исходные данные выражения |
| `TYPE_MISMATCH` | тип значения не соответствует типу свойства или параметра | смотрите `type`/`value_kind` в `renga_get_element_properties` |
| `INVALID_ARGUMENT` | ошибка в аргументах (неизвестный тип объекта, значение вне перечисления и т. п.) | в `details.suggestions` есть варианты |
| `LIMIT_EXCEEDED` | слишком большой результат или пакет | постраничный вывод, фильтры, разбиение пакета |
| `WRITES_DISABLED` | изменение модели выключено | `RENGA_MCP_ALLOW_WRITES=1` (например, `scripts\install.ps1 -AllowWrites`) |
| `CONFIRMATION_REQUIRED` | удаление, сохранение или большой пакет без `confirm: true` | сначала `dry_run`, затем повтор с `confirm: true` |
| `DUPLICATE_REQUEST` | повтор `request_id` | для нового изменения используйте новый `request_id` |
| `EXPORT_NOT_CONFIGURED` | экспорт в файл без `RENGA_MCP_EXPORT_DIR` или файл сопоставления IFC без `RENGA_MCP_IFC_MAPPING_DIR` | задайте каталоги (`scripts\install.ps1 -ExportDir … -IfcMappingDir …`) или используйте `destination: "inline"` |
| `OPERATION_FAILED` | Renga не выполнила действие: сохранение, IFC-экспорт, создание объекта | смотрите `details.last_error` (текст `IApplication.LastError`) и `details.result_code` |
| `NOT_SUPPORTED` | возможность недоступна через API или в этой версии (например, создание объектов чертежа или связанных файлов) | см. `details` и раздел «Ограничения API» в README |

## Типичные ситуации

**Инструменты Renga не появляются в Claude Desktop.** Перезапустите Claude Desktop полностью. Проверьте, что JSON конфигурации корректен и пути абсолютные. Посмотрите `mcp-server-renga.log`. Для проверки запустите сервер вручную: `node server\dist\index.js` — он должен молча ждать ввода, без вывода в stdout.

**Подключено, но «нет проекта».** Возможно, запущено несколько Renga: смотрите `instances` в `renga_get_connection_status` и задайте `RENGA_MCP_RENGA_PID`.

**Самотест: `raw_idispatch` FAIL.** На компьютере отключён компонент `Scripting.Dictionary` (scrrun.dll) — это не критично для Renga. Смотрите следующие проверки самотеста.

**Самотест: `additional_interface_call` FAIL.** Вызовы дополнительных интерфейсов (`ILevelObject` и др.) не работают — пришлите вывод самотеста разработчику.

**IFC-экспорт прерывается по тайм-ауту.** Экспорт большой модели занимает минуты; предел задаёт `RENGA_MCP_IFC_EXPORT_TIMEOUT_MS` (по умолчанию 10 минут). Пока идёт экспорт, другие запросы к Renga ждут.

**`placement_3d.status` = `unverified`.** Renga вернула матрицу в раскладке, которая на Renga 9.3 не встречалась. Координаты не используйте и пришлите вывод `scripts\smoke.ps1` (шаг `sdk_probe.geometry_and_placement`).

**Z точки вставки не совпадает с низом объекта.** Так и должно быть: `placement_3d.origin.z` не включает «Смещение по вертикали». Низ и верх объекта от ±0.000 — в `vertical_extent`.

**Самотест: `record_call` FAIL.** Не работает вызов со структурами COM через vtable. Код `API_MISMATCH` — слот метода в установленной Renga отличается от библиотеки типов, по которой собран мост (другая версия Renga); код `COM_ERROR` — ошибка упаковки структуры. Остальные инструменты работают; не будут доступны ось (`baseline`), габариты по сетке, рамка модели, создание по координатам и перенос. Пришлите вывод самотеста.

**`bounding_box` долго считается.** Габариты по сетке читаются по одной вершине за вызов. Уменьшите `max_vertices` или не запрашивайте `with_bounding_box` для больших объектов. Статус `truncated` значит, что прочитана только часть вершин.

**Медленно на большой модели.** Каждый вызов межпроцессный. Используйте фильтры по типам и этажам, `count_total: false`, меньший `limit`; для аудита задавайте `types`.

**После закрытия клиента Renga «занята».** При принудительном завершении моста посреди записи операция в Renga может остаться незавершённой. Нажмите Esc или отмените действие в Renga. Это известное ограничение, см. `final-report.md`.
