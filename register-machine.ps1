# Instala em C:\Program Files e registra as classes COM em HKLM (precisa de admin):
#   - previa no painel de visualizacao (prevhost.exe so carrega handlers registrados na maquina
#     e nao consegue ler a pasta AppData do usuario)
#   - miniaturas nos icones
#   - colunas de detalhes (tempo, peso, filamento, plates, tamanho, conteudo)
# Uso (elevado): register-machine.ps1 -Src "<pasta bin>"   |   register-machine.ps1 -Remove
param([string]$Src, [switch]$Remove)
$ErrorActionPreference = "Stop"
$exts = ".3mf", ".stl", ".obj"
$dest = Join-Path $env:ProgramFiles "Bambu3DPreview"
$dll = Join-Path $dest "Bambu3DPreview.dll"
$schema = Join-Path $dest "Bambu3DPreview.propdesc"
$backup = "HKLM:\Software\Bambu3DPreview\OriginalHandlers"
$ph = "HKLM:\Software\Microsoft\Windows\CurrentVersion\PreviewHandlers"
$propHandlers = "HKLM:\Software\Microsoft\Windows\CurrentVersion\PropertySystem\PropertyHandlers"

$preview = @{ Clsid = "{7A3E5B1D-4C2F-4E8A-9B61-3D0F5C2A8E47}"; Class = "Bambu3DPreview.PreviewHandler"; Name = "Previa 3D (3MF/STL/OBJ)"; Shellex = "{8895b1c6-b41f-4c1c-a562-0d564250836f}" }
$thumb   = @{ Clsid = "{3B8E5A2C-6D41-4F7B-A9E2-51C0D7F4B913}"; Class = "Bambu3DPreview.ThumbnailProvider"; Name = "Miniaturas 3D (3MF/STL/OBJ)"; Shellex = "{e357fccd-a995-4576-b01f-234630154e96}" }
$props   = @{ Clsid = "{9C4D7E1A-2B58-4E36-8F0D-6A3B1C9E5D27}"; Class = "Bambu3DPreview.PropertyHandler"; Name = "Detalhes 3D (3MF/STL/OBJ)" }
$details = "prop:Bambu3DPreview.Content;Bambu3DPreview.Dimensions;Bambu3DPreview.Plates;Bambu3DPreview.PrintTime;Bambu3DPreview.Weight;Bambu3DPreview.Filament;System.Size;System.DateModified"

function Set-Shellex($ext, $key, $clsid) {
    $k = "HKLM:\Software\Classes\$ext\shellex\$key"
    if (Test-Path $k) {
        $cur = (Get-Item $k).GetValue("")
        if ($cur -and $cur -ne $clsid) { Set-ItemProperty $backup "$ext $key" $cur }
    } else { New-Item -Force $k | Out-Null }
    Set-ItemProperty $k "(default)" $clsid
}

function Restore-Shellex($ext, $key, $clsid) {
    $k = "HKLM:\Software\Classes\$ext\shellex\$key"
    if ((Test-Path $k) -and ((Get-Item $k).GetValue("") -eq $clsid)) {
        $orig = $null
        if (Test-Path $backup) {
            $b = Get-ItemProperty $backup -ErrorAction SilentlyContinue
            $orig = $b."$ext $key"
            if (-not $orig -and $key -eq $preview.Shellex) { $orig = $b.$ext } # instalacoes antigas
        }
        if ($orig) { Set-ItemProperty $k "(default)" $orig } else { Remove-Item $k -Force }
    }
}

function Register-Class($c) {
    $k = "HKLM:\Software\Classes\CLSID\$($c.Clsid)"
    if (-not (Test-Path $k)) { New-Item $k | Out-Null }
    Set-ItemProperty $k "(default)" $c.Name
    $ip = "$k\InprocServer32"
    if (-not (Test-Path $ip)) { New-Item $ip | Out-Null }
    Set-ItemProperty $ip "(default)" "C:\Windows\System32\mscoree.dll"
    Set-ItemProperty $ip "ThreadingModel" "Both"
    Set-ItemProperty $ip "Class" $c.Class
    Set-ItemProperty $ip "Assembly" "Bambu3DPreview, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"
    Set-ItemProperty $ip "RuntimeVersion" "v4.0.30319"
    Set-ItemProperty $ip "CodeBase" ("file:///" + $dll.Replace('\', '/'))
    return $k
}

Get-Process prevhost -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

if ($Remove) {
    foreach ($ext in $exts) {
        Restore-Shellex $ext $preview.Shellex $preview.Clsid
        Restore-Shellex $ext $thumb.Shellex $thumb.Clsid
        $pk = "$propHandlers\$ext"
        if ((Test-Path $pk) -and ((Get-Item $pk).GetValue("") -eq $props.Clsid)) { Remove-Item $pk -Force }
        $sfa = "HKLM:\Software\Classes\SystemFileAssociations\$ext"
        if ((Test-Path $sfa) -and ((Get-Item $sfa).GetValue("PreviewDetails") -eq $details)) {
            Remove-ItemProperty $sfa "PreviewDetails" -ErrorAction SilentlyContinue
            Remove-ItemProperty $sfa "FullDetails" -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path $schema) { Start-Process (Join-Path $dest "Viewer.exe") -ArgumentList "--unregister-schema", ('"' + $schema + '"') -Wait }
    Remove-Item "HKLM:\Software\Bambu3DPreview" -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($c in $preview, $thumb, $props) { Remove-Item "HKLM:\Software\Classes\CLSID\$($c.Clsid)" -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-ItemProperty $ph $preview.Clsid -ErrorAction SilentlyContinue
    Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
    return
}

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $Src "Bambu3DPreview.dll"), (Join-Path $Src "Viewer.exe"), (Join-Path $Src "Bambu3DPreview.propdesc") $dest -Force
if (-not (Test-Path $backup)) { New-Item -Force $backup | Out-Null }

# painel de visualizacao (roda no prevhost)
$k = Register-Class $preview
Set-ItemProperty "$k\InprocServer32" "ThreadingModel" "Apartment"
Set-ItemProperty $k "DisplayName" $preview.Name
Set-ItemProperty $k "AppID" "{6d2b5079-2f0b-48dd-ab7f-97cec514d30b}"
New-ItemProperty $k "DisableLowILProcessIsolation" -Value 1 -PropertyType DWord -Force | Out-Null
$cat = "$k\Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}"
if (-not (Test-Path $cat)) { New-Item -Force $cat | Out-Null }
Set-ItemProperty $ph $preview.Clsid $preview.Name

# miniaturas e colunas
Register-Class $thumb | Out-Null
Register-Class $props | Out-Null
Start-Process (Join-Path $dest "Viewer.exe") -ArgumentList "--register-schema", ('"' + $schema + '"') -Wait

# o Explorer so usa a associacao de maquina (HKLM)
foreach ($ext in $exts) {
    Set-Shellex $ext $preview.Shellex $preview.Clsid
    Set-Shellex $ext $thumb.Shellex $thumb.Clsid
    $pk = "$propHandlers\$ext"
    if (-not (Test-Path $pk)) { New-Item -Force $pk | Out-Null }
    Set-ItemProperty $pk "(default)" $props.Clsid
    $sfa = "HKLM:\Software\Classes\SystemFileAssociations\$ext"
    if (-not (Test-Path $sfa)) { New-Item -Force $sfa | Out-Null }
    $cur = (Get-Item $sfa).GetValue("PreviewDetails")
    if (-not $cur -or $cur -eq $details) {
        Set-ItemProperty $sfa "PreviewDetails" $details
        Set-ItemProperty $sfa "FullDetails" ("prop:System.PropGroup.Description;" + $details.Substring(5))
    }
}
