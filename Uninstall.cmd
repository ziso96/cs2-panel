@echo off
title CS2 Panel - Uninstall
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" uninstall
pause
