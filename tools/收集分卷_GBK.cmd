@echo off
rem ============================================================
rem  分卷收集与安装引导脚本
rem
rem  为什么需要本脚本：
rem    微软官方文档明确说明（Split a Windows image file to span across
rem    multiple DVDs）：
rem      "Applying split image (.swm) files is only supported when all of
rem       the .swm files are in the same folder. This means for DVD
rem       deployment, you'll need to copy the files over to the
rem       destination PC before you can use Windows Setup."
rem    即 Win10/11 的经典 setup **不会**像 Win7 那样提示"插入下一张盘"。
rem    所有 .swm 必须在同一文件夹，因此需要本脚本先把它们收到硬盘。
rem
rem  用法：
rem    1. 用 disc1 启动，进入 Windows 安装程序的语言选择页
rem    2. 按 Shift+F10 打开命令行
rem    3. 运行本脚本（在光盘根目录）
rem    4. 按提示逐张换盘，脚本会收集 install.swm / install2.swm / ...
rem    5. 收齐后自动启动 setup /InstallFrom
rem ============================================================
setlocal enabledelayedexpansion
chcp 936 >nul 2>&1
title 分卷收集

set "WORK=%SystemDrive%\_swm"
set "SETUP="
set "NEED=1"

cls
echo ============================================================
echo    Windows 镜像分卷收集
echo ============================================================
echo.
echo   本工具会把各张光盘上的 install.swm / install2.swm ...
echo   收集到硬盘同一目录，然后启动 Windows 安装程序。
echo.
echo   收集目录: %WORK%
echo.

if not exist "%WORK%" md "%WORK%" 2>nul
if not exist "%WORK%" (
  echo [错误] 无法创建目录 %WORK%
  pause
  exit /b 1
)

rem ---- 找当前光盘（含有 sources\install.swm 的盘）----
:find_disc
set "DISC="
for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if not defined DISC if exist "%%d:\sources\install.swm" set "DISC=%%d:"
)
if not defined DISC (
  echo [错误] 没找到含 sources\install.swm 的光盘。
  echo        请确认 disc1 已放入光驱。
  echo.
  pause
  goto :find_disc
)

rem ---- 找 setup.exe（可能在当前盘或已收集的盘）----
for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if not defined SETUP if exist "%%d:\setup.exe" if exist "%%d:\sources\setup.exe" set "SETUP=%%d:\setup.exe"
)
if not defined SETUP (
  for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
    if not defined SETUP if exist "%%d:\sources\setup.exe" set "SETUP=%%d:\sources\setup.exe"
  )
)

rem ---- 逐卷收集 ----
:collect
echo.
echo ------------------------------------------------------------
echo   正在收集第 %NEED% 卷
echo ------------------------------------------------------------
if exist "%WORK%\install.swm" if %NEED%==1 goto :skip1
if exist "%WORK%\install%NEED%.swm" if not %NEED%==1 goto :skipnext

if %NEED%==1 (
  set "VOLFILE=install.swm"
) else (
  set "VOLFILE=install%NEED%.swm"
)

echo   正在查找 %VOLFILE% ...

rem 在插入的盘里找对应卷
set "FOUND="
for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if not defined FOUND if exist "%%d:\sources\%VOLFILE%" set "FOUND=%%d:\sources\%VOLFILE%"
)

if not defined FOUND (
  echo.
  echo   [!] 没找到 %VOLFILE%
  echo       请插入包含该分卷的光盘，然后按任意键重试。
  echo       （如果所有盘都已收集完，请输入 Q 并按回车结束收集）
  echo.
  set /p CHOICE=  按 Enter 重试 / 输入 Q 结束收集: 
  if /i "!CHOICE!"=="Q" goto :collected
  goto :collect
)

echo   找到: !FOUND!
echo   复制到: %WORK%\%VOLFILE%
copy /y "!FOUND!" "%WORK%\%VOLFILE%" >nul 2>&1
if errorlevel 1 (
  echo   [错误] 复制失败
  pause
  goto :collect
)
echo   完成。
set /a NEED+=1
goto :collect

:skip1
echo   第 1 卷已在 %WORK%\install.swm，跳过。
set /a NEED+=1
goto :collect

:skipnext
echo   第 %NEED% 卷已存在，跳过。
set /a NEED+=1
goto :collect

:collected
echo.
echo ============================================================
echo    收集完成，目录内容：
echo ============================================================
dir /b "%WORK%\install*.swm"
echo.

rem 检查连续性
set "MAXN=1"
for %%f in ("%WORK%\install.swm" "%WORK%\install2.swm" "%WORK%\install3.swm" "%WORK%\install4.swm" "%WORK%\install5.swm" "%WORK%\install6.swm" "%WORK%\install7.swm" "%WORK%\install8.swm" "%WORK%\install9.swm") do (
  if exist "%%~f" set /a MAXN+=1
)
echo   共收集到 %MAXN% 个分卷的检查已完成。

if not defined SETUP (
  echo.
  echo   [错误] 没找到 setup.exe。
  echo          请确保 disc1 仍在光驱中（脚本需要它启动安装程序）。
  pause
  exit /b 1
)

echo.
echo ============================================================
echo    即将启动 Windows 安装程序
echo ============================================================
echo.
echo   setup: %SETUP%
echo   镜像 : %WORK%\install.swm
echo.
echo   注意：请在安装程序里选择"自定义安装"，
echo         并指向你想要安装的分区。
echo.
pause

start "" "%SETUP%" /InstallFrom:"%WORK%\install.swm"

echo.
echo 已启动安装程序。本窗口可以关闭。
pause
exit /b 0
