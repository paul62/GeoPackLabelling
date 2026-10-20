В Production сюда помещаются проверенные текстовые файлы команд PM43 (.prn).
Папка настраивается через TemplatesDirectory. Здесь намеренно нет выдуманных команд принтера.
Файл должен печатать ОДИН экземпляр. Переменные: {{PRODUCT_CODE}}, {{PRODUCT_NAME}},
{{BATCH}}, {{BATCH_DATE}}, {{UNIT_NUMBER}}, {{LENGTH_M}}, {{ROLL_COUNT}},
{{JOB_SEQUENCE}}, {{JOB_ID}}, {{COPIES}}.
В режиме Simulation рабочие файлы не требуются.

Режим WindowsDriver:
- исходный макет .mxl и профиль JSON с Language=WindowsDriver;
- WindowsPrinterName — имя установленной очереди в Windows, WindowsDpi — DPI;
- печать идёт через GDI-драйвер из PNG без создания .prn.
См. docs/windows-driver-printing.md. Очередь должна быть доступна учётной записи службы.
