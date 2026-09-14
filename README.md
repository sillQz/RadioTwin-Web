# RadioTwin 0.21 Web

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

