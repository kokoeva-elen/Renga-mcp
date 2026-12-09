# Справочные материалы API

| Файл | Источник | Назначение |
|---|---|---|
| `renga-typelib-9.3.32980.txt` | библиотека типов (ресурс `TYPELIB`) из `C:\Program Files\Renga Professional\RengaCOMAPI.dll`, Renga 9.3.32980, разобрана `tools/tlbdump.py` | человекочитаемый список всех интерфейсов, методов, свойств, параметров и перечислений установленной версии; по нему сверяется каждый вызов в коде |
| `renga-net8-pluginutility-2.50.32903-api.txt` | `Net/Renga.NET8.PluginUtility.dll` 2.50.32903 из **Renga SDK** (API v2.50) | публичные типы утилитарной библиотеки SDK (IPlugin, источники событий, классы констант); **используется** |
| `renga-net8-pluginutility-2.45.26639-api.txt` | `Renga.NET8.PluginUtility.dll` 2.45.26639 из каталога стороннего плагина | прежний источник констант (до получения SDK); оставлен для сравнения, не используется |

Машиночитаемые версии и генератор лежат в `tools/api/` и `tools/`:

- `renga-typelib-9.3.32980.json` — библиотека типов установленной Renga. Совпадает по содержимому со всеми 210 типами `tlb/RengaCOMAPI.tlb` из Renga SDK (sha256 tlb SDK: `fc19023e…4602355c`).
- `renga-sdk-constants-2.50.32903.json` — 593 GUID-константы SDK; совпадают с заголовками `C++/Include/Renga/*.h` того же SDK. Отличия от 2.45: 28 новых типов объектов (чертёжные, IFC-связи, фильтры, стили армирования и др.) и 26 новых параметров; типов `ReinforcementStyle` и `ReinforcementUnitTemplate` в 2.50 нет (GUID второго теперь называется `ReinforcementUnitStyleTemplate`).
- `renga-sdk-docs-2.50.json` — из документации SDK: количества и параметры по типам объектов, список устаревших членов (`tools/sdk_docs_extract.py`).
- `renga-sdk-constants-2.45.26639.json` — прежний набор констант, не используется.

Значения перечислений сверены с официальным примером `RengaSoftware/SampleScripts/CreateProperties/create_properties.py`.
