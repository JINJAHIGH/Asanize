@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
set "PYTHONUTF8=1"
pushd "%~dp0" || exit /b 1
python scripts\build.py %*
set "BUILD_EXIT=%errorlevel%"
popd
pause
exit /b %BUILD_EXIT%
