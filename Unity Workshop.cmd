@echo off
rem Double-cliquez sur ce fichier pour demarrer Unity Workshop (le navigateur s'ouvre tout seul).
rem Premiere utilisation : lancez d'abord "Installer Unity Workshop.cmd".
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Start-Workshop.ps1" %*
if errorlevel 1 pause
