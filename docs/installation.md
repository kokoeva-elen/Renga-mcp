# Установка и настройка

## 1. Требования

| Компонент | Версия | Проверка |
|---|---|---|
| Windows | 10/11 x64 | — |
| Renga | разработано по Renga Professional 9.3.32980 | `scripts\diagnose.ps1` |
| .NET Runtime | 8.x (`Microsoft.NETCore.App`); у Renga 9.3 он обычно уже установлен | `dotnet --list-runtimes` |
| .NET SDK | 8 или новее — **только для сборки из исходников** | `dotnet --list-sdks` |
| Node.js | 20 LTS или новее | `node --version` |

Ссылки: .NET 8 — <https://dotnet.microsoft.com/download/dotnet/8.0>, Node.js — <https://nodejs.org/>.

## 2. Готовая сборка или сборка из исходников

### 2.1. Готовая сборка (рекомендуется для первого запуска)

Папка `release\` содержит собранные файлы, компилировать ничего не нужно:

| Файл | Назначение |
|---|---|
| `release\server\renga-mcp-server.mjs` | MCP-сервер одним файлом, npm-зависимости встроены (esbuild) |
| `release\server\renga-mcp-smoke.mjs` | клиент smoke-теста через MCP |
| `release\bridge\RengaMcp.Bridge.dll` (+ `.runtimeconfig.json`, `.deps.json`) | мост, переносимая сборка .NET 8; запускается как `dotnet RengaMcp.Bridge.dll` |

Нужны только Node.js 20+ и .NET 8 Runtime. Скрипты `install.ps1`, `diagnose.ps1`, `smoke.ps1` используют готовую сборку автоматически, если нет локальной (`bridge\bin`, `server\dist`). Переходите к разделу 3.

Проверка моста вручную:

```powershell
dotnet release\bridge\RengaMcp.Bridge.dll --version
dotnet release\bridge\RengaMcp.Bridge.dll --selftest
```

### 2.2. Сборка из исходников

```powershell
cd "C:\path\to\renga-mcp"
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

Результат:

- `bridge\bin\RengaMcp.Bridge.exe` — мост (зависит от .NET 8 runtime);
- `server\dist\index.js` — MCP-сервер.

Сборка моста не скачивает NuGet-пакеты: `bridge\nuget.config` очищает источники. Сервер ставит зафиксированные зависимости из `package-lock.json` (`npm ci`).

## 3. Проверка окружения

```powershell
powershell -ExecutionPolicy Bypass -File scripts\diagnose.ps1
```

Отдельно проверить механизм COM, без Renga или с запущенной Renga:

```powershell
bridge\bin\RengaMcp.Bridge.exe --selftest
```

## 4. Плагин Renga

**Не требуется.** Сервер подключается к уже запущенной Renga через Running Object Table — документированный механизм внешнего доступа. Ничего не копируется в `C:\Program Files\Renga Professional\Plugins`, права администратора не нужны.

## 5. Регистрация в клиенте

### Claude Code

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -ClaudeCode [-AllowWrites] [-ExportDir C:\RengaExports] [-IfcMappingDir C:\RengaIfcMapping] [-RulesDir C:\RengaRules] [-Scope user|local|project]
```

Скрипт выполняет `claude mcp add --scope <scope> -e ... --transport stdio renga -- node <...>\server\dist\index.js` (или `node <...>\release\server\renga-mcp-server.mjs` для готовой сборки). Проверка: `claude mcp get renga` или `/mcp` внутри Claude Code. Пример проектного `.mcp.json` — `examples/mcp.project.example.json`.

### Claude Desktop

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -ClaudeDesktop [-AllowWrites] [-ExportDir C:\RengaExports] [-IfcMappingDir C:\RengaIfcMapping]
```

Скрипт добавляет сервер `renga` в `%APPDATA%\Claude\claude_desktop_config.json`, сохраняя другие серверы, и создаёт копию `*.bak-<дата>`. После этого Claude Desktop нужно **полностью закрыть** (в том числе из трея) и запустить снова. Пример — `examples/claude_desktop_config.example.json`.

### Другие MCP-клиенты

Команда запуска: `node <путь>\server\dist\index.js` или `node <путь>\release\server\renga-mcp-server.mjs`, транспорт stdio. Переменные окружения — ниже.

## 6. Переменные окружения

| Переменная | По умолчанию | Описание |
|---|---|---|
| `RENGA_MCP_BRIDGE_PATH` | первый найденный: `bridge\bin\RengaMcp.Bridge.exe`, `bridge\bin\RengaMcp.Bridge.dll`, `release\bridge\RengaMcp.Bridge.dll` | путь к мосту; для `.dll` используется `dotnet <dll>` |
| `RENGA_MCP_ALLOW_WRITES` | `0` | `1`/`true` — регистрировать инструменты изменения модели |
| `RENGA_MCP_CONFIRM_BATCH_ABOVE` | `20` | размер пакета, выше которого нужен `confirm: true` |
| `RENGA_MCP_EXPORT_DIR` | — | абсолютный каталог для `renga_export_data` с `destination: "file"` |
| `RENGA_MCP_RULES_DIR` | — | абсолютный каталог с JSON-наборами правил для `renga_run_custom_audit` |
| `RENGA_MCP_IFC_MAPPING_DIR` | — | абсолютный каталог с файлами сопоставления Renga для `renga_export_ifc` (параметры, типы, слои); в инструменте файлы указываются только по имени |
| `RENGA_MCP_IFC_EXPORT_TIMEOUT_MS` | `600000` | тайм-аут IFC-экспорта (10 минут) |
| `RENGA_MCP_JOURNAL` | `%LOCALAPPDATA%\RengaMcp\changes.jsonl` | путь журнала изменений; `off` — отключить |
| `RENGA_MCP_TIMEOUT_MS` | `60000` | тайм-аут чтения (передаётся мосту) |
| `RENGA_MCP_WRITE_TIMEOUT_MS` | `120000` | тайм-аут записи |
| `RENGA_MCP_STARTUP_TIMEOUT_MS` | `15000` | ожидание готовности моста |
| `RENGA_MCP_MAX_IN_FLIGHT` | `8` | одновременных запросов к мосту |
| `RENGA_MCP_MAX_RESULT_CHARS` | `400000` | максимальный размер результата инструмента |
| `RENGA_MCP_MAX_AUDIT_ELEMENTS` | `20000` | предел объектов для аудита и экспорта |
| `RENGA_MCP_LOG_LEVEL` | `info` | `debug` / `info` / `warn` / `error` (сервер и мост) |
| `RENGA_MCP_RENGA_PID` | — | PID нужной Renga, если запущено несколько |
| `RENGA_MCP_BUSY_RETRY_MS` | `5000` | сколько мост повторяет вызовы, отклонённые занятой Renga |
| `RENGA_MCP_MAX_PAGE_SIZE` / `RENGA_MCP_MAX_BATCH` / `RENGA_MCP_MAX_DELETE` | `1000` / `500` / `50` | пределы моста |

## 7. Проверка работы

1. Запустите Renga и откройте проект.
2. Спросите в Claude: «Проверь подключение к Renga» — сработает `renga_get_connection_status`.
3. Полная проверка: `powershell -ExecutionPolicy Bypass -File scripts\smoke.ps1`.

## 8. Обновление

1. Замените файлы проекта новой версией. Каталоги `bin`, `dist`, `node_modules` можно удалить.
2. Запустите `scripts\build.ps1` (для готовой сборки этот шаг не нужен).
3. Перезапустите клиент. Если путь к проекту не изменился, перерегистрация не нужна.

## 9. Удаление

```powershell
powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1 [-ClaudeCode] [-ClaudeDesktop] [-RemoveJournal]
```

Затем удалите папку проекта.
