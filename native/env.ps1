# Use the installed toolchain without changing the user's PATH or rustup defaults.
$ErrorActionPreference='Stop'
$toolchain=$env:QUOTA_TOOLCHAIN
if (!$toolchain -and (!(Get-Command cargo.exe -ErrorAction SilentlyContinue) -or !(Get-Command rc.exe -ErrorAction SilentlyContinue))) {
    $hint=Join-Path $PSScriptRoot 'toolchain.local.txt'
    if(Test-Path -LiteralPath $hint){$toolchain=(Get-Content -LiteralPath $hint -Raw -Encoding UTF8).Trim()}
    if(!$toolchain){throw 'Install Rust x64 MSVC or set QUOTA_TOOLCHAIN.'}
}
if ($toolchain) {
    $rust=Get-ChildItem -LiteralPath "$toolchain\rustup\toolchains" -Directory -Filter '*-x86_64-pc-windows-msvc' | Sort-Object Name -Descending | Select-Object -First 1
    $vc=Get-ChildItem -LiteralPath "$toolchain\msvc\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1
    $sdk="$toolchain\windows-sdk\microsoft.windows.sdk.cpp.x64\c"
    $rc=Get-ChildItem -LiteralPath "$toolchain\windows-sdk\microsoft.windows.sdk.cpp\c\bin" -Directory -Filter "10.*" | Sort-Object Name -Descending | Select-Object -First 1
    $env:PATH="$($rust.FullName)\bin;$($vc.FullName)\bin\Hostx64\x64;$($rc.FullName)\x64;$env:PATH"
    $env:LIB="$($vc.FullName)\lib\x64;$sdk\um\x64;$sdk\ucrt\x64;$env:LIB"
    $env:RUSTUP_HOME="$toolchain\rustup"
    $env:RUSTUP_TOOLCHAIN=$rust.Name
    $env:CARGO_HOME="$toolchain\cargo"
}
$env:CARGO_TARGET_DIR=[IO.Path]::GetFullPath("$PSScriptRoot\target")


