<#
.SYNOPSIS
  T3Lab MCP: connect Revit, AutoCAD, SketchUp, Archicad and Tekla Structures to your AI apps. One line in PowerShell:

      irm https://github.com/thanhtranarch/t3lab_mcp/releases/latest/download/install.ps1 | iex

  No admin rights, nothing to install first, no T3Lab Harness needed. It finds Python 3.8+ (or downloads the embeddable
  Python from python.org into %LOCALAPPDATA%\T3LabMCP\python), then runs t3lab-mcp.pyz of the same release: installs the
  add-in for every BIM app on this PC and adds the servers to every AI app it finds.

  With a command (default: install). Same words as t3lab-mcp.cmd afterwards:
      & ([scriptblock]::Create((irm https://github.com/thanhtranarch/t3lab_mcp/releases/latest/download/install.ps1))) install revit
      ... status | doctor | connect | update | remove
  Next to a downloaded t3lab-mcp.pyz and the zips (no internet):
      powershell -ExecutionPolicy Bypass -File install.ps1 install --source .
#>
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Words)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$env:PYTHONPATH = ""      # pyRevit sets a machine-wide PYTHONPATH that breaks other interpreters

$Pyz = "https://github.com/thanhtranarch/t3lab_mcp/releases/latest/download/t3lab-mcp.pyz"
$Data = Join-Path $env:LOCALAPPDATA "T3LabMCP"
$PyVersion = "3.12.10"
$PySha = @{
    amd64 = "4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3"
    arm64 = "3065efc3d382d1cda66757ac71ade11904fa6e350f5a97eb74811acd71ba5532"
}

function Test-Python($exe) {
    try {
        $out = & $exe -I -c "import sys; print('%d.%d|%s' % (sys.version_info[0], sys.version_info[1], sys.executable))" 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $out) { return $null }
        $parts = "$out".Trim().Split("|")
        if ([version]$parts[0] -ge [version]"3.8") { return $parts[1] }
    } catch { }
    return $null
}

function Find-Python {
    # the ones T3Lab set up first, then the py launcher, PATH, the usual folders (a Microsoft Store alias with no Python fails Test-Python)
    foreach ($exe in (Join-Path $Data "python\python.exe"), (Join-Path $env:APPDATA "T3LabRevit\python\python.exe")) {
        if (Test-Path $exe) { $p = Test-Python $exe; if ($p) { return $p } }
    }
    if ($env:T3LAB_MCP_OWN_PYTHON -eq "1") { return $null }      # tests: as on a PC without Python
    try {
        $out = & py -3 -I -c "import sys; print(sys.executable)" 2>$null
        if ($LASTEXITCODE -eq 0 -and $out) { $p = Test-Python "$out".Trim(); if ($p) { return $p } }
    } catch { }
    foreach ($name in "python", "python3") {
        $cmd = Get-Command $name -ErrorAction SilentlyContinue
        if ($cmd) { $p = Test-Python $cmd.Source; if ($p) { return $p } }
    }
    foreach ($dir in "$env:LOCALAPPDATA\Programs\Python\Python3*", "$env:ProgramFiles\Python3*", "C:\Python3*") {
        foreach ($d in (Get-Item $dir -ErrorAction SilentlyContinue | Sort-Object FullName -Descending)) {
            $p = Test-Python (Join-Path $d.FullName "python.exe")
            if ($p) { return $p }
        }
    }
    return $null
}

function Install-Python {
    # The registry names the machine's own CPU even when this PowerShell runs as x64 under emulation
    $cpu = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment").PROCESSOR_ARCHITECTURE
    $arch = if ($cpu -eq "ARM64") { "arm64" } else { "amd64" }
    $url = "https://www.python.org/ftp/python/$PyVersion/python-$PyVersion-embed-$arch.zip"
    $dir = Join-Path $Data "python"
    $zip = Join-Path $env:TEMP ("t3lab-python-" + [guid]::NewGuid().ToString("N") + ".zip")
    Write-Host "No Python 3.8+ on this PC: downloading $url (about 11 MB) into $dir"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $zip
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $PySha[$arch]) {
        Remove-Item $zip -Force
        throw "The Python download does not match its known SHA-256. Nothing was installed."
    }
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory -Force $dir | Out-Null
    Expand-Archive -Path $zip -DestinationPath $dir -Force
    Remove-Item $zip -Force
    $p = Test-Python (Join-Path $dir "python.exe")
    if (-not $p) { throw "The Python in $dir does not run. Install Python 3 from python.org, then run this again." }
    return $p
}

if ($env:OS -ne "Windows_NT") { throw "T3Lab MCP installs on Windows, where the BIM apps run." }
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$python = Find-Python
if (-not $python) { $python = Install-Python }
$app = if ($PSScriptRoot) { Join-Path $PSScriptRoot "t3lab-mcp.pyz" } else { "" }
$temp = ""
if (-not $app -or -not (Test-Path $app)) {
    $temp = Join-Path $env:TEMP ("t3lab-mcp-" + [guid]::NewGuid().ToString("N") + ".pyz")
    $app = $temp
    Invoke-WebRequest -UseBasicParsing -Uri $Pyz -OutFile $app
}
if (-not $Words) { $Words = @("install") }
& $python -I $app @Words
$code = $LASTEXITCODE
if ($temp) { Remove-Item $temp -Force -ErrorAction SilentlyContinue }
# "exit" would close the window of someone who pasted the one line
if ($PSCommandPath) { exit $code }
