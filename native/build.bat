@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"
if not exist bin mkdir bin

set "WINDRES="
for /f "delims=" %%i in ('where windres 2^>nul') do if not defined WINDRES set "WINDRES=%%i"
set "RC="
for /f "delims=" %%i in ('where rc.exe 2^>nul') do if not defined RC set "RC=%%i"
if not defined RC if exist "D:\Windows Kits\10\bin\10.0.17763.0\x64\rc.exe" set "RC=D:\Windows Kits\10\bin\10.0.17763.0\x64\rc.exe"

set "ISCC="
for /f "delims=" %%i in ('where ISCC.exe 2^>nul') do if not defined ISCC set "ISCC=%%i"
if not defined ISCC if exist "D:\scoop\apps\inno-setup\current\ISCC.exe" set "ISCC=D:\scoop\apps\inno-setup\current\ISCC.exe"
if not defined ISCC if exist "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" set "ISCC=C:\Program Files (x86)\Inno Setup 6\ISCC.exe"

set "CC_CMD="
where zig >nul 2>&1
if not errorlevel 1 set "CC_CMD=zig cc -target x86_64-windows-gnu"
if not defined CC_CMD (
    where gcc >nul 2>&1
    if not errorlevel 1 set "CC_CMD=gcc"
)
if not defined CC_CMD (
    echo [ERROR] Neither zig nor gcc was found in PATH.
    exit /b 1
)

echo ============================================================
echo   BattSentry Pure Native Build Script
echo   Compiler: %CC_CMD%
echo ============================================================

echo [1/4] Building resources, BattSentry.App.exe and BattSentry.Cli.exe...
set "RES_ARG="
if defined WINDRES (
    "%WINDRES%" src\app.rc -O coff -o bin\app.res
    if errorlevel 1 exit /b 1
    set "RES_ARG=bin\app.res"
) else if defined RC (
    "%RC%" /nologo /fo bin\app.res src\app.rc
    if errorlevel 1 exit /b 1
    set "RES_ARG=bin\app.res"
)

%CC_CMD% -std=c17 -Os -s -Wall -Wno-unused-function -Wl,--subsystem,windows ^
  src/hid_win32.c src/protocols.c src/config_mgr.c src/icon_raster.c src/ui_panel.c src/app_main.c %RES_ARG% ^
  -o bin/BattSentry.App.exe -luser32 -lgdi32 -lshell32 -ladvapi32 -lkernel32 -lm
if errorlevel 1 exit /b 1

%CC_CMD% -std=c17 -Os -s -Wall -Wno-unused-function ^
  src/hid_win32.c src/protocols.c src/config_mgr.c src/cli_main.c ^
  -o bin/BattSentry.Cli.exe -luser32 -lshell32 -ladvapi32 -lkernel32 -lm
if errorlevel 1 exit /b 1

if exist bin\app.res del /f /q bin\app.res
copy /y ..\app.ico bin\app.ico >nul

echo [2/4] Updating root BattSentry.Cli.exe...
copy /y bin\BattSentry.Cli.exe ..\BattSentry.Cli.exe >nul

echo [3/4] Packaging portable zip (BattSentry-v1.0.0-windows-x64.zip)...
python -c "import zipfile; zf = zipfile.ZipFile(r'..\BattSentry-v1.0.0-windows-x64.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=9); zf.write(r'bin\BattSentry.App.exe', 'BattSentry.App.exe'); zf.write(r'bin\app.ico', 'app.ico'); zf.close()"
if errorlevel 1 exit /b 1

echo [4/4] Building Inno Setup installer (BattSentry-Setup.exe)...
if defined ISCC (
    pushd ..\csharp
    "%ISCC%" installer.iss
    popd
) else (
    echo [INFO] ISCC.exe not found, skipping installer build.
)

echo.
echo ============================================================
echo   Build complete! Outputs in repo root:
echo   - Installer: ..\BattSentry-Setup.exe
echo   - Portable:  ..\BattSentry-v1.0.0-windows-x64.zip
echo   - CLI:       ..\BattSentry.Cli.exe
echo ============================================================
