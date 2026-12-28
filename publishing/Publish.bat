@echo off
rem Wyslanie zmian (push) i publikacja wydania programu na GitHub (opis: Publish-Release.ps1). Argumenty, np. -DryRun, przekazywane do skryptu.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Publish-Release.ps1" %*
pause
