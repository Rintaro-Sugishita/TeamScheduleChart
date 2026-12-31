@echo off
rem Build and start TeamScheduleChart. Arguments are passed to the app.
cd /d "%~dp0"
dotnet run --project TeamScheduleChart -- %*
if errorlevel 1 pause
