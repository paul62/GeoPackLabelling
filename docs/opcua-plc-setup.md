# Настройка Siemens для ветки OPC UA

Для этой версии нужны серверы OPC UA на двух ПЛК линий и ПЛК аппликаторов. ПК подключается к ним как клиент. SQL, способы отправки печати и операторская форма сохранены.

## 1. Проверить CPU и лицензии

| Семейство | Минимальная прошивка со встроенным сервером | Runtime-лицензия |
| --- | --- | --- |
| S7-1200 | V4.4 для поддерживаемых CPU | OPC UA Basic |
| S7-1500 | V2.0 для поддерживаемых CPU | OPC UA Small / Medium / Large по CPU |

Сверьте артикул и прошивку каждой фактической CPU: не всякая старая S7-1200 может быть обновлена до V4.4. Используйте совместимую версию TIA Portal и сконфигурируйте CPU с её действительной версией прошивки. Тип необходимой лицензии TIA показывает в CPU → Properties → General → Runtime licenses → OPC UA. Выберите действительно приобретённую лицензию. Программа ПК не включает и не заменяет эту лицензию.

Для классических S7-1200 Siemens описывает начало поддержки в V4.4. Для других поколений, включая G2, проверьте руководство конкретного артикула. При отсутствии сервера на CPU нужен поддерживаемый шлюз OPC UA либо сохранение S7-варианта для этого оборудования; данная ветка не делает скрытый откат к S7.

## 2. Включить сервер и защищённый endpoint

В свойствах каждой CPU откройте OPC UA → Server и включите сервер. Укажите адрес интерфейса PROFINET и TCP-порт; обычно 4840. Разрешите endpoint **SignAndEncrypt / Basic256Sha256**. ПК выбирает только этот режим. Настройте сертификат сервера SHA-256 с SAN, содержащим тот DNS-адрес или IP, который записан в EndpointUrl. Синхронизируйте время ПК/ПЛК, чтобы сертификаты были действующими.

Пример формата EndpointUrl: `opc.tcp://<адрес-ПЛК>:4840`. В примере Production адреса оставлены как REPLACE. Доступ от ПК до выбранного порта должен быть разрешён в сети. Для OPC UA не требуется включать PUT/GET или отключать оптимизированный доступ DB: используются символические узлы сервера.

## 3. Создать область обмена

Создайте отдельный DB с Status и Command согласно [таблице тегов](plc-contract.md). В каталоге plc есть SCL-пример типов и блока обмена. Импортируйте/адаптируйте его в своей версии TIA, скомпилируйте и создайте instance DB. Вызывайте FB один раз за цикл до обработки его CommandPulse штатной программой. Подключите FirstScan из системной памяти CPU и HeartbeatClock из настроенного 2 Hz clock-memory бита. ProgramRunning задаётся логикой выполнения программы; Ready/Request для него не подходят. Вход Current заполните актуальными состояниями машины. Не изменяйте опубликованную копию Status из других блоков.

Сделайте ретентными счётчик запросов линии, активное задание/подтверждения аппликатора, соответствующие поля Command и LastRevision / LastJob / LastCode / LastRequest / HasAccepted / EpochCounter экземпляра FB. Размер ретентной памяти проверьте по CPU. Ретентность назначается в TIA; SCL-пример не назначает её автоматически.

Логика машины должна принимать новую чётную ревизию команды и проверять собственные разрешения перед выполнением. В примере FB нет управления приводами, клапанами и нанесением. Номера PrintedSequence / AppliedSequence обновляйте по реальным подтверждениям, а не в момент получения команды.

## 4. Опубликовать теги и назначить доступ

В DB включите Accessible from HMI/OPC UA для нужных полей. У Status оставьте только чтение; у шести полей Command разрешите запись. CommandRevision ПК также читает. В S7-1200 обязательно создайте пользовательский **Server interface** в разделе OPC UA communication и сопоставьте узлы тегам DB. Для S7-1500 можно использовать пользовательский интерфейс с тем же набором узлов.

Настройте пользователя с правом OPC UA-доступа и нужными правами тегов средствами вашей версии TIA/CPU. Для S7-1200 V4.6 используйте пользовательские настройки самого OPC UA-сервера: дополнительные роли через Security settings → Users and roles имеют документированную несовместимость для V4.5/V4.6. Подробный маршрут приведён в [пошаговом руководстве](opcua-siemens-step-by-step.md). В конфигурации ПК Authentication по умолчанию UserName, имя и пароль берутся из переменных окружения учётной записи службы. Authentication=Anonymous предназначен для согласованной наладки; доверие сертификатов и шифрование всё равно обязательны.

## 5. Настроить доверие сертификатов в обе стороны

На Windows сначала создайте сертификат клиента:

~~~powershell
.\PackLabelling.Service.exe --config appsettings.Production.json --init-opcua
~~~

При стандартных настройках открытый сертификат окажется в `%ProgramData%\PackLabelling\OpcUa\pki\client-certificate.der`. Импортируйте **этот открытый DER-файл** в доверенные клиентские сертификаты каждого PLC-сервера через TIA и загрузите настройки в CPU.

Экспортируйте открытый сертификат каждого PLC-сервера из TIA и поместите в `%ProgramData%\PackLabelling\OpcUa\pki\trusted\certs`. Для PKI с центром сертификации настройте цепочку/CRL в issuer-хранилище. Неизвестные сертификаты не принимаются автоматически; они могут появиться в rejected\certs. Добавлять их в trusted следует только после сверки с фактическим сертификатом CPU. Перезапустите службу после изменения доверенных сертификатов.

Учётная запись Windows-службы должна иметь доступ к PKI-каталогу и своему закрытому ключу; доступ на изменение доверенных сертификатов и ключа ограничьте этой учётной записью и администраторами. `client-certificate.der` можно передавать для настройки доверия, закрытый ключ из own\private остаётся на ПК. Сертификат ПК создаётся один раз и используется всеми сессиями, а не меняется при переподключении.

## 6. Записать реальные адреса узлов

После загрузки программы CPU подключитесь проверочным OPC UA-клиентом к защищённому endpoint, проверьте сертификаты и найдите опубликованные узлы. Скопируйте NodeId и NamespaceUri в Nodes каждой записи Plcs в appsettings.Production.json.

~~~json
"Ready": {
  "NamespaceUri": "urn:your-actual-server-namespace",
  "Identifier": "s=your-actual-ready-node"
}
~~~

Значения выше — только формат. Не угадывайте NodeId по имени DB. Не копируйте `ns=3` в Identifier: индекс определяется заново из NamespaceUri на каждом подключении. Если узел имеет числовой идентификатор, используйте `i=...`. Проверяйте DataType: UDINT→UInt32, USINT→Byte, BOOL→Boolean.

Задайте переменные PACKLABELLING_UA_USER / PACKLABELLING_UA_PASSWORD для учётной записи, которая реально запускает службу. Можно указать разные UserEnvironment / PasswordEnvironment для разных CPU. Пароли в JSON и Git не сохраняются. Затем заполните SQL/принтеры по README; только после этого запускайте Production без --init-opcua.

## 7. Проверить обмен на линии

Сначала проверьте чтение всех тегов и разрешения шести тегов Command. Проверьте, что Status нельзя изменить с ПК. Для первого испытания остановите S7-версию службы и запустите OPC UA-версию в консоли с Production-конфигурацией; операторская программа начинает в паузе.

На подготовленном испытательном изделии проверьте по порядку: удерживаемый запрос линии → данные из SQL → реальная печать → PrintedSequence / LabelReady → нанесение → AppliedSequence → Complete линии. Для поддона Complete должен прийти только после обеих сторон. Проверьте потерю связи с одним аппликатором: остальные подключения и интерфейс должны продолжать работать, неопределённое задание не должно повторяться автоматически.

Отдельно прервите передачу после нечётной CommandRevision: штатная программа ПЛК не должна выполнить команду из незавершённых полей. Проверьте восстановление питания CPU и службы с сохранёнными счётчиками и уже выполненными заданиями. Эти проверки реального оборудования в поставке пока не выполнены.

## Первичные источники

- Siemens [сервер S7-1200 и прошивка V4.4](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1200-cpu-as-an-opc-ua-server-s7-1200/interesting-information-about-the-opc-ua-server-of-the-s7-1200-cpus-s7-1200/the-opc-ua-server-of-the-s7-1200-cpus-s7-1200).
- Siemens [сервер S7-1500 и прошивка V2.0](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1500-as-an-opc-ua-server-s7-1500-s7-1500t/interesting-information-about-the-opc-ua-server-of-the-s7-1500-cpus-s7-1500-s7-1500t/the-opc-ua-server-of-the-s7-1500-cpus-s7-1500-s7-1500t).
- Siemens [лицензия S7-1200](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1200-cpu-as-an-opc-ua-server-s7-1200/configuring-the-opc-ua-server-s7-1200/license-for-opc-ua-s7-1200) и [лицензия S7-1500](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1500-as-an-opc-ua-server-s7-1500-s7-1500t/configuring-the-opc-ua-server-s7-1500-s7-1500t/license-for-opc-ua-s7-1500-s7-1500t).
- Siemens [права тегов и server interface S7-1200](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1200-cpu-as-an-opc-ua-server-s7-1200/configuring-access-to-plc-tags-s7-1200/managing-write-and-read-rights-s7-1200).
- Siemens [endpoint, порт и защищённые режимы](https://docs.tia.siemens.cloud/r/en-us/v20/configuring-automation-systems/using-opc-ua-communication-s7-1200-s7-1500-s7-1500t/using-the-s7-1200-cpu-as-an-opc-ua-server-s7-1200/interesting-information-about-the-opc-ua-server-of-the-s7-1200-cpus-s7-1200/end-points-of-the-opc-ua-servers-s7-1200).
- OPC Foundation [поддерживаемая ветка клиента 1.x](https://github.com/OPCFoundation/UA-.NETStandard/tree/master378) и [NuGet 1.5.378.182](https://www.nuget.org/packages/OPCFoundation.NetStandard.Opc.Ua.Client/1.5.378.182).

Для одного настольного S7-1200 с VMware и TIA V19 используйте [руководство стенда](bench-s71200-vmware.md). Контроль RUN/heartbeat, 30 обязательных узлов и правила миграции описаны в [контракте версии 3](plc-contract.md#контроль-выполнения-программы).


Для нового рабочего цикла см. [подготовка и наклеивание, контракт v3](preparation-application-cycle.md). Конфигурация v2 из прежнего релиза требует добавления новых узлов и обновления блоков CPU.
