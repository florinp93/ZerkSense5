$here = $PSScriptRoot
$installer = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
$env:PATH = "$installer;$env:PATH"
$vs = & "$installer\vswhere.exe" -latest -products * -property installationPath
if (-not $vs) { throw "Visual Studio 2022 is needed for the Windows SDK" }
$out = Join-Path $here "out"
$build = Join-Path $out "build"
New-Item -ItemType Directory -Force $out | Out-Null
$script = Join-Path $out "build.cmd"
@(
    "@echo off",
    "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul 2>&1 || exit /b 1",
    "set `"PATH=C:\Program Files\LLVM\bin;%PATH%`"",
    "cmake -S `"$here`" -B `"$build`" -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_C_COMPILER=clang-cl -DCMAKE_CXX_COMPILER=clang-cl -DCMAKE_LINKER=lld-link `"-DCMAKE_RUNTIME_OUTPUT_DIRECTORY=$out`" || exit /b 1",
    "cmake --build `"$build`" || exit /b 1"
) | Set-Content -Encoding ascii $script
$ErrorActionPreference = "Continue"
cmd /c "`"$script`" 2>&1"
if ($LASTEXITCODE -ne 0) { throw "Native overlay build failed" }
Get-Item (Join-Path $out "ZerkOverlay64.dll"), (Join-Path $out "ZerkVkLayer64.dll"), (Join-Path $out "ZerkVkLayer64.json"), (Join-Path $out "overlay_host.exe") | Select-Object Name, Length, LastWriteTime
