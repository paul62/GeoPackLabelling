# S7-1200 V4.4: настройка OPC UA и проверка PackLabelling

Руководство для классической S7-1200 с прошивкой **V4.4**, настольного стенда и Windows-ПК, в том числе виртуальной машины. Сначала проверяем один ПЛК в режиме чтения; базы и принтеры на этом этапе не требуются. Названия меню приведены для английского интерфейса TIA Portal и могут немного отличаться между версиями.

Это порядок наладки нашего проекта. SCL-примеры ещё не скомпилированы в TIA и не испытаны на вашем контроллере. Перед загрузкой сохраните архив существующего проекта; на стенде не подключайте исполнительные механизмы к тестовой программе.

## 1. Проверить CPU, TIA Portal и лицензию

1. Подключитесь в TIA: **Online & diagnostics → General**. Запишите полный артикул CPU, аппаратную версию, прошивку и IP.
2. В **Device configuration** проверьте тот же артикул и проектную версию **V4.4**. Реальная V4.4 с проектной конфигурацией V4.0–V4.3 не получает новые функции автоматически.
3. Для конфигурирования V4.4 нужен STEP 7 Basic/Professional **V16 или совместимая более новая версия** с этой CPU в каталоге. Выберите именно V4.4, даже если TIA предлагает более новые версии.
4. Откройте свойства CPU: **General → Runtime licenses → OPC UA**. Для S7-1200 требуется приобретённая **SIMATIC OPC UA S7-1200 Basic**. Укажите соответствующий тип лицензии. Выбор в TIA не заменяет покупку лицензии.

Источник совместимости и лицензирования: [Siemens, выпуск V4.4, 109771672](https://support.industry.siemens.com/cs/document/109771672/firmwareversion-v4-4-released-for-s7-1200?lc=en-WW).

**Проверка:** реальная и проектная CPU совпадают; раздел OPC UA доступен. Если раздела нет, сначала проверьте каталог и проектную версию CPU.

## 2. Настроить сеть ПК и ПЛК

Пример адресов для отдельного стенда, если они свободны:

| Устройство | IPv4 | Маска |
| --- | --- | --- |
| S7-1200 | 192.168.10.10 | 255.255.255.0 |
| Windows / гостевая Windows | 192.168.10.20 | 255.255.255.0 |

1. Подключите CPU и ПК кабелем или через коммутатор. Назначьте адрес CPU через **Online access / Accessible devices**, затем внесите его в аппаратную конфигурацию.
2. Для ВМ выберите сетевой мост к физическому Ethernet-адаптеру. Проверьте, что мост использует нужную сетевую карту. Адрес гостевой Windows должен отличаться от адреса хоста и CPU.
3. Проверьте дату и время ПК и CPU: они участвуют в проверке сертификатов.
4. После включения и загрузки сервера на шаге 9 выполните в Windows:

```powershell
Test-NetConnection 192.168.10.10 -Port 4840
```

**Проверка:** `TcpTestSucceeded=True`. Ответ ping сам по себе не проверяет OPC UA. TCP-порт 4840 до загрузки активированного сервера может быть закрыт.

## 3. Включить сервер OPC UA

1. Выберите CPU: **Properties → General → OPC UA → Server → General**.
2. Включите **Activate OPC UA server**.
3. Установите порт **4840**. Адрес стенда получится `opc.tcp://192.168.10.10:4840`.
4. В параметрах сеансов оставьте ресурс для нашей службы и UaExpert. Для стенда можно задать **3 одновременных сеанса**, если параметр доступен; у V4.4 предел — 5. Оставьте остальные ограничения на исходных значениях, пока измерения не требуют изменений.
5. При настройке максимального тайм-аута сеанса согласуйте его с клиентским `SessionTimeoutMs=60000`: это 60 секунд. Проверяйте единицы измерения в TIA.

Для нашего OPC UA-обмена не нужны rack/slot, абсолютные DB-адреса и разрешение PUT/GET. Оптимизированный DB допустим.

**Проверка:** сервер включён offline, назначен нужный порт. Доступность online проверяется после загрузки.

## 4. Настроить защищённый канал и сертификат CPU

В **OPC UA → Server → Security → Secure channel** разрешите **Basic256Sha256 / Sign & Encrypt**. Именно этот режим требует текущий клиент PackLabelling.

Создайте или выберите сертификат сервера SHA-256 средствами TIA. Проверьте срок действия и соответствие ApplicationUri. Адрес подключения должен соответствовать SAN сертификата: IP при подключении по IP, DNS-имя при подключении по имени. Экспортируйте открытый сертификат CPU для доверия на ПК.

**Проверка:** сервер предлагает SignAndEncrypt / Basic256Sha256; его сертификат действителен и соответствует адресу. Не отключайте проверку сертификата для устранения ошибки.

## 5. Настроить пользователя именно для V4.4

1. Откройте параметры **User authentication** сервера OPC UA CPU.
2. Для стенда используйте локальную настройку имени и пароля в свойствах OPC UA. Создайте пользователя, например `packlabelling`, и задайте собственный пароль.
3. Отключите гостевой доступ для рабочего подключения. Для нашей конфигурации используется `Authentication=UserName`.
4. Не переносите сюда маршрут UMAC для CPU с проектной версией V4.7. В V4.4 применяется более ранняя схема настройки. Если существующий проект уже использует глобальные Users and roles, сначала согласуйте её с документацией V4.4; описанное в инструкции V4.6 ограничение нельзя автоматически считать ограничением V4.4.

Сертификат подтверждает приложение-клиент, имя/пароль — пользователя. Требуются обе проверки.

Источник различий версий: [Siemens, аутентификация CPU с проектной версией до V4.7](https://docs.tia.siemens.cloud/r/simatic_s7_1200_manual_collection_enus_20/communication/opc-ua-server/opc-ua-server-security/authenticating-opc-ua-users-for-cpus-with-project-configurations-earlier-than-v4.7).

## 6. Подготовить программу стенда и heartbeat

Используются файлы [MarkingOpcUa.scl](../plc/MarkingOpcUa.scl) и [BenchS71200.scl](../plc/BenchS71200.scl). Стендовый FB не обращается к физическим выходам, принтеру и не формирует запрос на маркировку.

1. В **External source files** добавьте `MarkingOpcUa.scl`, выполните **Generate blocks from source**. Должны появиться три UDT и `FB_MarkingOpcUa`.
2. Добавьте и сгенерируйте `BenchS71200.scl`. Получится `FB_MarkingBench`.
3. Создайте глобальный DB `DB_MarkingUA`. В нём создайте переменную `Interface` типа `UDT_MarkingOpcUa` и тестовый `ProgramEnabled` типа BOOL с начальным значением TRUE.
4. Создайте instance DB для `FB_MarkingBench`, например `DB_MarkingBench`, и вызовите FB **один раз в каждом цикле OB1**.
5. В свойствах CPU **System and clock memory** включите системную и тактовую память. Выберите свободные байты, не используемые существующей программой. Например, системный MB100 и тактовый MB101. Используйте символы и адреса, которые показывает TIA: FirstScan обычно M100.0, Clock_2Hz — M101.3 при таком выборе байтов.
6. Подключите входы вызова FB по таблице.

| Параметр FB_MarkingBench | Подключение |
| --- | --- |
| FirstScan | Системный FirstScan CPU: TRUE только в первом цикле после STARTUP |
| HeartbeatClock | Настроенный тактовый бит 2 Hz |
| ProgramEnabled | `"DB_MarkingUA".ProgramEnabled`, первоначально TRUE |
| Interface | `"DB_MarkingUA".Interface` |

7. В instance DB проверьте ретентность вложенных переменных `Contract.EpochCounter`, `Contract.LastRevision`, `Contract.LastJob`, `Contract.LastCode`, `Contract.LastRequest`, `Contract.HasAccepted`. Если TIA задаёт Retain на уровне многоэкземплярного `Contract`, проверьте фактическое сохранение перечисленных полей. Не сбрасывайте EpochCounter при обычном STOP/RUN.
8. Создайте watch table для `Interface.Status.ProgramRunning`, `Heartbeat`, `RunEpoch`, `ReadRevision` и входа ProgramEnabled.
9. Скомпилируйте блоки для вашей CPU V4.4. Исправьте ошибки импорта/типов до загрузки. Не заменяйте UDINT на DINT и USINT на WORD.

**Проверка в RUN:** RunEpoch ненулевой, Heartbeat увеличивается примерно раз в 500 мс, ProgramRunning=TRUE, ReadRevision между обновлениями чётная. FirstScan нельзя заменять постоянной TRUE или FALSE. Экспорт одного clock-memory бита вместо счётчика не проверяет выполнение FB.

## 7. Создать пользовательский server interface

У S7-1200 V4.4 нужно явно создать интерфейс: одних флагов доступа DB недостаточно.

1. В дереве CPU откройте **OPC UA communication → Server interfaces → Add new server interface**.
2. Создайте интерфейс, например `Marking`.
3. Добавьте и сопоставьте с DB все 30 скалярных узлов. Имена могут отличаться, но соответствие в JSON должно быть точным.
4. Для Status разрешите чтение и запретите запись. Для Command разрешите запись; CommandRevision также должен читаться. Проверьте соответствующие флаги **Accessible / Writable from HMI/OPC UA** у переменных и права узлов интерфейса.

| Ключ Nodes в JSON | Переменная после `DB_MarkingUA.Interface.` | Тип TIA / OPC UA | Доступ ПК |
| --- | --- | --- | --- |
| ReadRevision | Status.ReadRevision | UDINT / UInt32 | R |
| RequestSequence | Status.RequestSequence | UDINT / UInt32 | R |
| Request | Status.Request | BOOL / Boolean | R |
| Ready | Status.Ready | BOOL / Boolean | R |
| LabelReady | Status.LabelReady | BOOL / Boolean | R |
| Fault | Status.Fault | BOOL / Boolean | R |
| UnitNumber | Status.UnitNumber | UDINT / UInt32 | R |
| PrintedSequence | Status.PrintedSequence | UDINT / UInt32 | R |
| AppliedSequence | Status.AppliedSequence | UDINT / UInt32 | R |
| ProgramRunning | Status.ProgramRunning | BOOL / Boolean | R |
| Heartbeat | Status.Heartbeat | UDINT / UInt32 | R |
| RunEpoch | Status.RunEpoch | UDINT / UInt32 | R |
| CommandRevision | Command.CommandRevision | UDINT / UInt32 | R/W |
| JobSequence | Command.JobSequence | UDINT / UInt32 | W |
| CommandCode | Command.CommandCode | USINT / Byte | W |
| CommandRequestSequence | Command.RequestSequence | UDINT / UInt32 | W |
| CommandRunEpoch | Command.RunEpoch | UDINT / UInt32 | W |
| CommandContractToken | Command.ContractToken | UDINT / UInt32 | W |
| ProductCode | Status.ProductCode | STRING[64] / String | R |
| ApplyRequest | Status.ApplyRequest | BOOL / Boolean | R |
| ApplyRequestSequence | Status.ApplyRequestSequence | UDINT / UInt32 | R |
| PrintPermitSequence | Status.PrintPermitSequence | UDINT / UInt32 | R |
| CycleState | Status.CycleState | USINT / Byte | R |
| FaultCode | Status.FaultCode | UINT / UInt16 | R |
| HomePosition | Status.HomePosition | BOOL / Boolean | R |
| PadContact | Status.PadContact | BOOL / Boolean | R |
| LowerPosition | Status.LowerPosition | BOOL / Boolean | R |
| PrintFinished | Status.PrintFinished | BOOL / Boolean | R |
| LabelPresent | Status.LabelPresent | BOOL / Boolean | R |
| ContractVersion | Status.ContractVersion | UDINT / UInt32, обязательно 3 | R |

Источник интерфейса: [официальный пример Siemens, 109781701](https://support.industry.siemens.com/cs/document/109781701/modeling-the-s7-1200-opc-ua-server-interface-in-tia-portal-?lc=en-WW). Подробности нашего обмена: [контракт версии 3](plc-contract.md).

## 8. Подготовить сертификаты UaExpert и PackLabelling

1. Установите [UaExpert от Unified Automation](https://www.unified-automation.com/products/development-tools/uaexpert.html). При первом запуске создайте сертификат приложения и экспортируйте его открытую часть.
2. Распакуйте Windows-пакет PackLabelling. Остановите ранее запущенную службу/демонстрацию: приложение использует единственный экземпляр оборудования.
3. Откройте PowerShell в корне распакованного пакета и выполните:

```powershell
Copy-Item .\Service\appsettings.Probe.example.json .\Service\appsettings.Probe.json
.\Service\PackLabelling.Service.exe --config appsettings.Probe.json --init-opcua
```

`--init-opcua` создаёт сертификат клиента и завершает работу. Соединения с SQL, ПЛК и принтерами не запускаются. По умолчанию открытый сертификат находится в `%ProgramData%\PackLabelling\OpcUa\pki\client-certificate.der`. Если для ProgramData недостаточно прав, выберите в `OpcUa.PkiDirectory` отдельный доступный каталог и используйте его последовательно.

4. В TIA добавьте **оба открытых сертификата клиентов** в **OPC UA → Server → Security → Secure channel → Trusted clients**. Разрешите подключения только доверенных клиентов. Закрытые ключи не экспортируйте на CPU.
5. В UaExpert доверьте открытый сертификат CPU после сверки отпечатка с TIA.
6. Для PackLabelling положите проверенный открытый сертификат CPU в подкаталог `trusted\certs` выбранного PKI. Для сертификатов от CA дополнительно настройте цепочку в хранилище issuer и необходимые CRL.

Пример каталога доверия для исходной конфигурации:

```powershell
New-Item -ItemType Directory -Force "$env:ProgramData\PackLabelling\OpcUa\pki\trusted\certs"
# CPU-server.der — экспортированный и проверенный открытый сертификат CPU.
Copy-Item .\CPU-server.der "$env:ProgramData\PackLabelling\OpcUa\pki\trusted\certs\CPU-server.der"
```

**Проверка:** CPU доверяет каждому клиенту; каждый клиент отдельно доверяет CPU. Успех UaExpert не означает готовности сертификата PackLabelling. У Windows-службы должны быть права на тот же PKI и её закрытый ключ.

## 9. Загрузить CPU и проверить UaExpert

1. Скомпилируйте аппаратную конфигурацию, интерфейс и программу; загрузите подготовленные изменения в стендовую CPU. Убедитесь, что загрузились также сертификаты и права.
2. Переведите CPU в RUN и проверьте watch table из шага 6.
3. Выполните проверку TCP из шага 2.
4. В UaExpert: **Server → Add → Custom Discovery**; добавьте `opc.tcp://192.168.10.10:4840`.
5. Выберите **Basic256Sha256 / SignAndEncrypt**, идентификацию **UserName** и настроенного пользователя. Проверьте сертификат и подключитесь.
6. Найдите интерфейс Marking в Address Space. Перетащите Status в Data Access View. У всех значений должно быть качество **Good**, типы — как в таблице шага 7.
7. Наблюдайте Heartbeat: он должен изменяться. Status.Ready в стендовом FB равен TRUE, а Request=FALSE — это ожидаемо.
8. Попытка записи Status.Ready должна быть отклонена, например BadNotWritable. Командные поля пока не меняйте.

**Проверка:** доступна живая переменная прикладной программы. ServerStatus.State не используем как признак RUN CPU: доступность сервера и выполнение OB1 — разные состояния.

## 10. Перенести реальные NodeId в конфигурацию

Откройте `Service\appsettings.Probe.json`.

1. Оставьте `Simulation=false`, один PLC с `Id=bench-1200`, `Role=RollLine`. Укажите фактический EndpointUrl.
2. Сохраните исходные стендовые параметры: PollMs=200, IoTimeoutMs=1000, SnapshotAttempts=3, HeartbeatTimeoutMs=3000.
3. В UaExpert откройте Attributes каждого узла и скопируйте NodeId.
4. Найдите серверный массив `Server → NamespaceArray` и скопируйте URI по индексу namespace нужного NodeId.
5. Заполните **все 30 Nodes**, включая командные: конфигурация проверяется полностью и в режиме чтения.

Пример преобразования адреса, это не готовое имя узла Siemens:

| UaExpert | JSON |
| --- | --- |
| `ns=3;s=Marking/Status/Ready` | `NamespaceUri` — значение NamespaceArray[3]; `Identifier` — `s=Marking/Status/Ready` |
| `ns=3;i=1024` | Тот же URI для индекса 3; `Identifier` — `i=1024` |

URI пространства имён не равен адресу `opc.tcp://...`. В Identifier не добавляйте `ns=...;`. Сохраняйте регистр и тип идентификатора. После пересоздания интерфейса/загрузки проекта проверьте адреса заново.

В том же PowerShell задайте пользователя для процесса без записи пароля в JSON:

```powershell
$uaCredential = Get-Credential -UserName packlabelling -Message 'OPC UA S7-1200'
$env:PACKLABELLING_UA_USER = $uaCredential.UserName
$env:PACKLABELLING_UA_PASSWORD = $uaCredential.GetNetworkCredential().Password
```

Это окружение текущего процесса PowerShell и его дочерних процессов. При последующей установке Windows-службы переменные задаются для её учётной записи/запуска отдельно.

## 11. Запустить проверку одного ПЛК

Из корня распакованного пакета:

```powershell
.\Service\PackLabelling.Service.exe --config appsettings.Probe.json --probe-plc bench-1200 --probe-seconds 600 | Tee-Object .\bench-v44.log
```

Относительный путь после `--config` разрешается рядом с EXE, поэтому здесь файл находится в Service. `--probe-plc` выполняет только чтение OPC UA: базы, принтеры, форма и передача команд не запускаются. Остановка — Ctrl+C. Если RUN не наблюдался ни разу, проверка завершается ошибкой; итоговое сообщение об одном наблюдавшемся RUN само по себе не означает прохождение всех испытаний ниже.

**Ожидание:** `UA=True`, состояние `RUN=Running`, ненулевой Epoch, меняющийся Heartbeat. Для разрешения нужны два последовательных изменения счётчика; сразу после подключения нормален этап ожидания heartbeat. Периодический Good без изменения счётчика не продлевает разрешение.

## 12. Проверить STOP, обрыв связи и восстановление

Выполняйте на стенде; при необходимости повторно запустите probe на 600 секунд. Запишите фактическое время реакции в журнал испытаний.

| Испытание | Что сделать | Ожидаемое поведение клиента |
| --- | --- | --- |
| Исходный RUN | CPU RUN, ProgramEnabled=TRUE | Running после двух изменений Heartbeat |
| Прикладная остановка | ProgramEnabled=FALSE, CPU остаётся RUN | Разрешение отозвано; статус остановки программы |
| CPU STOP | Перевести CPU в STOP | Heartbeat замирает; по истечении настроенного срока Running теряется, даже если UA ещё отвечает |
| Возврат RUN | Перевести CPU в RUN | RunEpoch меняется; новая квалификация heartbeat |
| Пропуск FB | В тестовой программе временно отключить циклический вызов FB | После тайм-аута нет разрешения, хотя UA может оставаться доступным |
| Потеря сети | Отключить кабель / тестовый сетевой адаптер | Потеря связи/пригодности кадра; старые значения не сохраняют разрешение |
| Возврат сети | Восстановить подключение | Переподключение и новые изменения heartbeat перед Running |
| Пауза ВМ | Приостановить ВМ дольше HeartbeatTimeoutMs и возобновить | Прежний кадр не разрешает работу; требуется новая квалификация |
| Питание CPU | Выключить/включить стендовый CPU | После STARTUP новый ненулевой RunEpoch; проверить ретентность счётчика |

После теста с пропуском FB верните постоянный вызов. Тайм-аут 3000 мс — настройка стенда; сравнивайте результат с периодом опроса и фактическими задержками сети/ВМ.

В полной службе потеря подтверждённого выполнения включает общую паузу приёма новых изделий. После восстановления нужен ручной «Пуск». Уже затронутые задания с неопределённым физическим результатом требуют сверки, автоматической перепечатки нет.

## 13. Отдельно проверить командный handshake

Probe не проверяет запись и исполнение команд. На изолированном стенде можно проверить приём команд через UaExpert до подключения оборудования. Должен быть **один писатель** командной области; полная служба в это время остановлена.

1. Для наблюдения коротких импульсов используйте Trace или добавьте в тестовую программу счётчик `Contract.CommandPulse`. Обычная watch table может пропустить импульс одного цикла. Тестовый счётчик не подключайте к выходам.
2. Прочитайте актуальные RunEpoch и CommandRevision.
3. Запишите новую нечётную CommandRevision и дождитесь Good.
4. Для этого изолированного FB задайте новый ненулевой JobSequence, CommandCode=3 (Reset), Command.RequestSequence=0 и актуальный Command.RunEpoch. Обязательно запишите Command.ContractToken = следующая_чётная_CommandRevision XOR 0x504C0003 (побитовое XOR), проверяя Good каждого поля. Физический Reset стендовый FB не выполняет; проверяется только приём команды. Не используйте эти тестовые значения на действующей линии.
5. Отдельной записью установите следующую чётную CommandRevision. Только она завершает передачу. Для нового допустимого ключа ожидается один CommandPulse.
6. Проверьте: нечётная ревизия без завершения не исполняется; команда с прежним RunEpoch отклоняется; повтор того же ключа не даёт повторного импульса.
7. Запишите тестовую команду в STOP и верните RUN. Она не должна дать CommandPulse после запуска. Проверьте FirstScan и изменение RunEpoch.

Значения CommandCode и проверки активного изделия описаны в [plc-contract.md](plc-contract.md). Сам пример FB выдаёт проверенные параметры; фактические подтверждения печати и нанесения он не моделирует. Для производственного подключения их формирует штатная логика оборудования.

## 14. Разобрать типовые ошибки

| Сообщение / симптом | Что проверить |
| --- | --- |
| Нет OPC UA в свойствах | Артикул CPU, TIA, проектная версия V4.4, лицензия |
| TCP 4840 недоступен | IP, мост ВМ, порт, активация сервера и загрузка конфигурации |
| BadCertificateUntrusted | Доверие в обе стороны; отдельные сертификаты UaExpert и PackLabelling |
| BadCertificateTimeInvalid | Часы и срок действия сертификата |
| BadCertificateHostNameInvalid | IP/DNS в SAN и адрес EndpointUrl |
| BadIdentityTokenRejected / BadUserAccessDenied | Пользователь/пароль в настройках OPC UA V4.4, права, окружение процесса |
| Нет подходящего endpoint | Разрешён ли Basic256Sha256 / SignAndEncrypt, адрес сервера |
| BadNodeIdUnknown | Загружен ли server interface, реальные Identifier и NamespaceUri |
| Ошибка типа | BOOL/Boolean, UDINT/UInt32, USINT/Byte без подмены типов |
| BadNotWritable у Command | Флаги DB и права узла интерфейса |
| UA подключён, RUN не подтверждается | Вызов FB в OB1, ProgramEnabled, FirstScan, RunEpoch, тактовый бит и изменения Heartbeat |
| Отказы согласованного снимка | ReadRevision изменяется только при изменении статуса; единственный писатель области Status |
| После рестарта RunEpoch снова прежний | Ретентность EpochCounter; не продолжать испытание команд до исправления |

## Что сохранить после проверки

Запишите CPU/прошивку/TIA, адрес, отпечатки сертификатов, таблицу 30 NodeId и NamespaceUri, результаты каждого испытания и `bench-v44.log`. Сохраните рабочий архив TIA и копию конфигурации клиента без пароля.

Для перехода к реальной маркировке отдельно проверяются SQL Server Express, данные ERP, профили PM43 и физические подтверждения трёх маркираторов. Один настольный ПЛК подтверждает связь и контракт одного устройства; он не подтверждает работу всей линии.

## Официальные материалы

- [Siemens: выпуск S7-1200 V4.4, 109771672](https://support.industry.siemens.com/cs/document/109771672/firmwareversion-v4-4-released-for-s7-1200?lc=en-WW).
- [System Manual S7-1200, V4.4, 11/2019, 109772940](https://support.industry.siemens.com/cs/document/109772940/simatic-s7-s7-1200-programmable-controller?lc=en-WW), раздел OPC UA Server. [PDF редакции V4.4](https://cache.industry.siemens.com/dl/files/940/109772940/att_1002391/v1/s71200_system_manual_en-US_en-US.pdf).
- [Siemens: OPC UA Server for S7-1200 CPUs, FAQ 109775168](https://support.industry.siemens.com/cs/ww/en/view/109775168).
- [Siemens: моделирование server interface, 109781701](https://support.industry.siemens.com/cs/document/109781701/modeling-the-s7-1200-opc-ua-server-interface-in-tia-portal-?lc=en-WW).
- [Siemens: пользователи для проектных версий до V4.7](https://docs.tia.siemens.cloud/r/simatic_s7_1200_manual_collection_enus_20/communication/opc-ua-server/opc-ua-server-security/authenticating-opc-ua-users-for-cpus-with-project-configurations-earlier-than-v4.7).

Обновлено 19.10.2026 под контракт v3 (30 узлов). Параметры клиента сверены с исходным кодом PackLabelling; окончательная проверка SCL и поведения выполняется в вашей TIA и на реальной CPU.


Для нового рабочего цикла см. [подготовка и наклеивание, контракт v3](preparation-application-cycle.md). Конфигурация v2 из прежнего релиза требует добавления новых узлов и обновления блоков CPU.

