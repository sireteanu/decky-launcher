@echo off
rem Builds DeckyLauncher.exe with the compiler that ships inside Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:DeckyLauncher.exe /win32icon:src\app.ico /resource:src\app.ico,app.ico /win32manifest:src\app.manifest /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll src\*.cs
pause
