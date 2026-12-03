# PackLabelling — исходники для Visual Studio

Исходная ревизия архива указана в SOURCE-COMMIT.txt.
Это отдельный архив исходного проекта.
Он не содержит рабочих SQL-паролей, LocalConfig, .git, bin/obj или готовых EXE.

## Требования

- Visual Studio с поддержкой .NET 10 (Visual Studio 2026).
- Компонент «Разработка классических приложений .NET»; перечень есть в .vsconfig.
- .NET SDK 10.0.402 либо совместимая более новая feature-band по global.json.
- Интернет для восстановления пакетов NuGet. Версии заданы в csproj.
- Для запуска WinForms и службы нужна Windows.
- Для упаковки Windows-комплекта нужны также PowerShell 7 и Python 3.11+.

## Открытие и сборка

1. Распакуйте весь архив с сохранением структуры папок.
2. Откройте **PackLabelling.sln**. Исходное решение PackLabelling.slnx также сохранено.
3. Дождитесь восстановления NuGet и выберите Build / Rebuild Solution.
4. Для просмотра интерфейса назначьте PackLabelling.WinForms запускаемым проектом
   и выберите профиль **InterfacePreview**. Он использует --form-demo: оборудование
   и рабочая база не подключаются. Примеры MXL находятся в samples/mxl.
5. Профиль **InterfaceWithService** подключается к настроенной службе. Для рабочего
   запуска потребуются существующая SQL-база и реальные параметры станции.

## Редактирование окон

В проекте **PackLabelling.WinForms** нажмите правой кнопкой на `MainForm.cs`
и выберите **Конструктор (View Designer)**. Так же открываются редакторы
`MxlBindingsForm.cs`, `ArticleEditor.cs` и остальные окна и панели с файлом
`*.Designer.cs`. Для «Продукции», «Сервиса», «Партий», «Артикулов» и «Настроек»
откройте соответственно `ProductionPage.cs`, `ServicePage.cs`, `BatchesPanel.cs`,
`ArticlesPanel.cs` или `AdministratorSettingsPanel.cs`.

Конструктор открывает макет без подключения к оборудованию и базам. Данные в
таблицах, строки настроек и сигналы из конфигурации появляются при запуске.
Проверяйте изменения расположения на разных размерах окна через `InterfacePreview`.

В классическом решении включены все проекты приложения, проверки и FixtureHost.
FixtureHost — средство тестирования; в производственный комплект не включается.

Сборка из терминала в корне проекта:

```powershell
dotnet restore PackLabelling.sln
dotnet build PackLabelling.sln -c Release
dotnet run --project tests/PackLabelling.Checks -c Release --no-build
```

Полный комплект Windows с соседними папками Service / WinForms / LabelConvert:

```powershell
pwsh -File scripts/publish-windows.ps1
```

Проверенные открытые шрифты и OFL-лицензии включены в assets/fonts/files;
их источники и SHA256 записаны в assets/fonts/sources.json.

## Изменения этой ревизии

Обмен ПЛК использует протокол 4 с эхо счётчика и циклом 100 мс. Приложение и FB
обновляются вместе. Схема DB остаётся layout 2, 352 байта. Подключение и состав
блоков описаны в plc/labeller-s7/README.md. Компиляция в вашей TIA и проверка
на физическом CPU выполняются отдельно.

Привязки MXL и пользовательские подстановки описаны в docs/preview-field-bindings.md.
Рабочие макеты по умолчанию размещаются в C:\ProgramData\PackLabelling\Templates.
Исходные MXL не перезаписываются редактором.
