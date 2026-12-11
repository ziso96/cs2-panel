@echo off
title CS2 Panel - Install
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" install
pause
