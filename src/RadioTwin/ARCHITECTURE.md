# Архитектура RadioTwin 0.6

## Единый проект

`ProjectDocument v6` содержит системные блоки, сценарии, `SchematicDocument`, `PcbDocument`, `Assembly3DDocument` и `TestBenchDocument`. `WorkspaceContext` передаёт те же объекты всем режимам без копирования. `MainWindow.WorkspaceHost` встраивает визуальные корни редакторов и управляет их жизненным циклом, поэтому переключение не создаёт отдельные окна.

## Модули

| Workspace | Реализация |
|---|---|
| Система | Блоки, связи, сигнал/шум, NF, BER BPSK, тепловая оценка, аварийные сценарии |
| Схема | Компоненты/выводы/цепи, ERC, KiCad/JSON/CSV, ngspice |
| PCB | Размещение, `.kicad_mod`, pads, nets, layers, tracks, vias, ratsnest, DRC, Gerber/Excellon |
| RF/СВЧ | Microstrip, matching, Smith chart, frequency sweep, link budget |
| 3D/CAE | WPF 3D mesh, корпус, OBJ, STEP faceted B-Rep, thermal/weather/short-circuit test |
| Анализ | Parameter sweep, таблицы, графики, CSV, cross-domain verification |
| Решатели | 2D thermal FDM и адаптеры OpenFOAM/CalculiX/Elmer/openEMS |
| Испытательный стенд | CSV, TCP/SCPI, calibration/validation, 97% prediction/Wilson intervals |

## 3D и CAE

`AssemblyEngineeringService` отделён от визуального окна. Он принимает PCB, схему и настройки сборки, а возвращает `AssemblyTestResult` с мощностью, током КЗ, температурами, точкой росы, тепловым запасом и состояниями компонентов. `DigitalTwin3DWindow` только строит mesh, окрашивает его по результатам и отображает погодные частицы.

КЗ рассчитывается как ток источника с внутренним и аварийным сопротивлением. Температурный скачок ограничен переходной функцией первого порядка на заданной длительности импульса. Это предотвращает бессмысленные стационарные температуры после физического разрушения компонента.

OBJ exporter формирует отдельные объекты платы, компонентов и панелей корпуса. STEP exporter создаёт замкнутые `FACETED_BREP`-оболочки. Это обменная полигональная B-Rep-модель; точные NURBS и булевы операции требуют OpenCascade или другого геометрического ядра.

## Расчётные сервисы

- `SimulationEngine` — системный сигнал, NF приёмника, BPSK BER и сценарии;
- `SpiceNetlistService` + `NgSpiceService` — электрическая модель и настоящий SPICE solver;
- `PcbDesignService` — nets, footprint generation, ratsnest и DRC;
- `RfEngineeringService` — Hammerstad–Jensen, matching и FSPL;
- `AssemblyEngineeringService` — корпус, погода, тепловой режим и КЗ;
- `EngineeringAnalysisService` — scenario sweep и сквозная верификация.
- `ManufacturingExportService` — Gerber RS-274X, Excellon и `.gbrjob`;
- `MeshThermalSolver` — стационарная сеточная теплопроводность PCB;
- `StepFacetedExportService` — ISO-10303-21 faceted B-Rep;
- `KiCadFootprintImportService` и `ManufacturerModelLibraryService` — footprint и точные внешние SPICE/STEP-модели.
- `TestBenchService` — получение аппаратных измерений, prediction-vs-measurement, калибровка и доказательная статистика;
- `WorkspaceContext.Navigate` + `WorkspaceHost` — внутрипроцессная маршрутизация без новых окон.

## Следующая инженерная итерация

1. OpenCascade STEP/NURBS kernel, булевы операции и механические столкновения;
2. многосегментная интерактивная трассировка, зоны меди, классы цепей;
3. CAM/DFM-проверки Gerber и полный набор производственных слоёв;
4. запуск CFD/FEA/EMC-адаптеров с материалами, сеткой и граничными условиями;
5. Touchstone, каскадирование S-параметров и оптимизатор matching network;
6. точные модели производителей с управлением версиями и лицензиями;
7. калибровка цифрового двойника по телеметрии реального стенда.
