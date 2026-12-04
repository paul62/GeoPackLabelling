#requires -Version 5.1
#requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'

$queues = @(
    [pscustomobject]@{ Name = 'RollLabel';      Address = '192.168.10.210'; Width = 100; Height = 75 }
    [pscustomobject]@{ Name = 'PalletLabel_1'; Address = '192.168.10.215'; Width = 100; Height = 150 }
    [pscustomobject]@{ Name = 'PalletLabel_2'; Address = '192.168.10.220'; Width = 100; Height = 150 }
)
$rawPort = 9100
$dipsPerMillimetre = 96.0 / 25.4

function Select-Driver([string]$Caption) {
    do {
        $choice = Read-Host "$Caption (номер драйвера, 0 — выход)"
        $number = 0
        if ([int]::TryParse($choice, [ref]$number)) {
            if ($number -eq 0) { return }
            if ($number -ge 1 -and $number -le $drivers.Count) { return $drivers[$number - 1].Name }
        }
        Write-Host 'Выберите номер из списка.'
    } while ($true)
}

function Find-TcpPort([string]$Name) {
    Get-CimInstance -ClassName Win32_TCPIPPrinterPort | Where-Object Name -EQ $Name
}

function Assert-TcpPort([string]$Name, [string]$Address) {
    $port = Find-TcpPort $Name
    if (!$port -or $port.HostAddress -ne $Address -or $port.Protocol -ne 1 -or $port.PortNumber -ne $rawPort) {
        throw "Порт «$Name» отличается от ожидаемого RAW ${Address}:$rawPort."
    }
}

function Initialize-Queue($Spec, [string]$DriverName) {
    $queue = Get-Printer -Name $Spec.Name -ErrorAction SilentlyContinue
    if ($queue) {
        if ($queue.DriverName -ne $DriverName) {
            throw "В Windows уже есть очередь с именем «$($Spec.Name)» и другой конфигурацией."
        }
        Assert-TcpPort $queue.PortName $Spec.Address
        return
    }

    $portName = 'IP_' + $Spec.Address
    if (!(Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue)) {
        Add-PrinterPort -Name $portName -PrinterHostAddress $Spec.Address -PortNumber $rawPort
    }
    Assert-TcpPort $portName $Spec.Address
    Add-Printer -Name $Spec.Name -DriverName $DriverName -PortName $portName
}

function Test-MediaSize($Media, $Spec) {
    if (!$Media -or $null -eq $Media.Width -or $null -eq $Media.Height) { return $false }
    return ([Math]::Abs($Media.Width / $dipsPerMillimetre - $Spec.Width) -le 0.2) -and
           ([Math]::Abs($Media.Height / $dipsPerMillimetre - $Spec.Height) -le 0.2)
}

function Test-TicketMedia($Ticket, $Spec, $SupportedSizes) {
    $media = $Ticket.PageMediaSize
    if (Test-MediaSize $media $Spec) { return $true }
    if ($media -and $null -eq $media.Width -and $null -eq $media.Height -and $media.PageMediaSizeName) {
        $sameName = @($SupportedSizes | Where-Object PageMediaSizeName -EQ $media.PageMediaSizeName)
        if ($sameName.Count -eq 1) { return (Test-MediaSize $sameName[0] $Spec) }
    }
    return $false
}

function Set-QueueMedia($Spec) {
    $server = [System.Printing.LocalPrintServer]::new()
    $printQueue = $null
    try {
        $access = [System.Printing.PrintSystemDesiredAccess]::AdministratePrinter
        $printQueue = [System.Printing.PrintQueue]::new($server, $Spec.Name, $access)
        $previous = $printQueue.DefaultPrintTicket
        if (!$previous) { throw 'Драйвер не вернул параметры печати по умолчанию.' }

        $capabilities = $printQueue.GetPrintCapabilities()
        $sizes = $capabilities.PageMediaSizeCapability
        if (Test-TicketMedia $previous $Spec $sizes) { return }

        $media = $sizes | Where-Object { Test-MediaSize $_ $Spec } | Select-Object -First 1
        if (!$media) {
            $media = [System.Printing.PageMediaSize]::new(
                ($Spec.Width * $dipsPerMillimetre), ($Spec.Height * $dipsPerMillimetre))
        }

        $change = [System.Printing.PrintTicket]::new()
        $change.PageMediaSize = $media
        $validation = $printQueue.MergeAndValidatePrintTicket($previous, $change)
        if (!(Test-TicketMedia $validation.ValidatedPrintTicket $Spec $sizes)) {
            throw 'Драйвер не принимает этот размер через параметры печати Windows.'
        }

        try {
            $printQueue.DefaultPrintTicket = $validation.ValidatedPrintTicket
            $printQueue.Commit()
            $printQueue.Refresh()
            if (!(Test-TicketMedia $printQueue.DefaultPrintTicket $Spec $sizes)) {
                throw 'Драйвер не сохранил формат в параметрах печати по умолчанию.'
            }
        } catch {
            $reason = $_.Exception.Message
            try {
                $printQueue.DefaultPrintTicket = $previous
                $printQueue.Commit()
            } catch {
                throw "$reason Не удалось вернуть прежние параметры. Проверьте очередь в Windows."
            }
            throw $reason
        }
    } finally {
        if ($printQueue) { $printQueue.Dispose() }
        $server.Dispose()
    }
}

try {
    Import-Module PrintManagement
    $drivers = @(Get-PrinterDriver | Sort-Object Name -Unique)
    if ($drivers.Count -eq 0) { throw 'В Windows нет установленных драйверов печати.' }

    Write-Host 'Установленные драйверы Windows'
    for ($i = 0; $i -lt $drivers.Count; $i++) {
        Write-Host ('  {0}. {1}' -f ($i + 1), $drivers[$i].Name)
    }
    do {
        $mode = Read-Host '1 — один драйвер для всех, 2 — отдельный для каждой очереди, 0 — выход'
    } until ($mode -in '0', '1', '2')
    if ($mode -eq '0') { exit 0 }

    $driverNames = @{}
    $common = $null
    if ($mode -eq '1') {
        $common = Select-Driver 'Драйвер для всех трёх очередей'
        if (!$common) { exit 0 }
    }
    foreach ($spec in $queues) {
        $driverName = $common
        if (!$driverName) { $driverName = Select-Driver $spec.Name }
        if (!$driverName) { exit 0 }
        $driverNames[$spec.Name] = $driverName
    }

    Add-Type -AssemblyName System.Printing, ReachFramework
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PackLabelling.Setup
{
    public static class PrinterForms
    {
        private const uint PrinterAccessAdministerAndUse = 0x0000000C;
        private const int InsufficientBuffer = 122;
        private const int InvalidFormName = 1902;
        private const int FileNotFound = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct PrinterDefaults
        {
            public IntPtr DataType;
            public IntPtr DevMode;
            public uint DesiredAccess;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FormInfo
        {
            public uint Flags;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string Name;
            public int Width;
            public int Height;
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string name, out IntPtr printer, ref PrinterDefaults defaults);

        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr printer);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetForm(IntPtr printer, string name, uint level, IntPtr buffer,
            uint capacity, out uint required);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool AddForm(IntPtr printer, uint level, ref FormInfo form);

        private static FormInfo? ReadForm(IntPtr printer, string name)
        {
            uint required;
            if (GetForm(printer, name, 1, IntPtr.Zero, 0, out required))
                throw new InvalidOperationException("GetForm returned no form buffer.");

            int error = Marshal.GetLastWin32Error();
            if (error == InvalidFormName || error == FileNotFound)
                return null;
            if (error != InsufficientBuffer || required == 0)
                throw new Win32Exception(error);

            IntPtr buffer = Marshal.AllocHGlobal(checked((int)required));
            try
            {
                if (!GetForm(printer, name, 1, buffer, required, out required))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return (FormInfo)Marshal.PtrToStructure(buffer, typeof(FormInfo));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public static void Ensure(string queue, string name, int widthMillimetres, int heightMillimetres)
        {
            int width = checked(widthMillimetres * 1000);
            int height = checked(heightMillimetres * 1000);
            var defaults = new PrinterDefaults { DesiredAccess = PrinterAccessAdministerAndUse };
            IntPtr printer;
            if (!OpenPrinter(queue, out printer, ref defaults))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                FormInfo? existing = ReadForm(printer, name);
                if (!existing.HasValue)
                {
                    var form = new FormInfo
                    {
                        Name = name, Width = width, Height = height, Right = width, Bottom = height
                    };
                    if (!AddForm(printer, 1, ref form))
                    {
                        int error = Marshal.GetLastWin32Error();
                        existing = ReadForm(printer, name);
                        if (!existing.HasValue)
                            throw new Win32Exception(error);
                    }
                    else
                    {
                        existing = ReadForm(printer, name);
                    }
                }
                if (!existing.HasValue || existing.Value.Width != width || existing.Value.Height != height)
                    throw new InvalidOperationException("The saved Windows form has a different size: " + name);
            }
            finally
            {
                ClosePrinter(printer);
            }
        }
    }
}
'@

    $failures = 0
    foreach ($spec in $queues) {
        $formName = 'PackLabelling {0}x{1}' -f $spec.Width, $spec.Height
        try {
            Initialize-Queue $spec $driverNames[$spec.Name]
            [PackLabelling.Setup.PrinterForms]::Ensure($spec.Name, $formName, $spec.Width, $spec.Height)
        } catch {
            Write-Host "$($spec.Name) — $($_.Exception.Message)" -ForegroundColor Red
            $failures++
            continue
        }

        try {
            Set-QueueMedia $spec
            Write-Host "$($spec.Name) — $($spec.Address):$rawPort, $formName мм" -ForegroundColor Green
        } catch {
            Write-Host "$($spec.Name) — форма «$formName» создана. $($_.Exception.Message)" -ForegroundColor Yellow
            Write-Host 'Укажите этот размер в общих параметрах печати драйвера.'
            $failures++
        }
    }
    if ($failures -gt 0) { exit 1 }
} catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    exit 1
}
