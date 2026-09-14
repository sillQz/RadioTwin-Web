# RadioTwin 0.21.1 Web

RadioTwin — единое инженерное рабочее пространство для системной модели, электрической схемы, PCB, RF/СВЧ-анализа, мультифизики и автоматической 3D-сборки электронного устройства.

После публикации приложение открывается прямо в браузере:

**https://sillqz.github.io/RadioTwin-Web/**

![Автоматическая 3D-сборка RadioTwin](docs/screenshots/assembly-3d.png)

## Что работает в браузере

- системный цифровой двойник и сценарии отказов;
- редактор электрической схемы и проверка ERC;
- PCB-редактор, слои, цепи, трассировка и DRC;
- автоматическое создание параметрических 3D-моделей всех установленных компонентов;
- корпус, механические объекты, проверка габаритов и 3D-сцена;
- внутренние RF, FEA и мультифизические расчёты;
- открытие и сохранение проекта через браузерный диалог файлов.

Браузер выполняет вычисления локально через WebAssembly. Внешние исполняемые ядра `ngspice`, CAM/DFM и прямой TCP/SCPI-доступ требуют настольной версии или отдельного серверного шлюза; интерфейс явно сообщает об этом вместо попытки запустить недоступный процесс.

## Исправлено в 0.21.1

- браузер использует нативные файловые диалоги, когда они доступны, и резервный механизм на остальных платформах;
- тип проекта передаётся браузеру как `application/json`;
- отмена или ошибка файлового диалога больше не приводит к необработанному исключению интерфейса.

## Автоматическая публикация

Workflow [`.github/workflows/deploy-pages.yml`](.github/workflows/deploy-pages.yml) собирает WebAssembly и публикует каталог `wwwroot` в GitHub Pages после каждого push в ветку `main`. В настройках репозитория откройте **Settings → Pages** и выберите **GitHub Actions**, если GitHub не включил этот источник после первого запуска workflow.

## Локальная сборка

Требуются .NET 10 SDK и workload WebAssembly:

```powershell
dotnet workload install wasm-tools
dotnet restore src/RadioTwin.Browser/RadioTwin.Browser.csproj
dotnet publish src/RadioTwin.Browser/RadioTwin.Browser.csproj -c Release -o artifacts/site
python -m http.server 8080 --directory artifacts/site/wwwroot
```

Затем откройте `http://localhost:8080/`. На Windows для сборки WebAssembly лучше использовать каталог с латинскими символами в полном пути: некоторые версии Emscripten некорректно обрабатывают кириллицу.

Настольная версия собирается отдельно:

```powershell
dotnet build src/RadioTwin.Avalonia/RadioTwin.Avalonia.csproj -c Release
```

## Структура

- `src/RadioTwin` — модели и инженерные сервисы;
- `src/RadioTwin.Core` — общее ядро;
- `src/RadioTwin.Avalonia` — общий интерфейс desktop/web;
- `src/RadioTwin.Browser` — WebAssembly-хост;
- `docs/screenshots` — проверенные снимки браузерной сборки.
