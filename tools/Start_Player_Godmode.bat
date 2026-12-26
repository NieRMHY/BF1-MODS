@echo off
setlocal
pushd "%~dp0" || exit /b 1
python -X utf8 "%~dp0bf1_player_godmode.py" %*
set "result=%errorlevel%"
popd
if not "%result%"=="0" pause
exit /b %result%
