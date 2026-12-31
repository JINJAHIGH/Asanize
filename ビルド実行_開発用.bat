@echo off
setlocal DisableDelayedExpansion
"%~dp0scripts\build.bat" --mode development %*
