@echo off
chcp 65001 >nul
cd /d "%~dp0"
python "%~dp0bf1_entitygrid_fix.py" --all --wait-sec 5
echo.
pause
