#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$Test,
    [switch]$Package
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

$version = '1.0.3650.58'
$sha256 = '911A472128C82AC8BAA0C486C23342CC9DD6E7DC50D754E676726642CA065C60'
$nuget = "microsoft.web.webview2.$version.nupkg"
$url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/$nuget"
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$build = Join-Path $PSScriptRoot '.build'
$dist = Join-Path $PSScriptRoot 'dist\Shiguang'

function Expand-WebViewSdk {
    param([System.Collections.IDictionary]$Files)
    $cached = Join-Path $build $nuget
    if (-not (Test-Path -LiteralPath $cached -PathType Leaf)) {
        Write-Host "Fetching Microsoft.Web.WebView2 $version from NuGet..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $url -OutFile "$cached.partial" -UseBasicParsing
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath "$cached.partial").Hash -ne $sha256) {
            throw 'WebView2 package failed SHA-256 verification. Check your network and retry.'
        }
        [IO.File]::Move("$cached.partial", $cached)
    }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $cached).Hash -ne $sha256) {
        throw "Invalid cached WebView2 package. Remove '$cached' and retry."
    }

    $archive = [IO.Compression.ZipFile]::OpenRead($cached)
    try {
        foreach ($name in $Files.Keys) {
            $entry = $archive.GetEntry($Files[$name])
            if (!$entry) { throw "Missing SDK file: $($Files[$name])" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $build $name), $true)
        }
    } finally {
        $archive.Dispose()
    }
}

function Write-ShiguangPackage {
    param([string[]]$Files)
    # Never package extra files from a local run, such as WebView profiles.
    $zipName = 'Shiguang-win-x64.zip'
    $tempZip = Join-Path $build $zipName
    $zip = Join-Path $PSScriptRoot "dist\$zipName"
    $stream = [IO.File]::Create($tempZip)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($name in $Files) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $dist $name), $name)
            }
        } finally {
            $archive.Dispose()
        }
    } finally {
        $stream.Dispose()
    }
    [IO.File]::Copy($tempZip, $zip, $true)
    Write-Host "Packaged $zip"
}

Push-Location -LiteralPath $PSScriptRoot
try {
    if (-not (Test-Path -LiteralPath $compiler)) {
        throw 'Install .NET Framework 4.8 on 64-bit Windows to build Shiguang.'
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [void][IO.Directory]::CreateDirectory($build)
    $sdk = [ordered]@{
        'Microsoft.Web.WebView2.Core.dll'     = 'lib/net462/Microsoft.Web.WebView2.Core.dll'
        'Microsoft.Web.WebView2.WinForms.dll' = 'lib/net462/Microsoft.Web.WebView2.WinForms.dll'
        'WebView2Loader.dll'                  = 'build/native/x64/WebView2Loader.dll'
        'WebView2-LICENSE.txt'                = 'LICENSE.txt'
        'WebView2-NOTICE.txt'                 = 'NOTICE.txt'
    }
    Expand-WebViewSdk -Files $sdk

    $common = @(
        '/nologo', '/langversion:5', '/codepage:65001', '/platform:x64', '/optimize+',
        '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Web.dll',
        '/reference:System.Net.Http.dll', '/reference:System.Web.Extensions.dll',
        '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
        '/reference:.build\Microsoft.Web.WebView2.Core.dll',
        '/reference:.build\Microsoft.Web.WebView2.WinForms.dll'
    )
    foreach ($name in 'index.html', 'app.js', 'app.css', 'prints.svg', 'scroll.js', 'dragon.webp') {
        $common += "/resource:ui\$name,$name"
    }
    $sources = @(Get-ChildItem -LiteralPath src -Filter '*.cs' -File | ForEach-Object { "src\$($_.Name)" })
    & $compiler @common /target:winexe /main:Shiguang.Program /win32manifest:app.manifest /win32icon:ui\app.ico /out:.build\Shiguang.exe @sources
    if ($LASTEXITCODE -ne 0) { throw 'Application compilation failed.' }

    if ($Test) {
        $tests = @(Get-ChildItem -LiteralPath tests -Filter '*.cs' -File | ForEach-Object { "tests\$($_.Name)" })
        & $compiler @common /target:exe /main:Shiguang.RunTests /out:.build\Shiguang.Tests.exe @sources @tests
        if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
        & '.\.build\Shiguang.Tests.exe'
        if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    }

    [void][IO.Directory]::CreateDirectory($dist)
    $binaries = @('Shiguang.exe') + @($sdk.Keys)
    foreach ($name in $binaries) {
        Copy-Item -LiteralPath (Join-Path $build $name) -Destination $dist -Force
    }
    $docs = @('LICENSE', 'README.md')
    Copy-Item -LiteralPath $docs -Destination $dist -Force
    Write-Host "Built $dist\Shiguang.exe"
    if ($Package) { Write-ShiguangPackage -Files ($binaries + $docs) }
} finally {
    Pop-Location
}
