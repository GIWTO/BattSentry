@echo off
setlocal
cd /d "%~dp0"

set "DOTNET=C:\Users\wang\AppData\Local\mise\dotnet-root\dotnet.exe"
set "ISCC=D:\scoop\apps\inno-setup\current\ISCC.exe"

echo ============================================================
echo   BattSentry [电量哨兵] 一键构建与打包脚本
echo ============================================================

echo [1/3] 正在发布 App 本体 (开启 Trimming 裁剪与冗余剔除)...
"%DOTNET%" publish src\BattSentry.App\BattSentry.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -o publish
if errorlevel 1 (
    echo [错误] App 编译发布失败！
    pause
    exit /b 1
)

echo.
echo [2/3] 正在生成绿色便携免安装包 (.zip)...
python -c "import os, zipfile; zf = zipfile.ZipFile(r'..\BattSentry-v1.0.0-windows-x64.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=9); kl={'zh-CN','zh-TW','en-us'}; [zf.write(os.path.join(r,f), os.path.relpath(os.path.join(r,f), 'publish')) for r,_,fs in os.walk('publish') if not (os.path.relpath(r,'publish')!='.' and ('-' in os.path.relpath(r,'publish').split(os.sep)[0] or len(os.path.relpath(r,'publish').split(os.sep)[0])==2) and os.path.relpath(r,'publish').split(os.sep)[0] not in kl) for f in fs if not f.endswith('.pdb')]; zf.close()"

echo.
echo [3/3] 正在生成 Inno Setup 现代化轻量安装包 (LZMA2 Ultra)...
"%ISCC%" installer.iss
if errorlevel 1 (
    echo [错误] 安装包编译失败！
    pause
    exit /b 1
)

echo.
echo ============================================================
echo   构建完成！产物位于根目录:
echo   - 安装包: ..\BattSentry-Setup.exe (~18MB)
echo   - 绿色包: ..\BattSentry-v1.0.0-windows-x64.zip (~25MB)
echo ============================================================
pause
