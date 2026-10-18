# PackLabelling — OPC UA / SQL Server Express

Windows x64, C# / .NET 10. Общая сенсорная форма для рулона и поддона, отдельная служба оборудования и по одному фоновому обработчику на физический ПЛК/принтер. Интерфейс общается со службой через Named Pipes; работа с SQL и оборудованием не выполняется в UI-потоке.

Стендовый релиз **v0.1.3** переведён на локальную **SQL Server Express 2022/2025** и удалённую MS SQL Server 2019. Windows-сборка, 42 проверки логики, 15 SQL-сценариев и установка Express с повтором настройки проверены в CI. [Статус проверок](validation-report.json).

- Маркиратор рулона находится внутри РУЛОН, два маркиратора поддона — внутри ПОДДОН. Серые фоны по уровням вложенности, светлые маркираторы, вкладки с интервалами 8 px, одинаковые кнопки 56 px. Заголовки и подписи центрированы, поля расположены вертикально, превью рядом с данными с пропорциями 100×75 и 150×100 мм, нижняя статусная панель. [Макет](design/main-form-plc-style-v7.png). [Изменения v0.1.1](docs/release-v0.1.1.md).
- До отправки печати задание фиксируется локально. GUID, StationId, JobSequence и ревизии защищают от повторной записи результатов; неопределённый физический результат после сбоя требует проверки оператором.
- Локальные tables marking содержат запросы, задания, архив PNG/PRN и кэш артикулов. Онлайн-выбор обновляет все 30 полей карточки ERP; автономный выбор использует сохранённую пригодную карточку. [Описание](docs/erp-articles-offline.md).
- Служба синхронизирует результаты в marking.StationPrintJobs на MS SQL Server 2019. Повтор передачи после потерянного подтверждения не создаёт дубль и не запускает принтер. [Две базы](docs/database-offline-sync.md).
- MXL → PNG/PRN для Honeywell PM43: единый растр, QR/EAN-13, Fingerprint и ZSim. Обезличенный рулонный макет входит в samples/mxl. [Руководство](docs/mxl-pm43.md).
- OPC UA: сертификаты и SignAndEncrypt, контроль heartbeat/RUN/RunEpoch, отдельный --probe-plc без SQL и печати. [S7-1200 v4.4](docs/opcua-s71200-v44-step-by-step.md), [S7-1200 v4.6 / S7-1500](docs/opcua-siemens-step-by-step.md).

## Установка

Основной вариант — **[PackLabelling-v0.1.3-Setup-x64.exe](https://github.com/paul62/PackLabelling-CSharp/releases/download/v0.1.3/PackLabelling-v0.1.3-Setup-x64.exe)**: один автономный файл с приложениями, средой .NET, полным SQL Server Express, созданием базы и регистрацией службы. Интернет на целевом ПК не требуется. [Пошаговое руководство](docs/offline-installer.md).

Для ручной установки из ZIP: Полная инструкция: [настройка локальной Express и учётной записи](docs/local-database-setup.md). Установщик Microsoft скачивается отдельно. Setup-Local-Database.cmd создаёт SQL-логин **packlabelling_service**, индивидуальный пароль и защищённую Service/LocalConfig/appsettings.Local.json. Данные подключения доступны администратору в Service/LocalConfig/database-credentials.json. Общих паролей в репозитории нет.

По умолчанию Simulation=true; Start-Demo.cmd запускает имитацию без физических подключений. Для настоящей работы нужно настроить локальную/удалённую SQL, ERP, реальные OPC UA NodeId/сертификаты, dpi/язык PM43 и оба макета. Фактический макет поддона и производственные значения QR ещё требуют подтверждения.

Старые рабочие PostgreSQL-данные автоматически не переносятся. Сохраняйте историю, неподтверждённые результаты, StationId и последовательность; переход выполняется после сверки активных изделий.

## Сборка и проверки

```powershell
dotnet restore PackLabelling.slnx
dotnet build PackLabelling.slnx -c Release
dotnet run --project tests/PackLabelling.Checks -c Release
dotnet run --project tests/PackLabelling.Checks -c Release -- --database-integration
.\scripts\publish-windows.ps1
```

Интеграционные проверки требуют только изолированные БД packlabelling_local_tests / packlabelling_tests. GitHub Actions собирает Windows self-contained EXE, выполняет проверки логики, двух SQL-серверов, ACL, IPC и геометрии реального WinForms при 1920×1000 и 1600×900. Публикация разрешена лишь после успешных обязательных jobs. Стендовый релиз не заменяет физические испытания Siemens/PM43.




В виджетах «Рулон» и «Поддон» добавлены сенсорные чекбоксы «Без маркировки». Поддон отключается сразу с обеих сторон. Служба блокирует автоматические задания и ручные команды отключённой зоны, сохраняя выбор в `Service/LocalConfig/marking-mode.json`. Запрос отключённой линии остаётся в ожидании без сигнала завершения. Во время задания или ожидания нанесения переключение запрещено.
