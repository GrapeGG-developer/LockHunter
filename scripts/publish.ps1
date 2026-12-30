# Публикация LockHunter для Windows (запускать на Windows с .NET SDK 9):
#   powershell -File scripts\publish.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

Write-Host "Публикация Desktop (win-x64, self-contained, папка — не single-file: иначе SxS-ошибки)…"
dotnet publish "$root\src\LockHunter.Desktop\LockHunter.Desktop.csproj" `
    -c Release -r win-x64 --self-contained true `
    -o "$root\publish\Desktop"

if (Test-Path "$root\installer\LockHunter.iss") {
    Write-Host "Готово: publish\Desktop. Инсталлятор собирается Inno Setup из installer\LockHunter.iss"
}
