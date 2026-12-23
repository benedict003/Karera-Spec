@echo off
rem Karera FullMap Editor launcher.
rem Starts the local editor server and opens the editor window in the browser.
cd /d "%~dp0"
where node >nul 2>nul
if errorlevel 1 (
  echo Node.js was not found. Install Node.js 18 or newer, then run this file again.
  pause
  exit /b 1
)
node server.js
if errorlevel 1 pause
