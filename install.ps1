# Builds the widget, installs it in %LOCALAPPDATA%\Programs\ClaudeTaskbar, enables start with
# Windows and (re)starts it. Run again after changing the code to update the installed copy.
# (Changes to config.jsonc don't need this: the widget re-reads that file by itself.)
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\ClaudeTaskbar'
$exe = Join-Path $target 'ClaudeTaskbar.exe'
$config = Join-Path $PSScriptRoot 'config.jsonc'

# Ask a running copy to close cleanly (it puts Claude's own taskbar button back).
if (Test-Path $exe) { & $exe --exit; Start-Sleep -Milliseconds 1500 }
Get-Process ClaudeTaskbar -ErrorAction SilentlyContinue | Stop-Process -Force

dotnet publish "$PSScriptRoot\ClaudeTaskbar.csproj" -c Release -o $target -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

# The widget reads config.jsonc from this project folder; a copy next to the exe is the fallback.
Set-Content -Path (Join-Path $target 'config-path.txt') -Value $config -Encoding UTF8
Copy-Item $config (Join-Path $target 'config.jsonc') -Force

# Start with Windows: a per-user logon task (\ClaudeTaskbar in Task Scheduler, no admin needed).
# It also removes the Run key entry used by older versions, which Explorer could skip silently.
$p = Start-Process $exe -ArgumentList '--autostart', 'on' -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "start with Windows not set up: see $env:LOCALAPPDATA\ClaudeTaskbar\widget.log" }

# Start through Explorer so the widget gets a clean environment, like at logon.
Start-Process explorer.exe -ArgumentList "`"$exe`""
Write-Output "Installed and started: $exe"
Write-Output "Configuration file: $config"
