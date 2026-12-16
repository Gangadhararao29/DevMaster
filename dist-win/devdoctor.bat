@echo off
setlocal
set "SCRIPT_DIR=%~dp0"
if exist "%SCRIPT_DIR%devdoctor.exe" (
  "%SCRIPT_DIR%devdoctor.exe" %*
) else (
  node "%SCRIPT_DIR%devdoctor.cjs" %*
)
