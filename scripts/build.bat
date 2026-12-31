@echo off
setlocal DisableDelayedExpansion
set "PYTHONUTF8=1"
pushd "%~dp0.." || exit /b 1
python -u scripts\build.py --pause %*
set "BUILD_EXIT=%errorlevel%"
popd
exit /b %BUILD_EXIT%
