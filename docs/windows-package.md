# Windows x64: готовая сборка

Распакуйте весь ZIP в постоянную папку, например `C:\PackLabelling`. Не переносите отдельно EXE: рядом нужны DLL, настройки, шаблоны и встроенная среда .NET. Установка SDK, .NET Runtime, 1С и BarTender для запуска пакета не требуется. Пакет предназначен для Windows x64 с поддержкой .NET 10.

## Первый запуск

1. Запустите `Start-Demo.cmd`. Откроются консоль службы оборудования и общее окно маркировки. Права администратора для имитации не нужны.
2. В поставке включён `Simulation=true`: оборудование и базы имитируются, задания хранятся в памяти. Для имитации PostgreSQL устанавливать не нужно.
3. Для завершения закройте форму, затем нажмите Ctrl+C в консоли службы. Не запускайте второй экземпляр службы одновременно с установленной службой Windows.

| Приложение | Файл |
| --- | --- |
| Окно оператора | `WinForms/PackLabelling.WinForms.exe` |
| Оборудование и обмен | `Service/PackLabelling.Service.exe` |
| Преобразование MXL в PNG/PRN | `LabelConvert/PackLabelling.LabelConvert.exe` |

**Предпросмотр в форме пока схематический и не читается из MXL.** Точное изображение макета создаёт конвертер `LabelConvert`; его PNG и PRN получены из одного растра. Подключение этого изображения к виджету формы ещё не реализовано.

Пример преобразования из корня распакованного пакета:

```powershell
.\LabelConvert\PackLabelling.LabelConvert.exe convert --input .\LabelConvert\Samples\roll-qr.mxl --profile .\LabelConvert\Samples\roll-qr.profile.json --data .\LabelConvert\Samples\roll-qr.demo-data.json --dpi 300 --language Fingerprint --allow-font-substitution --out .\output\roll-test
```

Параметры 300 dpi/Fingerprint приведены для проверки файлов: перед физической печатью сверить разрешение головки и язык вашего PM43. Существующие выходные файлы не перезаписываются. Замена Arial Narrow на доступный шрифт разрешена только в этом демонстрационном примере; для точного рабочего макета установите исходные шрифты. Подробности: `docs/mxl-pm43.md`.

## PostgreSQL на стенде

Установите PostgreSQL 16 или новее вместе с Command Line Tools в той же Windows-ВМ. Служба PostgreSQL должна быть запущена. В Windows PowerShell из корня пакета:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass
. .\scripts\setup-postgresql.ps1 -StationId bench-01
```

Скрипт запросит пароль администратора PostgreSQL и отдельный пароль приложения (не менее 12 символов). Создаст `packlabelling_bench`, отдельную роль с тем же именем, схему `marking`, таблицы, последовательность и права чтения/вставки/обновления. Проверит подключение пользователя, параметры надёжности и привязку StationId. Администратор Windows для этого не нужен; нужны права администратора PostgreSQL.

Для нестандартного пути/порта и имён:

```powershell
. .\scripts\setup-postgresql.ps1 -PsqlPath 'C:\Program Files\PostgreSQL\16\bin\psql.exe' -Port 5432 -Database packlabelling_bench -AppUser packlabelling_bench -StationId bench-01
```

Повторный запуск сохраняет историю, кэш и последовательность. Используйте прежний пароль пользователя: скрипт не меняет пароли существующих ролей. Другая привязка StationId вызывает отказ. Параметры `fsync` и `full_page_writes` должны быть `on`; скрипт их проверяет. Он не устанавливает сам сервер, не открывает порт в брандмауэре и не меняет `pg_hba.conf`.

После успеха строка подключения находится в `PACKLABELLING_POSTGRES_CONNECTION` **только текущего окна PowerShell**; пароль не сохраняется в файлы и не выводится. Запускайте консоль службы из этого окна. Для Windows-службы настройте переменную отдельно под её учётной записью. Не добавляйте рабочие пароли в GitHub.

Для полной службы задайте тот же `StationId` в копии `Service/appsettings.json`, заполните настройки OPC UA, принтеров и MS SQL Server 2019 и только затем используйте `Simulation=false`. Создание PostgreSQL не переключает приложение из имитации. Пустая база не содержит данных будущих изделий; нужны подготовленные справочники MS SQL и их локальный кэш. Диагностический `--probe-plc` проверяет один ПЛК без баз и принтеров: `docs/bench-s71200-vmware.md`. Реальная работа двух баз: `docs/database-offline-sync.md`.

Установка Windows-службы после проверки конфигурации: `scripts/install-service.ps1` от администратора. Она создаёт службу и не запускает её автоматически. `Start-Demo.cmd` служит для имитации.

## Проверка состава

`build-info.json` содержит коммит сборки; `SHA256SUMS.txt` — контрольные суммы исходного содержимого пакета. Проверка CI запускает опубликованные EXE, преобразует MXL, получает ответ службы по IPC и проверяет появление отзывчивого окна WinForms. Это не испытание реального ПЛК или принтера. Автоматическая установка PostgreSQL проверяется отдельно с PostgreSQL 16 в CI.

Основа публикации: [Microsoft .NET deployment](https://learn.microsoft.com/en-us/dotnet/core/deploying/). Команды PostgreSQL: [psql](https://www.postgresql.org/docs/16/app-psql.html).
