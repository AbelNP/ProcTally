@echo off
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /codepage:65001 /optimize+ /warn:4 /platform:x64 /target:winexe /win32manifest:src\app.manifest /out:ProcTally.exe src\*.cs
exit /b %errorlevel%
