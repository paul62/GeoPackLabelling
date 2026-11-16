# Запуск в Windows

Интерфейс `WinForms\PackLabelling.WinForms.exe` работает с правами текущего пользователя. Его manifest содержит `asInvoker`; запуск от администратора для обычной работы не нужен. Не включайте в свойствах EXE/ярлыка пункт «Запускать эту программу от имени администратора».

## Скачанный ZIP / SmartScreen

1. Скачайте ZIP и соседний файл `.sha256` из одного релиза GitHub. Репозиторий закрытый: браузер должен быть авторизован под учётной записью с доступом.
2. Проверьте архив командой `Get-FileHash -Algorithm SHA256 -LiteralPath 'C:\Downloads\PackLabelling-v0.3.21-Windows-x64.zip'` и сравните результат с `.sha256`.
3. После проверки в свойствах ZIP отметьте «Разблокировать» и примените изменение. Альтернатива в PowerShell: `Unblock-File -LiteralPath 'C:\Downloads\PackLabelling-v0.3.21-Windows-x64.zip'`.
4. Распакуйте ZIP в новую папку, например `C:\PackLabelling`. Для существующей станции предварительно сохраните её LocalConfig и резервную копию локальной БД. Не заменяйте сохранённые StationId, пароли и настройки примерами из архива.
5. Запустите `Start-PackLabelling.cmd`. Сохранённый LocalConfig поддерживается для переноса; после сохранения на вкладке администратора основным источником становится защищённый реестр. Если старой папки нет, используйте восстановление доступа по ADMINISTRATOR-SETTINGS.md. Для совершенно новой станции без БД требуется первоначальная настройка SQL Server.

Снятие метки загрузки не добавляет цифровую подпись и не обходит Smart App Control, AppLocker или корпоративную политику. EXE пока не подписаны сертификатом доверенного издателя; отсутствие любых предупреждений SmartScreen не гарантируется. Самоподписанный сертификат этого не исправляет. Не отключайте Defender/SmartScreen/UAC глобально.

## Запрос UAC

«Разрешить этому приложению вносить изменения?» — запрос прав администратора. Он необходим при первоначальном создании БД с административными правами SQL/Windows, регистрации службы и изменении системных прав. Выполняйте эти действия при настройке, а затем запускайте интерфейс обычным пользователем. Переустановка службы при каждом запуске не нужна.

SQL-логин приложения и Windows-аккаунт службы — разные учётные записи. Для прав печати см. WINDOWS-PRINTER-SETUP.md.

Основания: [Microsoft Unblock-File](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/unblock-file), [SmartScreen и подпись приложений](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

## Вопросительные знаки вместо русского текста

В v0.3.1 кодировка UTF-8 задаётся в приложении, CMD и PowerShell. Запустите Check-Local-Database.cmd повторно: строки ПРОВЕРКА ПОДКЛЮЧЕНИЙ и StationId подтверждён должны читаться по-русски. Ранее заменённые символы в старом окне восстановить нельзя — нужен повторный запуск.

Для уже установленной v0.3.0 откройте CMD в папке программы и выполните:

```cmd
chcp 65001
Check-Local-Database.cmd
```

Если скрипт запускается из существующего окна Windows PowerShell 5.1, используйте согласованную кодировку перед его вызовом:

```powershell
$OutputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::InputEncoding = $OutputEncoding
[Console]::OutputEncoding = $OutputEncoding
& .\scripts\check-connections.ps1 -SkipRemote -SkipPlc
```

Эти команды относятся к текущему окну. Пересоздавать БД и менять язык для программ, не поддерживающих Unicode, не требуется.

Основания: [Microsoft Console.OutputEncoding](https://learn.microsoft.com/en-us/dotnet/api/system.console.outputencoding), [кодировки Windows PowerShell](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_character_encoding).

В v0.3.6 подтверждение UAC также нужно при открытии вкладки «Настройки». Обычная маркировка выполняется без повышения прав.
