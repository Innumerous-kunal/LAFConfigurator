@echo off
setlocal
cd /d "%~dp0"
echo 1   Use SectionViewRules.csv (default)
echo 2   All four components
echo 3   Block and bracket only
echo 4   Base only
echo 5   Run planning tests without starting SOLIDWORKS
set "choice="
set /p "choice=Choose 1-5 [1]: "
setlocal EnableDelayedExpansion
set "flags="
if not defined choice goto run
if "!choice!"=="1" goto run
if "!choice!"=="2" set "flags=1111"
if "!choice!"=="3" set "flags=0101"
if "!choice!"=="4" set "flags=0000"
if "!choice!"=="5" set "flags=--test"
if not defined flags (
 echo Invalid choice
 pause
 exit /b 1
)
:run
dotnet run --project Sections.csproj -- !flags! >LastRun.log 2>&1
set "result=!errorlevel!"
type LastRun.log
echo Log saved to LastRun.log
pause
exit /b !result!
