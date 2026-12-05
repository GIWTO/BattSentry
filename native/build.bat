@echo off
setlocal
cd /d "%~dp0"
if not exist bin mkdir bin

set "RC=D:\Windows Kits\10\bin\10.0.17763.0\x64\rc.exe"
set "ISCC=D:\scoop\apps\inno-setup\current\ISCC.exe"

echo ============================================================
echo   BattSentry [电量哨兵] 纯原生极速版 一键编译与打包脚本
echo ============================================================

echo [1/4] 编译应用图标/清单资源与纯原生 App / CLI...
set "RES_ARG="
if exist "%RC%" (
    "%RC%" /nologo /fo bin\app.res src\app.rc
    if errorlevel 1 exit /b 1
    set "RES_ARG=bin\app.res"
)

zig cc -std=c17 -Os -s -Wall -Wno-unused-function -target x86_64-windows-gnu -Wl,--subsystem,windows ^
  src/hid_win32.c src/protocols.c src/config_mgr.c src/icon_raster.c src/ui_panel.c src/app_main.c %RES_ARG% ^
  -o bin/BattSentry.App.exe -luser32 -lgdi32 -lshell32 -ladvapi32 -lkernel32 -lm
if errorlevel 1 exit /b 1

zig cc -std=c17 -Os -s -Wall -Wno-unused-function -target x86_64-windows-gnu ^
  src/hid_win32.c src/protocols.c src/config_mgr.c src/cli_main.c ^
  -o bin/BattSentry.Cli.exe -luser32 -lshell32 -ladvapi32 -lkernel32 -lm
if errorlevel 1 exit /b 1

if exist bin\app.res del /f /q bin\app.res
copy /y ..\app.ico bin\app.ico >nul

echo [2/4] 更新根目录 CLI 产物 (BattSentry.Cli.exe)...
copy /y bin\BattSentry.Cli.exe ..\BattSentry.Cli.exe >nul

echo [3/4] 打包绿色便携免安装包 (BattSentry-v1.0.0-windows-x64.zip)...
python -c "import zipfile; zf = zipfile.ZipFile(r'..\BattSentry-v1.0.0-windows-x64.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=9); zf.write(r'bin\BattSentry.App.exe', 'BattSentry.App.exe'); zf.write(r'bin\app.ico', 'app.ico'); zf.close()"
if errorlevel 1 exit /b 1

echo [4/4] 编译 Inno Setup 安装包 (BattSentry-Setup.exe)...
if exist "%ISCC%" (
    pushd ..\csharp
    "%ISCC%" installer.iss
    popd
) else (
    echo [提示] 未找到 ISCC.exe，已跳过安装包生成。
)

echo.
echo ============================================================
echo   构建完成！产物位于根目录:
echo   - 安装包: ..\BattSentry-Setup.exe (~2.1MB)
echo   - 绿色包: ..\BattSentry-v1.0.0-windows-x64.zip (~143KB)
echo   - 命令行: ..\BattSentry.Cli.exe (~127KB)
echo ============================================================
