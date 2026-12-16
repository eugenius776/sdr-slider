@echo off
rem Builds SdrSlider.exe with the C# compiler that is part of Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:SdrSlider.exe SdrSlider.cs
if errorlevel 1 (
  echo Build failed.
) else (
  echo Done: SdrSlider.exe
)
pause
