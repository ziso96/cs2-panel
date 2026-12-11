# CS2 Panel - portable qurasdirici (Install.cmd / Uninstall.cmd terefinden cagirilir)
param([string]$mode = 'install')
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:LOCALAPPDATA 'CS2Panel'
$lnk  = Join-Path ([Environment]::GetFolderPath('Programs')) 'CS2 Panel.lnk'

Get-Process CS2Panel -ErrorAction SilentlyContinue | Stop-Process -Force
# Panelin Edge pencereni de bagla (kohne versiyada server portunu tuta bilir)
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
    Write-Host 'CS2 Panel silindi.'
    return
}

# Fayllari kopyala (rekordlar, ayarlar ve debug fayllari toxunulmur)
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'app\*') $dest -Recurse -Force
# Internetden yuklenmis zip-in "bloklama" isaresini gotur, yoxsa Windows xeberdarliq verir
Get-ChildItem $dest -Recurse -File | Unblock-File

# Start menyusu qisayolu
$sh = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
$sh.TargetPath = "$dest\CS2Panel.exe"; $sh.WorkingDirectory = $dest; $sh.Description = 'CS2 Panel'; $sh.Save()

# Proqrami basla: ozu Windows-la avtomatik baslamani ve CS2 config-ini qurur
Start-Process "$dest\CS2Panel.exe"
Write-Host ''
Write-Host 'CS2 Panel qurasdirildi!'
Write-Host " - Qovluq: $dest"
Write-Host ' - Start menyusunda: "CS2 Panel"'
Write-Host ' - Windows acilanda ozu basliyir, CS2 acilanda panel acilir.'
Write-Host ' - CS2 aciqdirsa, oyunu bir defe yeniden basladin.'
