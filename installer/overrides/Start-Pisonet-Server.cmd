@echo off
title Pisonet Server
cd /d "%~dp0"

REM The server listens on http://+:8080/ (all network cards). Windows lets it
REM bind only after the URL reservation exists. The setup adds that; if an
REM older install missed it, ask Windows for it here (one UAC prompt).
echo Starting the Pisonet server...
echo.
REM First try without --hold so a missing port reservation can be repaired
REM right away; the retry at the bottom keeps the reason on screen.
Pisonet.Server.exe --port 8080
if errorlevel 1 (
  echo.
  echo ---------------------------------------------------------------
  echo  The server could not start. The same details are in
  echo  server-error.log in this folder.
  echo ---------------------------------------------------------------
  echo.
  echo Trying to reserve port 8080 - Windows will ask for permission once...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "try { Start-Process -FilePath 'netsh.exe' -ArgumentList 'http','add','urlacl','url=http://+:8080/','user=Everyone' -Verb RunAs -Wait -WindowStyle Hidden -ErrorAction Stop; exit 0 } catch { exit 1 }" >nul 2>&1
  if not errorlevel 1 (
    echo Reserved. Starting the server again...
    Pisonet.Server.exe --port 8080 --hold
  ) else (
    echo.
    echo  Could not reserve port 8080 automatically.
    echo  Right-click "Pisonet server" and choose "Run as administrator",
    echo  or run this once in an administrator Command Prompt:
    echo    netsh http add urlacl url=http://+:8080/ user=Everyone
  )
  echo.
  if errorlevel 1 pause
)
