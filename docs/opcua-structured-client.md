# S7-1200 V4.5/V4.6: обмен целыми UDT

Новый режим клиента `StructuredUdt` предназначен для трёх аппликаторов с четырьмя UDT из `plc/labeller-s71200-v45-v46`. Для V4.4 и ПЛК линий используется прежний `Scalar`, который остаётся режимом по умолчанию. Ошибка структурированного обмена не вызывает переход на отдельные поля или повтор физической команды.

## 1. Подготовить CPU

1. Выбрать профиль `profiles/fw45.json` (TIA V17+) либо `profiles/fw46.json` (TIA V18+), импортировать общий SCL и настроить физический вызов по README комплекта ПЛК.
2. Импортировать модель четырёх UDT через SiOME/TIA по README. Модель имеет namespace `urn:packlabelling:labeller:udt:1`. Имена типов, порядок/типы полей и версия контракта должны совпадать с `udt-contract.json`.
3. Опубликовать четыре корневых структурированных Variables и четыре отдельных alias ревизий. NodeId и namespace-index выяснить через Browse. JSON/TSV содержат только примеры и адреса модели, а не проверенные адреса вашего CPU.

| Узел конфигурации | PLC member | Доступ |
| --- | --- | --- |
| HmiSet | DB_LABELLER_OPC.HMI_SET | чтение/запись |
| HmiCmd | DB_LABELLER_OPC.HMI_CMD | чтение/запись |
| HmiSts | DB_LABELLER_OPC.HMI_STS | только чтение |
| HmiDiag | DB_LABELLER_OPC.HMI_DIAG | только чтение |
| SetRevision | HMI_SET.SetRevision | чтение/запись UInt32 |
| CommandRevision | HMI_CMD.CommandRevision | чтение/запись UInt32 |
| StatusReadRevision | HMI_STS.ReadRevision | только чтение UInt32 |
| DiagReadRevision | HMI_DIAG.ReadRevision | только чтение UInt32 |

4. В UaExpert проверить, что корневые значения возвращаются целиком как структуры/ExtensionObject. У DataType должен читаться атрибут DataTypeDefinition; структура простая, не массив/union/optional. Наличие отдельных дочерних полей не доказывает передачу целого UDT.
5. Для текущего пользователя SET/CMD должны иметь read-write, STS/DIAG — read-only. Проверить AccessLevel и UserAccessLevel. Сервисные Manual* — отдельные Bool aliases; состояния физических выходов — отдельные read-only aliases, если используется вкладка Сервис. Прямую запись физических I/Q не включать.
6. Настроить сертификаты, username/password и Basic256Sha256 / SignAndEncrypt по `CONNECT-DB-PLC.md`. Скомпилировать Hardware+Software и загрузить в CPU.

## 2. Настроить диагностику на ПК

1. Скопировать `Service/appsettings.ConnectionCheck.Udt.example.json` в защищённый каталог `Service/LocalConfig/appsettings.PlcUdtBench.json`.
2. В одном элементе Plcs задать endpoint реального CPU и фактические NamespaceUri/Identifier восьми `StructuredNodes`, а также сервисных узлов, если они нужны. Если вкладка Сервис пока не проверяется, можно оставить `ServiceIo` пустым объектом `{}`. Не переносить числовой `ns=...` в Identifier: namespace задаётся отдельным URI.
3. Оставить `ExchangeMode: StructuredUdt`. Старый раздел Nodes из 30 полей в этом режиме не используется. SQL и StationId берутся из основного локального файла, как в обычном ConnectionTest.
4. Создать сертификат клиента, если он ещё не создан:

```powershell
.\Service\PackLabelling.Service.exe --config LocalConfig\appsettings.PlcUdtBench.json --init-opcua
```

5. После настройки взаимного доверия остановить обычную службу/консоль оборудования и запустить из корня комплекта:

```powershell
.\scripts\check-connections.ps1 `
  -PlcConfig .\Service\LocalConfig\appsettings.PlcUdtBench.json `
  -PlcId roll-app -SkipRemote -PromptOpcCredentials
```

Не запускать второй пишущий клиент параллельно службе. Сам ConnectionTest ничего не записывает в ПЛК: при подключении проверяются метаданные и значения всех четырёх UDT, затем наблюдаются STS/DIAG, heartbeat и RUN. В консоли отображается `ExchangeMode=StructuredUdt`, в отчёте PASS включает выбранный режим. Основной Simulation не меняется, печать и выходы не запускаются.

## 3. Что делает рабочая служба

- STS+DIAG читаются целиком между двумя чтениями скалярных ReadRevision обоих UDT. Принимаются только одинаковые чётные ревизии до/после и внутри обоих значений. Проверяются Good, версия 3 и поля цикла; прежний watchdog требует два изменения heartbeat и отслеживает RunEpoch.
- Перед командой читается согласованный текущий CMD. Затем отдельно пишется нечётная CommandRevision, весь CMD с той же нечётной ревизией и новым токеном/RunEpoch, затем отдельная чётная CommandRevision. PcHeartbeat и Manual* сохраняются. Bad, асинхронное подтверждение, отмена или неопределённый исход не приводят к следующей фазе или автоматической повторной записи.
- Ручной сервис продолжает писать отдельный Manual* Bool, чтобы не создавать новый commit прежней производственной команды. Доступ к нему по-прежнему проходит через очередь и проверки сервисного режима; аппаратные разрешения проверяет ПЛК.
- NamespaceUri разрешается на каждой новой сессии. DataType и DefaultEncodingId берутся из метаданных сервера; фиксированные номера из XML не зашиты в бинарный кодек. Проверяются все поля и их порядок, права, отсутствие массивов/optional/union и соответствие namespace/имён типов модели. Несовместимая модель останавливает подключение с ошибкой.

Чтобы перевести рабочую конфигурацию, заменить только элемент нужного аппликатора в основном Plcs на заполненный `applicator-plc.structured-v3.example.json`. Два ПЛК линий и остальные аппликаторы могут остаться в Scalar. Обычный рабочий запуск требует полной конфигурации станции, локальной/удалённой SQL и принтеров; файл для диагностики одного CPU её не заменяет.

## 4. HMI_SET и HMI_DIAG

В `OpcUaTransport` доступны явные методы:

```csharp
var settings = await transport.ReadLabellerSettingsAsync(ct);
var diagnostics = await transport.ReadLabellerDiagnosticsAsync(ct);
// Только при остановленном приёме изделий, после подтверждения RUN этого экземпляра:
uint committedRevision = await transport.WriteLabellerSettingsAsync(
    settings.With(("BlowLead_ms", 200)),
    settings.Get<uint>("SetRevision"), confirmedRunEpoch, ct);
```

Это API клиента, редактор HMI_SET в интерфейсе программы пока не подключён. Запуск службы и проверка связи параметры автоматически не загружают/не перезаписывают. Изменять параметры может только один владелец команд в этой сессии, при приостановленном приёме изделий.

Запись SET требует неизменившейся ожидаемой ревизии, того же RunEpoch, ProgramRunning, состояния Idle/Fault без Busy, фактических выходов и ручных запросов. Все таймеры проверяются до записи. Используется нечётный SET → полный SET с нечётной ревизией → чётный commit. Возвращённая ревизия означает завершённые UA-записи; принятие настроек проверяется отдельно через `HMI_DIAG.SettingsAppliedRevision`, `SettingsValid`, `SettingsRejected` и `SettingsPending`.

Обратный PC→PLC heartbeat пока не отправляется: `PcWatchdogEnabled` должен оставаться false, API его включение отклоняет. Контроль PLC→PC heartbeat/RUN продолжает работать. При защитном отключении ручного выхода старые Manual* запросы при необходимости очищаются через TIA/UaExpert; чтение физического выхода не означает, что запрос сброшен.

## 5. Приёмка на стенде

Проверить подтверждение RUN, STOP и заморозку heartbeat, повторное подключение после изменения namespace-index и RunEpoch, отсутствие записи при диагностике. Затем отдельно на стенде проверить подготовку/печать/нанесение, запрет при потере связи и защитные датчики. Ошибка первого запуска RestartRequired не сбрасывается автоматически.

Программные тесты проверяют бинарный контракт, целостность снимков, транзакции, частичные/асинхронные записи и совместимость Scalar. TIA-компиляция, импорт NodeSet на CPU и реальные движения/печать в CI не выполняются.
