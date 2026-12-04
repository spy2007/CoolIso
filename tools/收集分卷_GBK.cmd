@echo off
rem ISO Splitter - Windows 镜像分卷分盘工具
rem Copyright (c) 2026 ISO Splitter contributors
rem SPDX-License-Identifier: MIT
rem
rem ============================================================
rem  分卷收集与安装引导（Windows 10/11 安装介质分盘用）
rem
rem  【为什么需要本脚本】
rem    微软官方文档（Split a Windows image file to span across
rem    multiple DVDs）明确说明：
rem      "Applying split image (.swm) files is only supported when
rem       all of the .swm files are in the same folder. This means
rem       for DVD deployment, you'll need to copy the files over to
rem       the destination PC before you can use Windows Setup."
rem    Win10/11 的安装程序不会像 Win7 那样提示「插入下一张盘」，
rem    因此必须先把各张盘上的 install*.swm 收集到硬盘同一目录，
rem    再用 setup /InstallFrom 指定该目录下的 install.swm。
rem
rem  【用法】
rem    1. 用 disc1 启动，进入 Windows 安装程序的语言选择页
rem    2. 按 Shift+F10 打开命令行
rem    3. 运行本脚本（在光盘根目录，或用完整路径调用）
rem    4. 按提示逐张换盘；每张盘放好后按 R
rem    5. 收齐后脚本自动启动 setup /InstallFrom
rem
rem  【参数】
rem    /W:<目录>   指定收集目录（默认 %SystemDrive%\_swm，即 X: 内存盘）
rem                也可直接把它作为第一个位置参数传进来
rem    /Q          静默模式：不等待按键，未收齐就退出
rem
rem  【注意】
rem    X: 是内存盘，容量有限；若装不下请用 /W: 指定硬盘目录，
rem    例如先用 diskpart 分区格式化 D:，再运行：
rem        收集分卷.cmd /W:D:\_swm
rem ============================================================
setlocal enabledelayedexpansion
chcp 936 >nul 2>&1
title 分卷收集

rem 本套盘的期望分卷总数。构建脚本会把它替换为 install.swm 头里的
rem TotalParts；若未替换则保持 SCAN，退化为「靠编号连续性判断」。
set "TOTAL=SCAN"

set "WORK=%SystemDrive%\_swm"
set "QUIET="

rem ---- 解析参数 ----
rem 注意：cmd.exe 默认把 = , ; 和空格当作参数分隔符，
rem 所以 /W=C:\dir 会被拆成两个参数。这里用 /W:C:\dir（冒号不是分隔符）。
:parseargs
if "%~1"=="" goto :argsdone
set "ARG=%~1"
if /i "!ARG:~0,3!"=="/W:" set "WORK=!ARG:~3!"
if /i "!ARG!"=="/Q" set "QUIET=1"
if /i not "!ARG:~0,1!"=="/" set "WORK=!ARG!"
shift
goto :parseargs
:argsdone

cls
echo ============================================================
echo   Windows 安装介质分卷收集
echo ============================================================
echo.
echo   本工具会把各张光盘上的 install.swm / install2.swm ...
echo   收集到同一个目录，然后启动 Windows 安装程序。
echo.
echo   收集目录: %WORK%
if /i not "%TOTAL%"=="SCAN" echo   需要分卷: 共 %TOTAL% 个
echo.
echo   提示: 若空间不足，可先退出，用下列方式重跑并指定其他目录
echo         收集分卷.cmd /W:D:\_swm
echo.

if not exist "%WORK%" md "%WORK%" 2>nul
if not exist "%WORK%" (
  echo [错误] 无法创建目录 %WORK%
  goto :fail
)

rem ---- 找 setup.exe ----
set "SETUP="
for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if not defined SETUP if exist "%%d:\sources\setup.exe" set "SETUP=%%d:\sources\setup.exe"
)
if not defined SETUP (
  for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
    if not defined SETUP if exist "%%d:\setup.exe" set "SETUP=%%d:\setup.exe"
  )
)

:scan
set "GOTNEW=0"

rem ---- 扫描所有盘符，复制尚未收集的分卷 ----
for %%d in (D E F G H I J K L M N O P Q R S T U V W Y Z) do (
  if exist "%%d:\sources\install.swm" (
    if not exist "%WORK%\install.swm" (
      echo   复制 install.swm  from %%d:
      copy /y "%%d:\sources\install.swm" "%WORK%\" >nul 2>&1
      if not errorlevel 1 set "GOTNEW=1"
    )
  )
  for %%n in (2 3 4 5 6 7 8 9) do (
    if exist "%%d:\sources\install%%n.swm" (
      if not exist "%WORK%\install%%n.swm" (
        echo   复制 install%%n.swm from %%d:
        copy /y "%%d:\sources\install%%n.swm" "%WORK%\" >nul 2>&1
        if not errorlevel 1 set "GOTNEW=1"
      )
    )
  )
)

rem ---- 检查是否收齐 ----
rem 优先用构建时写入的精确总数；否则退化为编号连续性判断。
rem 注意：批处理的标签不能写在 () 块内部（会导致"此时不应有 )"解析错误），
rem 所以这里把最多 9 卷的判断直接展开，不写循环、不写标签。
set "COMPLETE=1"
if not exist "%WORK%\install.swm" set "COMPLETE=0"
if /i not "%TOTAL%"=="SCAN" (
  if %TOTAL% GEQ 2 if not exist "%WORK%\install2.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 3 if not exist "%WORK%\install3.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 4 if not exist "%WORK%\install4.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 5 if not exist "%WORK%\install5.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 6 if not exist "%WORK%\install6.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 7 if not exist "%WORK%\install7.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 8 if not exist "%WORK%\install8.swm" set "COMPLETE=0"
  if %TOTAL% GEQ 9 if not exist "%WORK%\install9.swm" set "COMPLETE=0"
)

echo.
echo   目前已收集:
set "ANY=0"
if exist "%WORK%\install.swm" (echo      install.swm
  set "ANY=1")
for %%n in (2 3 4 5 6 7 8 9) do (
  if exist "%WORK%\install%%n.swm" echo      install%%n.swm
)
if "%ANY%"=="0" echo      （无）

if "%COMPLETE%"=="1" goto :ready

echo.
echo   [注意] 分卷尚未收齐，请插入下一张盘后按 R 继续扫描。
echo.
if defined QUIET (
  echo   静默模式：未收齐，退出。
  goto :fail
)
choice /c RQ /n /m "       按 R 重新扫描（换好盘后）/ 按 Q 放弃: " /t 300 /d R >nul 2>&1
if errorlevel 2 goto :fail
goto :scan

:ready
echo.
echo ============================================================
echo   分卷已收齐，准备启动 Windows 安装程序
echo ============================================================
echo.

if not defined SETUP (
  echo   [错误] 没找到 setup.exe
  echo          请把 disc1 留在光驱中（脚本需要它来启动安装）。
  goto :fail
)

echo   setup  : %SETUP%
echo   镜像   : %WORK%\install.swm
echo.
echo   接下来：在安装程序里选择「自定义：仅安装 Windows」，
echo           然后选中要安装的分区。
echo.
if not defined QUIET pause

start "" "%SETUP%" /InstallFrom:"%WORK%\install.swm"
echo.
echo 已启动安装程序，本窗口可以关闭。
if not defined QUIET pause
exit /b 0

:fail
echo.
echo 已退出。
if not defined QUIET pause
exit /b 1
