@echo off
setlocal
pushd "%~dp0" || exit /b 1
if /i "%~1"=="--wechat" if "%~2"=="" if exist "cloud-runtime\python.exe" if exist "XqcAnything.exe" (
    "cloud-runtime\python.exe" -I -B -X utf8 setup_wechat.py
    goto finished
)
where py.exe >nul 2>&1
if errorlevel 1 (
    python.exe -I -B -X utf8 install.py %*
) else (
    py.exe -3.11 -I -B -X utf8 install.py %*
)
:finished
set "result=%errorlevel%"
popd
if not "%result%"=="0" echo Setup failed. Check the messages above and the README.
if "%~1"=="" pause
exit /b %result%
