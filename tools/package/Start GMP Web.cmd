@echo off
rem GMP Web: starts the server and opens the page in your browser. Close this window to stop GMP Web.
title GMP Web
cd /d "%~dp0"
echo GMP Web is running at http://localhost:5080/
echo Close this window to stop it.
echo.
GmpWeb.exe --open %*
echo.
pause
