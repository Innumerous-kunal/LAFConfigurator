@echo off
setlocal
cd /d "%~dp0"
dotnet run --project AssemblyReuse.csproj -c Release
if errorlevel 1 (
 echo Launch failed. Check the .NET SDK and SwDir in README.md.
 pause
 exit /b 1
)
