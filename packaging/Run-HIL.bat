@echo off
setlocal
cd /d "%~dp0"
if not exist "Hil.Desktop.exe" (
  echo HIL executable not found. Extract the entire Windows package first.
  pause
  exit /b 1
)
start "" "%~dp0Hil.Desktop.exe"
