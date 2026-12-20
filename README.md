# RadioTwin 0.22.0 Web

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

Браузер выполняет вычисления локально через WebAssembly. Внешние исполняемые ядра `ngspice`, CAM/DFM и raw TCP недоступны браузеру по его модели безопасности. Для реального SCPI-стенда в репозитории есть локальный HTTP-шлюз; настольная версия может подключаться к прибору напрямую.

## Новое в 0.22.0

- выводы символов и соединительные линии корректно поворачиваются вместе с компонентом схемы;
- дорожки PCB хранят привязку к footprint/pad и следуют за площадкой при перемещении и повороте компонента;
- DRC выдаёт ошибку для оторванного якоря и разрыва ранее разведённой цепи;
- системная модель синхронизируется со схемой, а адресные сценарии отказа и перегрева применяются к выбранному компоненту;
- RF-анализ получает частоту и мощность из системной модели, геометрию трассы и stackup — из PCB;
- испытательный стенд поддерживает TCP/SCPI в desktop, HTTP-шлюз в web, настраиваемые команды прибора, CSV и экспорт протокола;
- добавлены автоматические регрессионные проверки геометрии, PCB-привязок, системной модели, отказов и протокола стенда.

## Подключение реального стенда

Для LAN-прибора в desktop укажите IP, TCP-порт и команды SCPI на экране «Стенд». Для web запустите локальный шлюз (Python 3, внешние пакеты не нужны):

```powershell
python src/RadioTwin/tools/radiotwin-bench-gateway.py --instrument-host 192.168.1.50 --instrument-port 5025
```

В RadioTwin Web оставьте URL `http://127.0.0.1:5088/api/measure` и нажмите «Снять через HTTP-шлюз». Шлюз слушает только localhost по умолчанию. Для USB/Serial-прибора можно использовать фирменный LAN/VISA-мост или передавать измерения CSV; отдельный serial-адаптер планируется следующим этапом.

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
dotnet run --project tests/RadioTwin.Regression/RadioTwin.Regression.csproj -c Release
```

## Структура

- `src/RadioTwin` — модели и инженерные сервисы;
- `src/RadioTwin.Core` — общее ядро;
- `src/RadioTwin.Avalonia` — общий интерфейс desktop/web;
- `src/RadioTwin.Browser` — WebAssembly-хост;
- `docs/screenshots` — проверенные снимки браузерной сборки.
