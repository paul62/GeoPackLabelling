# Полная настройка локальной PostgreSQL

Скрипт предназначен для Windows-ПК PackLabelling. Нужна установленная **PostgreSQL 16 или новее** с компонентом Command Line Tools и запущенным сервером на этом ПК. Установщик СУБД: [PostgreSQL для Windows](https://www.postgresql.org/download/windows/). При установке запишите пароль администратора postgres и порт, обычно 5432.

## Первый запуск

1. Распакуйте **весь** ZIP релиза в постоянную папку, например `C:\PackLabelling`. Не запускайте EXE и CMD из окна просмотра ZIP.
2. Откройте PowerShell в этой папке. Если папка защищена Windows, используйте PowerShell от администратора.
3. Задайте постоянный уникальный идентификатор станции. Для стенда пример:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\setup-local-db.ps1 -StationId bench-01
```

Для следующего ПК используйте другой StationId. Также можно запустить `Setup-Local-Database.cmd`; его исходный StationId — bench-01.

4. Введите пароль администратора PostgreSQL, затем пароль отдельного пользователя приложения и подтверждение. Для пользователя приложения нужно не менее 12 символов. Пароли не выводятся в консоль.
5. Дождитесь сообщений `PostgreSQL ready` и `Protected configuration`.

Параметры по умолчанию:

| Параметр | Значение |
| --- | --- |
| Адрес | 127.0.0.1, только локальный сервер |
| Порт | 5432 |
| База | packlabelling |
| Пользователь приложения | packlabelling, без прав superuser/создания ролей и БД |
| Схема | marking |
| Конфигурация | Service\LocalConfig\appsettings.Local.json |

Если psql не найден автоматически или сервер использует другой порт:

```powershell
.\scripts\setup-local-db.ps1 -StationId bench-01 -Port 5433 -PsqlPath 'C:\Program Files\PostgreSQL\16\bin\psql.exe'
```

## Что создаётся и проверяется

Скрипт создаёт базу UTF8, отдельный логин, схему, все таблицы и индексы актуальной версии:

| Объект marking | Назначение |
| --- | --- |
| station_settings | Постоянная привязка StationId |
| articles | 30 полей артикула ERP, время кэша, дополнительные локальные поля |
| product_cache / unit_cache | Кэш прежнего режима загрузки продукции/изделий |
| requests | Дедупликация запросов линии и их состояния |
| print_jobs | Неизменные данные заданий, этапы и учёт синхронизации |
| print_artifacts | Подготовленные PNG/PRN и их контрольные суммы |
| job_sequence | Последовательность номеров заданий, без повторного использования |

Нужные миграции 006/007 уже включены в полную схему 003. Их отдельный запуск после полного скрипта не требуется. Приложению выдаются необходимые права; UPDATE архива print_artifacts запрещён. Проверяются fsync, full_page_writes, синхронная фиксация и вход под пользователем приложения. Для этой роли в этой базе сохраняется synchronous_commit=on.

Записи print_jobs одновременно служат очередью синхронизации: revision > synced_revision означает, что версия ещё не доставлена в MS SQL Server. Отдельный ручной перенос таблиц не нужен.

## Конфигурация службы

Настройка записывает StationId и строку PostgreSQL в `Service\LocalConfig\appsettings.Local.json`. Каталог LocalConfig получает отдельные NTFS/ReFS-права: текущий пользователь, SYSTEM и группа администраторов. Пароль находится в этом файле; не пересылайте его и резервные копии вместе с отчётами.

Остальные параметры исходного JSON сохраняются. При первой настройке источник — демонстрационный appsettings.json: **Simulation=true**. База уже создана и проверена, но имитация использует память. Для реальных записей нужно подготовить конфигурацию OPC UA, ERP и принтеров, затем установить Simulation=false. Порядок проверки одного ПЛК без баз и печати: [S7-1200 V4.4](opcua-s71200-v44-step-by-step.md).

Если подготовлена своя конфигурация оборудования, используйте её как источник:

```powershell
.\scripts\setup-local-db.ps1 -StationId bench-01 -SourceConfig .\Service\appsettings.Production.json
```

Запуск с созданной конфигурацией:

```powershell
.\Service\PackLabelling.Service.exe --config LocalConfig\appsettings.Local.json
```

Путь после --config считается относительно каталога EXE. Для установленной службы под исходной LocalSystem:

```powershell
.\scripts\install-service.ps1 -ConfigName LocalConfig\appsettings.Local.json
```

Установка Windows-службы требует PowerShell от администратора и не запускает её автоматически. При использовании другой учётной записи выдайте ей чтение LocalConfig и настройте её доступ к PKI OPC UA. Переменные PACKLABELLING_POSTGRES_CONNECTION, уже заданные в окружении службы, имеют приоритет над JSON: удалите устаревшее переопределение.

## Повторный запуск и обновление

Повторите команду с **теми же** Database, AppUser, StationId и действующими паролями. На повторе источником становится существующая локальная конфигурация, если SourceConfig не задан. В защищённом каталоге создаётся её резервная копия.

История, артикулы, подготовленные изображения, очередь синхронизации и значение job_sequence сохраняются. Пароль существующего пользователя скрипт не меняет. Другой StationId у привязанной базы вызывает отказ; обычное обновление не требует сброса счётчиков.

Для существующей БД с другим именем:

```powershell
.\scripts\setup-local-db.ps1 -Database packlabelling_bench -AppUser packlabelling_bench -StationId bench-01
```

## Проверка результата

В pgAdmin подключитесь к локальной базе и выполните:

```sql
SELECT station_id, schema_version FROM marking.station_settings;
SELECT tablename FROM pg_tables WHERE schemaname='marking' ORDER BY tablename;
SELECT count(*) AS articles FROM marking.articles;
SELECT count(*) AS jobs FROM marking.print_jobs;
SELECT count(*) AS awaiting_sync FROM marking.print_jobs WHERE synced_revision < revision;
SELECT last_value, is_called FROM marking.job_sequence;
```

В новой базе таблицы пустые. Для автономной печати сначала онлайн выберите реальные артикулы ERP и настройте обязательные поля/QR/макеты: [артикулы и автономная печать](erp-articles-offline.md). Скрипт не добавляет вымышленные производственные данные.

Сервер MS SQL Server и его таблица результатов настраиваются отдельно по [database-offline-sync.md](database-offline-sync.md). Базы PostgreSQL регулярно сохраняйте штатным резервным копированием вместе с архивом print_artifacts.
