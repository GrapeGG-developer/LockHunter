@echo off
REM LockHunter Relay — запуск на всегда-включённом ПК (слушает 0.0.0.0:8080)
set ASPNETCORE_URLS=http://0.0.0.0:8080
cd /d "%~dp0"
start "LockHunter Relay" LockHunter.Relay.exe
echo Relay запущен: http://localhost:8080/health
pause
