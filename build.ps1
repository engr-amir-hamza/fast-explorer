# Builds FastExplorer.exe with the C# compiler that is part of Windows. Nothing to install.
param([switch]$Tests)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "The .NET Framework 4 C# compiler was not found at $csc" }
$src = Get-ChildItem "$root\src\*.cs" | ForEach-Object { $_.FullName }
$opt = '/nologo','/unsafe+','/optimize+','/platform:x64','/warn:4','/nowarn:0649,0169,0414',"/win32manifest:$root\src\app.manifest",
       '/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll'
if ($Tests) {
    New-Item -ItemType Directory -Force "$root\out" | Out-Null
    & $csc @opt /target:exe "/out:$root\out\Tests.exe" /main:FastExplorer.Tests @src "$root\tests\Tests.cs"
} else {
    & $csc @opt /target:winexe "/out:$root\FastExplorer.exe" "/win32icon:$root\src\app.ico" /main:FastExplorer.Program @src
}
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
"Built OK"
