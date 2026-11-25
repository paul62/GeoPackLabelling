param([string]$SourceDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Fonts'), [switch]$ArialNarrow)
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -SourceDirectory "' + $SourceDirectory + '"'
    if ($ArialNarrow) { $arguments += ' -ArialNarrow' }
    $process = Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    exit $process.ExitCode
}
Add-Type -AssemblyName System.Drawing
if ($ArialNarrow) {
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = 'Выберите папку с лицензированными ARIALN.TTF, ARIALNB.TTF, ARIALNI.TTF и ARIALNBI.TTF'
    if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { throw 'Установка Arial Narrow отменена.' }
    $SourceDirectory = $dialog.SelectedPath
    $dialog.Dispose()
    $files = @('ARIALN.TTF','ARIALNB.TTF','ARIALNI.TTF','ARIALNBI.TTF') | ForEach-Object {
        $name = $_
        $file = Get-ChildItem -LiteralPath $SourceDirectory -File | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
        if ($null -eq $file) { throw "Не найден файл $name. Нужны все четыре начертания Arial Narrow." }
        $file
    }
} else {
    $files = @(Get-ChildItem -LiteralPath $SourceDirectory -Filter '*.ttf' -File -Recurse)
    if ($files.Count -eq 0) { throw 'Файлы TTF не найдены.' }
}
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class LabelFontNative {
    [DllImport("gdi32.dll", CharSet=CharSet.Unicode)] public static extern int AddFontResourceW(string path);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
}
'@
$fontDirectory = Join-Path $env:WINDIR 'Fonts'
$registry = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'
foreach ($file in $files) {
    $collection = New-Object System.Drawing.Text.PrivateFontCollection
    try {
        $collection.AddFontFile($file.FullName)
        $family = $collection.Families[0].Name
        if ($ArialNarrow -and $family -ne 'Arial Narrow') { throw "Файл $($file.Name) содержит $family, ожидался Arial Narrow." }
        if (-not $ArialNarrow -and $family -notin @('PT Sans Narrow','Roboto Condensed')) { throw "Неожиданный шрифт: $family" }
    } finally { $collection.Dispose() }
    $destination = Join-Path $fontDirectory $file.Name
    if (Test-Path -LiteralPath $destination) {
        if ((Get-FileHash -LiteralPath $destination).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw "Установлена другая версия $($file.Name). Удалите её штатно в параметрах Windows перед обновлением."
        }
    } else { Copy-Item -LiteralPath $file.FullName -Destination $destination }
    $valueName = if ($ArialNarrow) {
        switch ($file.BaseName.ToUpperInvariant()) {'ARIALN' {'Arial Narrow'} 'ARIALNB' {'Arial Narrow Bold'} 'ARIALNI' {'Arial Narrow Italic'} 'ARIALNBI' {'Arial Narrow Bold Italic'}}
    } else { $file.BaseName }
    New-ItemProperty -LiteralPath $registry -Name ($valueName + ' (TrueType)') -Value $file.Name -PropertyType String -Force | Out-Null
    if ([LabelFontNative]::AddFontResourceW($destination) -eq 0) { Write-Warning "Windows не подтвердила загрузку $($file.Name); перезагрузите компьютер." }
    Write-Host "Установлен: $family / $($file.Name)"
}
[UIntPtr]$result = [UIntPtr]::Zero
[void][LabelFontNative]::SendMessageTimeoutW([IntPtr]0xffff,0x001d,[UIntPtr]::Zero,[IntPtr]::Zero,2,2000,[ref]$result)
Write-Host 'Перезапустите PackLabelling и службу оборудования, чтобы обновить список шрифтов.'
