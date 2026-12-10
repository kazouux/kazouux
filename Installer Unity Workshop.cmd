@echo off
rem Installe Git, le SDK .NET 10 et (si vous le souhaitez) Unity Hub et Claude Code, puis cree un raccourci sur le Bureau.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Install-Workshop.ps1" %*
pause
