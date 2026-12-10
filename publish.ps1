#requires -Version 5.1
$ErrorActionPreference = 'Stop'

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed (exit $LASTEXITCODE)." }
}

$project = Join-Path $PSScriptRoot 'src\BillSystem\BillSystem.csproj'
$native = Join-Path $PSScriptRoot 'src\BillSystem.Installer'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).SelectSingleNode('//Version').InnerText.Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Expected a three-part version in $project."
}

$gcc = (Get-Command gcc.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$gcc) { throw 'Install x64 MinGW-w64 and add its bin directory to PATH.' }
$windres = Join-Path (Split-Path -Parent $gcc) 'windres.exe'
$target = & $gcc -dumpmachine
if ($LASTEXITCODE -ne 0 -or $target -notlike 'x86_64-w64-mingw32*' -or !(Test-Path -LiteralPath $windres -PathType Leaf)) {
    throw 'An x64 MinGW-w64 toolchain with gcc.exe and windres.exe is required.'
}

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

public static class BillSystemPayload
{
    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool CreateCompressor(uint algorithm, IntPtr routines, out IntPtr compressor);

    [DllImport("cabinet.dll", SetLastError = true)]
    private static extern bool Compress(IntPtr compressor, byte[] input, UIntPtr inputSize,
        [Out] byte[] output, UIntPtr outputSize, out UIntPtr compressedSize);

    [DllImport("cabinet.dll")]
    private static extern bool CloseCompressor(IntPtr compressor);

    public static void Write(string source, string destination)
    {
        const uint lzms = 5;
        IntPtr compressor;
        if (!CreateCompressor(lzms, IntPtr.Zero, out compressor))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            byte[] input = File.ReadAllBytes(source);
            byte[] output = new byte[checked(input.Length + input.Length / 8 + 65536)];
            UIntPtr compressedSize;
            if (!Compress(compressor, input, (UIntPtr)input.Length, output, (UIntPtr)output.Length, out compressedSize))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            using (var writer = new BinaryWriter(File.Create(destination)))
            {
                writer.Write(input.Length);
                writer.Write(output, 0, checked((int)compressedSize.ToUInt64()));
            }
        }
        finally { CloseCompressor(compressor); }
    }
}
'@

$publishDir = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'publish'))
if ($publishDir.Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "Use a regular build output directory at $($publishDir.FullName)."
}
$stage = [IO.Directory]::CreateDirectory((Join-Path $publishDir.FullName ('.setup-' + [Guid]::NewGuid().ToString('N')))).FullName

try {
    $appDir = Join-Path $stage 'app'
    Write-Host "[1/3] Publishing BillSystem $version"
    Invoke-Tool 'dotnet' @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none', '-o', $appDir)

    Write-Host '[2/3] Compressing the application'
    [BillSystemPayload]::Write((Join-Path $appDir 'BillSystem.exe'), (Join-Path $stage 'payload.lzms'))

    Write-Host '[3/3] Building the native installer'
    Copy-Item -LiteralPath (Join-Path $native 'Setup.rc'), (Join-Path $native 'Setup.manifest') -Destination $stage
    $versionNumbers = $version.Replace('.', ',') + ',0'
    Set-Content -LiteralPath (Join-Path $stage 'version.h') -Encoding Ascii -Value @(
        "#define APP_VERSION_NUM $versionNumbers",
        ('#define APP_VERSION_TEXT "{0}"' -f $version)
    )
    Push-Location -LiteralPath $stage
    try {
        Invoke-Tool $windres @('--codepage=65001', 'Setup.rc', '-O', 'coff', '-o', 'Setup.res')
        Invoke-Tool $gcc @('-std=c11', '-Wall', '-Wextra', '-Os', '-s', '-municode', '-mwindows',
            '-finput-charset=UTF-8', (Join-Path $native 'Setup.c'), 'Setup.res', '-lole32', '-lshell32', '-o', 'Setup.exe')
    }
    finally { Pop-Location }

    $compiled = Join-Path $stage 'Setup.exe'
    $output = Join-Path $publishDir.FullName "BillSystem-Setup-$version.exe"
    if ([IO.File]::Exists($output)) {
        [IO.File]::Replace($compiled, $output, [NullString]::Value)
    }
    else {
        [IO.File]::Move($compiled, $output)
    }
    Write-Host "Installer: $output"
}
finally {
    $dir = Get-Item -LiteralPath $stage -Force
    if ($dir.Parent.FullName -eq $publishDir.FullName -and $dir.Name -match '^\.setup-[0-9a-f]{32}$' -and
        !($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
