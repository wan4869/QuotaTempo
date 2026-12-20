param([Parameter(Mandatory)][string]$Destination,[switch]$AppOnly)
$ErrorActionPreference='Stop'
$before=@{}
foreach($key in 'PATH','LIB','CARGO_HOME','RUSTUP_HOME','RUSTUP_TOOLCHAIN','CARGO_TARGET_DIR'){
    $before[$key]=[Environment]::GetEnvironmentVariable($key,'Process')
}
try {
    . (Join-Path $PSScriptRoot 'env.ps1')
    & cargo.exe build --release --locked --manifest-path (Join-Path $PSScriptRoot 'Cargo.toml')
    if ($LASTEXITCODE -ne 0) { throw 'Rust build failed. Existing files are intact.' }
    $release=Join-Path $env:CARGO_TARGET_DIR 'release'
    Copy-Item -LiteralPath (Join-Path $release 'quota-desk.exe') -Destination (Join-Path $Destination 'CodexQuotaDesk.exe') -Force
    Copy-Item -LiteralPath (Join-Path $release 'quota_engine.dll') -Destination $Destination -Force
    if (!$AppOnly) {
        Copy-Item -LiteralPath (Join-Path $release 'quota-watcher.exe') -Destination (Join-Path $Destination 'CodexGuardian.Watcher.exe') -Force
    }
} finally {
    foreach($key in $before.Keys){[Environment]::SetEnvironmentVariable($key,$before[$key],'Process')}
}

