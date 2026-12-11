# CS2 Panel - portable installer (called by Install.cmd / Uninstall.cmd)
param([string]$mode = 'install')
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:LOCALAPPDATA 'CS2Panel'
$lnk  = Join-Path ([Environment]::GetFolderPath('Programs')) 'CS2 Panel.lnk'

Get-Process CS2Panel -ErrorAction SilentlyContinue | Stop-Process -Force
# Also close the panel's Edge window (in older versions it could hold the server port)
Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" |
    Where-Object { $_.CommandLine -like '*CS2Panel\edge-profile*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 800

if ($mode -eq 'uninstall') {
    Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name CS2Panel -ErrorAction SilentlyContinue
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steam) {
        $libs = @($steam) + (Select-String -Path "$steam\steamapps\libraryfolders.vdf" -Pattern '"path"\s+"([^"]+)"' -ErrorAction SilentlyContinue |
            ForEach-Object { $_.Matches[0].Groups[1].Value -replace '\\\\', '\' })
        foreach ($l in $libs) {
            Remove-Item "$l\steamapps\common\Counter-Strike Global Offensive\game\csgo\cfg\gamestate_integration_cs2panel.cfg" -ErrorAction SilentlyContinue
        }
    }
    Remove-Item $lnk -ErrorAction SilentlyContinue
    Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host 'CS2 Panel removed.'
    return
}

# Copy the files (records, settings and debug files are left alone)
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'app\*') $dest -Recurse -Force
# Remove the "blocked" mark of a zip downloaded from the internet, otherwise Windows shows a warning
Get-ChildItem $dest -Recurse -File | Unblock-File

# Start menu shortcut
$sh = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
$sh.TargetPath = "$dest\CS2Panel.exe"; $sh.WorkingDirectory = $dest; $sh.Description = 'CS2 Panel'; $sh.Save()

# Start the program: it sets up autostart with Windows and the CS2 config itself
Start-Process "$dest\CS2Panel.exe"
Write-Host ''
Write-Host 'CS2 Panel installed!'
Write-Host " - Folder: $dest"
Write-Host ' - In the Start menu: "CS2 Panel"'
Write-Host ' - Starts with Windows; the panel opens when CS2 starts.'
Write-Host ' - If CS2 is running, restart the game once.'
