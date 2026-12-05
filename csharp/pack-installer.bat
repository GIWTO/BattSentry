@echo off
setlocal
cd /d "%~dp0\..\native"
call build.bat
pause
