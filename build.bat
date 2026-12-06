@echo off
rem Builds DropDeck.exe with the C# compiler that ships with Windows (.NET Framework 4.8). No SDK needed.
rem   build.bat        builds DropDeck.exe
rem   build.bat test   also builds and runs the logic tests (what GitHub runs)
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set REFS=/r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll
set RES=/resource:config.default.json,config.default.json /resource:ytdlp-sites.txt.gz,ytdlp-sites.txt.gz

"%CSC%" /nologo /target:winexe /optimize+ /out:DropDeck.exe /win32icon:DropDeck.ico /win32manifest:app.manifest %RES% %REFS% src\*.cs || goto :fail
echo Built DropDeck.exe
if /i not "%~1"=="test" exit /b 0

"%CSC%" /nologo /target:exe /out:tests\Tests.exe /main:DropDeck.TestMain %RES% %REFS% src\*.cs tests\Tests.cs || goto :fail
tests\Tests.exe || goto :fail
exit /b 0

:fail
echo.
echo Build failed.
if not defined CI pause
exit /b 1
