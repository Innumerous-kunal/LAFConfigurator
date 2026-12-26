@echo off
setlocal
cd /d "%~dp0"
set "exe=%TEMP%\LafReuseTests-%RANDOM%.exe"
csc /nologo /out:"%exe%" ManufacturedReuse.cs Tests.cs
if errorlevel 1 exit /b 1
"%exe%"
set "result=%errorlevel%"
del "%exe%"
exit /b %result%
