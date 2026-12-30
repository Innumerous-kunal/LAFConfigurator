@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "VLAF_EXE=%~dp0bin\Release\net10.0-windows\AssemblyReuse.exe"
powershell.exe -NoProfile -NonInteractive -Command "$running = Get-Process -Name AssemblyReuse -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $env:VLAF_EXE }; if ($running) { Write-Host ('AssemblyReuse is already running. Process ID: ' + ($running.Id -join ', ')); exit 42 }; exit 0"
if "%errorlevel%"=="42" (
 echo Wait for any generation to finish, close the previous AssemblyReuse window, then run this launcher again.
 pause
 exit /b 1
)
dotnet run --project AssemblyReuse.csproj -c Release
if errorlevel 1 (
 echo Launch failed. Check the error above and the setup in README.md.
 pause
 exit /b 1
)
