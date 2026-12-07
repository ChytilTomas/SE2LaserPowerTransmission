@echo off
rem Double-click to start Space Engineers 2 (Steam) with the Laser Power plugin and mod.
rem A plugin is unsigned code with full access to your PC: only run it if you trust the sender.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0launch.ps1"
if errorlevel 1 pause
