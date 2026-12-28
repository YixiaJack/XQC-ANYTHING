@echo off
setlocal
pushd "%~dp0" || exit /b 1
where py.exe >nul 2>&1
if errorlevel 1 (
    python.exe -I -B -X utf8 install.py %*
) else (
    py.exe -3.11 -I -B -X utf8 install.py %*
)
set "result=%errorlevel%"
popd
if not "%result%"=="0" echo Setup failed. Check the messages above and the README.
if "%~1"=="" pause
exit /b %result%
