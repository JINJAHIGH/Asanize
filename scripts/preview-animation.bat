@echo off
setlocal DisableDelayedExpansion
pushd "%~dp0.."
python -m asanize.release --preview
if errorlevel 1 goto failed
call build\Asanize_PREVIEW.cmd
popd
exit /b 0
:failed
echo Animation preview could not start.
popd
pause
exit /b 1
