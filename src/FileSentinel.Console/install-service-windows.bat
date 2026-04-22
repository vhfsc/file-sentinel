@echo off
REM Install File Sentinel as a Windows Service
REM Run this script as Administrator

SET SERVICE_NAME=FileSentinel
SET DISPLAY_NAME=File Sentinel - AI File Organization
SET EXE_PATH=%~dp0FileSentinel.Console.exe --service

echo Installing %SERVICE_NAME%...
sc create %SERVICE_NAME% binPath= "%EXE_PATH%" start= auto displayname= "%DISPLAY_NAME%"
sc description %SERVICE_NAME% "AI-powered file organization service that watches folders, classifies documents, and organizes files automatically."
sc start %SERVICE_NAME%

echo.
echo Service installed and started.
echo To stop:   sc stop %SERVICE_NAME%
echo To remove: sc delete %SERVICE_NAME%
pause
