@echo off
rem Builds the native bridge as 32-bit (x86): a release DLL and a debug DLL with the raw memory commands.
setlocal
set VSDIR=C:\Program Files\Microsoft Visual Studio\18\Community
call "%VSDIR%\VC\Auxiliary\Build\vcvars32.bat" >nul || (echo vcvars32.bat not found - is the C++ workload installed? & exit /b 1)
cd /d "%~dp0"
if not exist build\obj\release mkdir build\obj\release
if not exist build\obj\debug mkdir build\obj\debug
if not exist build\obj\injector mkdir build\obj\injector

set FLAGS=/nologo /std:c++17 /O2 /EHa /MT /W3 /LD /MP /DNOMINMAX /D_CRT_SECURE_NO_WARNINGS

cl %FLAGS% src\*.cpp /Fo:build\obj\release\ /Fe:build\DishonoredBridge.dll /link /MACHINE:X86 || exit /b 1
cl %FLAGS% /DDH_DEBUG_COMMANDS src\*.cpp /Fo:build\obj\debug\ /Fe:build\DishonoredBridge.Debug.dll /link /MACHINE:X86 || exit /b 1
cl /nologo /O2 /MT /W3 /D_CRT_SECURE_NO_WARNINGS /DUNICODE /D_UNICODE injector\injector.cpp /Fo:build\obj\injector\ /Fe:build\injector.exe /link /MACHINE:X86 || exit /b 1
echo build OK: %~dp0build
