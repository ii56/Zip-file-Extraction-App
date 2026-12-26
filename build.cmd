@echo off
rem Rebuilds ZipExtractor.exe with the C# compiler included in Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:ZipExtractor.exe /win32manifest:app.manifest /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll ZipExtractor.cs
