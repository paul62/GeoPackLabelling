# Стенд: S7-1200, VMware, TIA Portal V19

Цель первого этапа — проверить реальный OPC UA, выполнение FB, heartbeat, STOP/RUN, перезапуск и сетевой разрыв на одной настольной CPU. Печать и нанесение этим этапом не подтверждаются.

## Что подготовить

| Компонент | Для чего |
| --- | --- |
| Настольный S7-1200, штатное питание и Ethernet | Реальный сервер и выполнение программы. Сверить артикул CPU и фактическую прошивку; инструкция ориентирована на V4.6 |
| Windows x64 в VMware | Наша программа, UaExpert и локальная PostgreSQL |
| TIA Portal V19 с проектом CPU и правом загрузки | Опубликовать интерфейс и загрузить тестовый FB; CPU в проекте должна соответствовать фактической |
| Лицензия Siemens OPC UA Basic для CPU | Работа сервера OPC UA S7-1200 |
| SDK .NET 10.0.402 или новее в ветке 10.0 | Собрать проект; для готовых приложений нужен Desktop Runtime 10.0.13 или новее в ветке 10.0 |
| UaExpert для Windows | Отдельно проверить сертификаты, NodeId, типы и права |
| PostgreSQL 16 с обновлениями и psql/pgAdmin | Подготовить локальные таблицы для последующих испытаний учёта |

Принтер PM43, аппликаторы и рабочая MS SQL для диагностического режима одного PLC не требуются. Полная Production-служба сохраняет конфигурацию двух линий и трёх аппликаторов. Режим ниже специально запускает только одно соединение, без формы, SQL и записи команд.

## 1. Настроить VMware Workstation

На выключенной ВМ откройте Settings → Network Adapter, выберите Bridged и подключение при включении ВМ. В Virtual Network Editor настройте VMnet0 → Bridged to на физический Ethernet-адаптер, к которому подключён PLC. При нескольких сетевых адаптерах явная привязка исключает выбор Wi-Fi или VPN вместо кабеля стенда.

Ниже пример адресов **только для отдельного стенда**, без совпадений с существующей сетью:

| Устройство | IP | Маска |
| --- | --- | --- |
| CPU | 192.168.10.10 | 255.255.255.0 |
| Windows-ВМ | 192.168.10.20 | 255.255.255.0 |
| Ethernet хоста, если нужен доступ с хоста | 192.168.10.30 | 255.255.255.0 |

Для этой изолированной подсети шлюз не требуется. Сохраните остальные сетевые настройки, необходимые ВМ для обновлений. Если TIA находится в ВМ, выберите её bridged Ethernet-интерфейс в PG/PC interface. Если TIA находится на хосте, загрузка выполняется с хоста, а OPC UA проверяется из ВМ.

Из ВМ проверьте:

~~~powershell
Test-NetConnection 192.168.10.10 -Port 4840
~~~

Это проверка TCP-доступности. Успешный результат ещё не подтверждает сертификаты, доступ к узлам или выполнение программы CPU. Порт в примере должен совпадать с настройкой сервера. Синхронизируйте часы CPU и ВМ; после сна/приостановки ВМ контроль heartbeat потребуется подтвердить заново.

## 2. Подготовить программу CPU в TIA V19

1. Для настольной CPU сохраните проект и создайте отдельную тестовую конфигурацию без управления физическими выходами.
2. В CPU → Properties → General → System and clock memory включите системный и тактовый байты памяти. Выберите свободные адреса. Используйте созданные символы **FirstScan** и **Clock_2Hz**; проверьте их реальное назначение в проекте.
3. Импортируйте внешние источники [MarkingOpcUa.scl](../plc/MarkingOpcUa.scl), затем [BenchS71200.scl](../plc/BenchS71200.scl), создайте блоки и устраните ошибки компиляции.
4. Создайте глобальный DB с полем Interface типа UDT_MarkingOpcUa. Вызовите FB_MarkingBench из OB1, создайте instance DB. Подайте FirstScan, Clock_2Hz и ProgramEnabled=TRUE. Interface свяжите с глобальным DB.
5. В экземпляре вложенного Contract назначьте RETAIN переменным EpochCounter, LastRevision, LastJob, LastCode, LastRequest и HasAccepted. Пример SCL не назначает ретентность автоматически. На первом запуске EpochCounter=0 допустим только до обработки FirstScan.
6. Включите OPC UA server, настройте лицензию Basic, endpoint SignAndEncrypt / Basic256Sha256, сертификаты и пользователя по [пошаговому руководству](opcua-siemens-step-by-step.md). Сохраните ограничения именно CPU V4.6, даже если редактор TIA более новый.
7. Для S7-1200 создайте пользовательский Server interface. Опубликуйте **17 узлов** из [контракта версии 2](plc-contract.md). Status — только чтение; пять узлов Command — запись, CommandRevision также чтение.
8. Скомпилируйте и загрузите проект на настольную CPU, переведите в RUN. В watch table проверьте: ProgramRunning=TRUE, Heartbeat меняется примерно каждые 500 мс, RunEpoch ненулевой. Значение RunEpoch должно увеличиться после каждого STOP → RUN.

FB_MarkingBench не выдаёт запросов изделий и не имитирует физическую печать. Его CommandPulse ни с каким выходом или механизмом не связан.

## 3. Подготовить клиент в ВМ

Из корня проекта выполните:

~~~powershell
.\scripts\build.ps1
Copy-Item .\src\PackLabelling.Service\appsettings.Probe.example.json .\artifacts\Windows-x64\Service\appsettings.Probe.json
~~~

В appsettings.Probe.json заполните EndpointUrl и все реальные NamespaceUri / Identifier, полученные из UaExpert. Не копируйте примерные имена как готовые NodeId. Оставьте Simulation=false и Id=bench-1200. По умолчанию PollMs=200, IoTimeoutMs=1000, HeartbeatTimeoutMs=3000.

Учётные данные PACKLABELLING_UA_USER / PACKLABELLING_UA_PASSWORD задайте для текущего сеанса запуска способом, принятым на вашем ПК. Не сохраняйте пароль в JSON, журнале или репозитории.

Создайте сертификат нашей программы:

~~~powershell
.\artifacts\Windows-x64\Service\PackLabelling.Service.exe --config appsettings.Probe.json --init-opcua
~~~

Настройте взаимное доверие по выведенному пути: сертификат программы импортируйте в доверенные клиенты CPU через TIA; проверенный сертификат CPU положите в trusted/certs PKI программы. UaExpert имеет собственный сертификат, его настройка не заменяет настройку PackLabelling.

## 4. Запустить наблюдение одного PLC

Остановите другой экземпляр службы PackLabelling, если он запущен. Из корня проекта:

~~~powershell
.\artifacts\Windows-x64\Service\PackLabelling.Service.exe --config appsettings.Probe.json --probe-plc bench-1200 --probe-seconds 600 | Tee-Object -FilePath .\bench-heartbeat.log
~~~

Режим читает узлы и использует тот же PlcWorker / контроль выполнения, что и служба. Он не создаёт PrintWorker, SQL-репозиторий или IPC-сервер формы и не записывает Command. Нормальное начало: NoConnection → AwaitingHeartbeat → Running. Для Running нужны две смены счётчика после начального снимка.

Строки лога содержат доступность UA, состояние выполнения, Heartbeat, Epoch и причину блокировки. Ctrl+C завершает наблюдение. Если за всё время Running ни разу не подтвердился, процесс завершается с ошибкой. Итоговая строка об увиденном RUN — результат наблюдения, а не автоматическое прохождение всей таблицы испытаний.

## 5. Выполнить испытания

| Действие на стенде | Ожидаемый результат |
| --- | --- |
| Держать CPU в RUN | После двух смен Heartbeat состояние Running, счётчик продолжает расти |
| Перевести CPU в STOP | OPC UA может отвечать; счётчик замер, после тайм-аута HeartbeatLost. Снятие RUN не обязано определяться мгновенно |
| Вернуть RUN | RunEpoch увеличился; AwaitingHeartbeat, затем Running после двух смен |
| В тестовом вызове снять ProgramEnabled | Stopped на следующем согласованном чтении; CPU при этом может оставаться в RUN |
| Прекратить вызов FB или остановить HeartbeatClock в тестовой программе | HeartbeatLost, несмотря на доступный сервер |
| Вынуть Ethernet-кабель | NoConnection после I/O-тайм-аута; чтение и процесс не зависают |
| Подключить кабель обратно | Новая квалификация heartbeat, прежнее разрешение не переиспользуется |
| Выключить и включить питание CPU | После восстановления RunEpoch увеличился, затем нужна квалификация |
| Приостановить ВМ дольше тайм-аута и возобновить | Первый запоздалый ответ не сохраняет прежнее разрешение; требуется новая квалификация |

Измеряйте интервалы по логу. Пауза ВМ и планировщик Windows могут задержать вывод; программа не обещает жёсткое реальное время. Для команд клиент дополнительно проверяет срок кадра и принадлежность к текущему запуску.

Перед использованием полной службы дополнительно проверьте **запись**: на стенде без физических выходов запишите тестовую команду с устаревшим Command.RunEpoch — CommandPulse должен отсутствовать; на FirstScan находившаяся в Command команда поглощается без исполнения. Правильная новая команда должна давать один импульс. Режим --probe-plc эти записи сам не делает. Процедура фаз записи приведена в шаге 12 общего руководства.

Для готового ZIP замените префикс `.\artifacts\Windows-x64\Service\` на `.\Service\`. Образец `appsettings.Probe.example.json` уже находится в этой папке; скопируйте его рядом как `appsettings.Probe.json`. Папка `plc` с SCL-примерами также включена в ZIP.

## 6. Создать PostgreSQL внутри той же ВМ

Установите PostgreSQL 16 с обновлениями, оставьте постоянное хранилище на диске ВМ. Автоматическая настройка пустой стендовой базы и проверка прав доступны через `scripts/setup-postgresql.ps1`; см. [готовый пакет](windows-package.md#postgresql-на-стенде). Ниже приведён ручной вариант. В psql под администратором создайте отдельную стендовую роль и базу:

~~~sql
CREATE ROLE packlabelling_bench LOGIN;
\password packlabelling_bench
CREATE DATABASE packlabelling_bench OWNER packlabelling_bench;
~~~

Команда \password — команда psql с интерактивным вводом пароля; в SQL-редакторе pgAdmin используйте его штатное управление ролью. Затем из корня проекта создайте таблицы от владельца базы:

~~~powershell
psql -h localhost -U packlabelling_bench -d packlabelling_bench -v ON_ERROR_STOP=1 -f .\sql\003-postgresql-local.sql
~~~

Проверьте в psql:

~~~sql
SHOW fsync;
SHOW full_page_writes;
SELECT count(*) FROM marking.print_jobs;
~~~

Оба параметра должны быть on; пустая история после создания ожидаема. Для приложения адрес базы будет localhost внутри ВМ. Полный режим требует отдельного постоянного StationId и переменной PACKLABELLING_POSTGRES_CONNECTION под учётной записью службы. Не используйте localhost хоста вместо адреса ВМ.

Диагностический режим не пишет в PostgreSQL, а обычная имитация хранит задания в памяти. Реальную запись результатов и автономный кэш проверяют при следующем этапе полной службы; для синхронизации нужен отдельный испытательный MS SQL Server 2019 и подготовленные данные продукции. Одного создания пустых таблиц недостаточно для начала печати: отсутствующие данные изделия должны блокировать задание. См. [настройку двух баз](database-offline-sync.md).

## Ограничения проверки

C#-сценарии отказов проверяются в CI. SCL-примеры требуют компиляции в вашем TIA V19 и проверки на конкретной CPU. Сохраните артикул, прошивку, настройки интерфейса, журнал и результаты каждого пункта. Тест без принтера не подтверждает правильность PRN или реальное завершение печати/нанесения.

## Первичные источники

- [Siemens: интерфейс сервера S7-1200](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1200-cpu-as-an-opc-ua-server-s7-1200/configuring-the-opc-ua-server-s7-1200/access-to-the-opc-ua-server-s7-1200).
- [Siemens: OPC UA Basic](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1200-cpu-as-an-opc-ua-server-s7-1200/configuring-the-opc-ua-server-s7-1200/license-for-opc-ua-s7-1200).
- [Siemens: руководство S7-1200 V4.6](https://cache.industry.siemens.com/dl/files/829/109814829/att_1120874/v1/s71200_system_manual_en-US_en-US.pdf), поведение в STOP — стр. 753; настройки памяти и CPU сверять по своему проекту.
- [Broadcom: типы виртуальных сетей VMware](https://knowledge.broadcom.com/external/article?legacyId=1006480).
- [UaExpert](https://www.unified-automation.com/products/development-tools/uaexpert.html).
- [PostgreSQL для Windows](https://www.postgresql.org/download/windows/).
