@echo off
REM Build WeTextProcessing C API DLL for Windows (x64).
REM Pure ASCII on purpose: non-ASCII in .bat breaks under the OEM codepage.
setlocal

call "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 ( echo VCVARS_FAILED & exit /b 1 )

set CMAKE="C:\Program Files\CMake\bin\cmake.exe"
set SRC=C:\Users\Administrator\wetext-src\runtime
set BLD=C:\Users\Administrator\wetext-build

%CMAKE% -S %SRC% -B %BLD% -G "Visual Studio 17 2022" -A x64 ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DBUILD_SHARED_LIBS=0 ^
  -DBUILD_TESTING=OFF ^
  -DCMAKE_POLICY_VERSION_MINIMUM=3.5
if errorlevel 1 ( echo CONFIGURE_FAILED & exit /b 2 )

%CMAKE% --build %BLD% --config Release --target wetext_processor_c --parallel
if errorlevel 1 ( echo BUILD_FAILED & exit /b 3 )

echo BUILD_OK
dir /b /s %BLD%\*.dll
endlocal
