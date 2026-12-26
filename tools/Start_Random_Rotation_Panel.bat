@echo off
setlocal
pushd "%~dp0" || exit /b 1
start "" "http://127.0.0.1:10722/"
python "%~dp0bf1_random_rotation.py" --port 10722 --upstream http://127.0.0.1:10721
set "result=%errorlevel%"
popd
if not "%result%"=="0" pause
exit /b %result%
