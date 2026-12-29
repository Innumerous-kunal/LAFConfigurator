@echo off
setlocal
cd /d "%~dp0"
set "qty="
set /p "qty=Number of cutouts [1-4, Enter for 4]: "
if not defined qty set "qty=4"
setlocal EnableDelayedExpansion
for %%N in (1 2 3 4) do if "!qty!"=="%%N" goto startdemo
echo Enter 1, 2, 3 or 4.
pause
exit /b 1
:startdemo
dotnet run --project Cutout.csproj -- !qty! > LastRun.log 2>&1
set "result=!errorlevel!"
type LastRun.log
echo Log saved in LastRun.log
pause
exit /b !result!
