@echo off
rem Builds ClaudeSessions.exe with the C# compiler that ships with Windows.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:"%~dp0ClaudeSessions.ico" /out:"%~dp0ClaudeSessions.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll "%~dp0ClaudeSessions.cs" "%~dp0Repos.cs" "%~dp0Update.cs"
