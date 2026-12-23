#requires -Version 7.3
# SPDX-License-Identifier: GPL-3.0-only
# Run on a Windows desktop with a clean profile. No shell association is changed.
param(
    [Parameter(Mandatory)][string]$LauncherDirectory,
    [Parameter(Mandatory)][string]$Sample
)
$ErrorActionPreference = 'Stop'

# Extension storage is shared across installations, independently of sandbox-data.
$component = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CMUmcl\components\schematic-preview'
if (Test-Path -LiteralPath $component) {
    throw 'Use a test profile without an existing CMUmcl preview extension directory.'
}

# MainWindowTitle alone cannot distinguish a login dialog from an open preview.
if (-not ('PreviewSmokeWindows' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class PreviewSmokeWindows {
    delegate bool Callback(IntPtr window, IntPtr unused);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback visit, IntPtr unused);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder title, int length);
    public static string[] Titles(int process, string closeTitle) {
        var titles = new List<string>();
        EnumWindows((window, unused) => {
            GetWindowThreadProcessId(window, out int id);
            if (id == process && IsWindowVisible(window) && IsWindowEnabled(window)) {
                var text = new StringBuilder(512);
                if (GetWindowText(window, text, text.Capacity) > 0) {
                    titles.Add(text.ToString());
                    if (text.ToString() == closeTitle) PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero);
                }
            }
            return true;
        }, IntPtr.Zero);
        return titles.ToArray();
    }
}
'@
}

function Start-PreviewClient([string]$Name) {
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $stage 'CMUmcl.exe'))
    $info.WorkingDirectory = $stage
    $info.UseShellExecute = $false
    if ($Name) { $info.ArgumentList.Add((Join-Path $stage $Name)) }
    $process = [Diagnostics.Process]::Start($info)
    $children.Add($process)
    return $process
}

function Wait-PreviewTitle([string]$Expected, [string]$Unexpected) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($client.HasExited) { throw "Original process exited with code $($client.ExitCode)." }
        $titles = [PreviewSmokeWindows]::Titles($client.Id, $null)
        if (($titles -like $Expected) -and (!$Unexpected -or !($titles -like $Unexpected))) { return }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    throw "Expected '$Expected' in original process. Visible windows: $($titles -join ', ')"
}

function Confirm-PreviewHandoff([string]$Name) {
    $sender = Start-PreviewClient $Name
    if (!$sender.WaitForExit(10000) -or $sender.ExitCode -ne 0) { throw "Failed to forward '$Name'." }
}

$children = [Collections.Generic.List[Diagnostics.Process]]::new()
$stage = [IO.Directory]::CreateTempSubdirectory('cmumcl-open-test-').FullName
try {
    # Copy the application payload only. Never copy the original launcher's data.
    Get-ChildItem -LiteralPath $LauncherDirectory -File |
        Where-Object { $_.Extension -eq '.dll' -or $_.Name -in 'CMUmcl.exe','CMUmcl.exe.config' } |
        Copy-Item -Destination $stage
    foreach ($folder in 'Assets','Licenses','runtimes','updater') {
        Copy-Item -LiteralPath (Join-Path $LauncherDirectory $folder) -Destination $stage -Recurse
    }
    $data = New-Item -ItemType Directory -Path (Join-Path $stage 'sandbox-data')
    # Keep extension feed checks offline using this copy's proxy settings.
    Set-Content -LiteralPath (Join-Path $data.FullName 'settings.json') -Value '{"proxyMode":2,"proxyHost":"127.0.0.1","proxyPort":1}'
    $first = '投影 一.litematic'
    $second = '投影 二.LITEMATIC'
    foreach ($name in $first,$second) { Copy-Item -LiteralPath $Sample -Destination (Join-Path $stage $name) }
    $client = Start-PreviewClient $first
    Wait-PreviewTitle "$first*CMUmcl*" '*NET48*登录*'
    Write-Output 'PASS cold start opens preview without login'
    Confirm-PreviewHandoff $second
    Wait-PreviewTitle "$second*CMUmcl*" "$first*"
    Write-Output 'PASS second file replaces preview in original process'
    Confirm-PreviewHandoff
    Wait-PreviewTitle '*NET48*登录*'
    Wait-PreviewTitle "$second*CMUmcl*"
    Write-Output 'PASS normal launch reaches login without disabling the preview'
    Confirm-PreviewHandoff $first
    Wait-PreviewTitle "$first*CMUmcl*" "$second*"
    Write-Output 'PASS double-click while login is open restores the requested file'
    $login = [PreviewSmokeWindows]::Titles($client.Id, $null) -like '*NET48*登录*'
    [void][PreviewSmokeWindows]::Titles($client.Id, $login[0])
    Wait-PreviewTitle "$first*CMUmcl*" '*NET48*登录*'
    $client.Refresh()
    if (!$client.CloseMainWindow() -or !$client.WaitForExit(5000) -or $client.ExitCode -ne 0) {
        throw 'Closing the last preview must end the client.'
    }
    Write-Output 'PASS closing login keeps preview alive and closing the last viewer exits'
}
finally {
    foreach ($child in $children) {
        if (!$child.HasExited) {
            [void]$child.CloseMainWindow()
            if (!$child.WaitForExit(3000)) { $child.Kill(); $child.WaitForExit() }
        }
        $child.Dispose()
    }
    $resolved = (Resolve-Path -LiteralPath $stage).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($resolved).StartsWith('cmumcl-open-test-') -and $resolved -eq $stage) {
        Remove-Item -LiteralPath $resolved -Force -Recurse
    }
}
