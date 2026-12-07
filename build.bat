@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:LiteOnStudio.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll src\Scsi.cs src\Drive.cs src\Data.cs src\Ui.cs
pause
