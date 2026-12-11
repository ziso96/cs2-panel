@echo off
title CS2 Panel - Silmek
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" uninstall
pause
