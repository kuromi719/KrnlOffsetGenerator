@echo off
setlocal
cd /d "%~dp0"
dotnet run --project "src\KrnlOffsetGenerator.App\KrnlOffsetGenerator.App.csproj"
if errorlevel 1 pause
endlocal
