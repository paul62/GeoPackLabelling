# Native S7: аппликатор и ПЛК линии

С v0.3.4 используется native layout 2, 352 байта. Вместе с ПК обновите SCL и обе области поддона; старый заголовок layout 1 отклоняется до записей. Перед подключением изучите `PC-WATCHDOG-AND-TOOLS.md` в корне пакета или `docs/pc-watchdog-and-operator-tools.md` в репозитории. Контроль ПК обязателен и работает также в паузе.

Этот вариант использует обычный S7/PUT-GET с DB фиксированной структуры с фиксированным контрактом. Общие UDT и автомат аппликатора совпадают с базовым V4.4, поэтому один SCL применяется к S7-1200 V4.4/V4.5/V4.6. Для S7-1500 мост линии использует те же простые типы, но компиляцию в фактической TIA также необходимо выполнить.

- `Labeller_S7_V44_V45_V46.scl` — полный источник: четыре HMI UDT, физический интерфейс, FB_LABELLER, стандартный DB_LABELLER_S7, IO/instance DB и FC_LABELLER_S7_CALL.
- `FB_Line_S7.scl` — отдельный мост линии. Не управляет физическими выходами. Импортировать после общего источника, создать свой экземпляр и вызывать один раз за OB1.
- `s7-contract.json`, `s7-offsets.tsv` — схема/смещения standard DB, встроенные также в клиент C#.
- `build_package.py` использует исходники из `source/` для воспроизводимой генерации; весь комплект входит в ZIP.

Общий порядок настройки и проверки — **START-S7.md** в корне ZIP / `docs/s7-bench.md` репозитория. DB_LABELLER_S7 должен иметь Optimized block access=false. Номер DB в TIA и S7.DbNumber в C# должны совпадать; никакой автоматически назначенный номер из этого исходника не предполагается. Проверить все смещения до движения механизмов.

## Настройки аппликатора

FirstScan, Clock_2Hz, физические I/Q, Retain и настройки таймеров описаны в CYCLE-AND-WIRING.md и START-S7.md. В новом варианте вызывать **FC_LABELLER_S7_CALL**. Не вызывать оба варианта или два экземпляра на одни Q.

Ретентные поля FB: EpochCounter, HighestJob, ActiveJob, PrintedJob, AppliedJob, CompletedCount. Остальные состояния, выходы, таймеры и CMD/STS/DIAG не Retain. Не удалять ретентный журнал при обычном запуске/переходе в RUN.

## Мост ПЛК линии

FB_Line_S7 имеет входы Current (UDT_LABELLER_HMI_STS), LineMarkingEnabled, ProgramRunning, HeartbeatClock, FirstScan, HMI_SET/HMI_CMD. Дополнительные выходы PcConnected, PcMarkingEnabled, PcAutomaticEnabled, MarkingEnabled, MarkingAvailable и PcCommunicationFault предназначены для существующей логики линии и панели. LineMarkingEnabled принадлежит панели линии и не записывается ПК.

1. Current заполнить из существующей программы линии: ProductCode, Request, RequestSequence, UnitNumber, Ready, Fault, ApplyRequest и ApplyRequestSequence. Остальные поля задать осмысленно для линии; их значения не генерируются из ERP. HMI_STS/HMI_DIAG привязать к DB_LABELLER_S7. В HMI_SET используются PcWatchdogEnabled=TRUE и PcWatchdogTimeout_ms=3000 по умолчанию; остальные таймеры не применяются к механизму линии.
2. HMI_CMD подключить к тому же DB. Разрешены команды Prepared=6, Complete=4, Reject=5. CommandPulse длится один скан. Реакцию линии на события пользователь подключает в своём проекте, а не к выходам аппликатора.
3. Команда принимается только в RUN, с новым чётным commit, правильным токеном/RunEpoch и совпадающими ненулевыми JobSequence/RequestSequence/Current.RequestSequence при Current.Request=true. Терминальные Complete/Reject нельзя отменить запоздалым Prepared. Старые задания и дубли не создают новый импульс.
4. Отметить Retain: **LastRevision, LastJob, LastCode, LastRequest, HasAccepted, EpochCounter**. EpochExhausted, heartbeat и прочие состояния — не Retain. При старте старый commit поглощается, RunEpoch увеличивается; при исчерпании uint эпоха не оборачивается и RUN не подтверждается.
5. Генератор RequestSequence самой линии должен сохраняться и не повторять номера после перезапуска: ключи очереди ПК опираются на них. Если требуется новый диапазон после переинициализации, выполнить согласованную процедуру ввода в эксплуатацию с новым SequenceEpoch ПК и разбором незавершённых изделий, а не автоматически обнулять счётчики.

SCL проверяется ограниченным интерпретатором и тестами схемы. **TIA-компиляция, соответствие фактическим DB offsets и испытания на реальных CPU ещё не выполнены.** Мост не заменяет исходную логику упаковочной линии/паллетайзера. Web server CPU не реализован (отложенная задача #18).

## Две позиции поддона

Импортируйте PalletLineAreas.scl после общих UDT и FB_Line_S7. Задайте DB_PALLET_SIDE1 и DB_PALLET_SIDE2 разные номера (например100/101). Для каждого экземпляра FB_Line_S7 подключите свой Current: Request/RequestSequence, UnitNumber, ProductCode, ApplyRequest/ApplyRequestSequence. Current второй позиции не должен копировать запросы первой. Обе области вызываются один раз за OB1 и имеют отдельные команды/подтверждения. В клиенте DbNumber — первая позиция, PalletSide2DbNumber — вторая.

Для дополнительного перемещения аппликатора см. POSITIONER.md и Positioner.scl.
