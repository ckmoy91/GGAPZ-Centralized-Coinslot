@echo off
title Pisonet Server - error
cd /d "%~dp0"
REM Only job: start the server so its window stays open with the reason.
REM The setup can only start programs hidden, so it asks for this via
REM PISONET_HOLD; opening this file by hand does the same thing.
set PISONET_HOLD=1
Pisonet.Server.exe --port 8080
