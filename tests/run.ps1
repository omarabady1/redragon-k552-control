# Compiles and runs the engine tests and the live test. Run build.ps1 first.
# The live test sends F13-F18 through Windows, so leave the keyboard alone for a few seconds.
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$shared = 'src\Keys.cs', 'src\Config.cs', 'src\Engine.cs', 'src\Native.cs', 'src\Lighting.cs'
foreach ($t in 'EngineTests', 'LiveTest') {
    & $csc /nologo /utf8output /warn:4 "/out:build\$t.exe" /r:System.Web.Extensions.dll $shared "tests\$t.cs"
    if ($LASTEXITCODE) { throw "$t didn't compile" }
}
& build\EngineTests.exe; if ($LASTEXITCODE) { throw 'Engine tests failed' }
& build\LiveTest.exe 'Redragon K552 Control.exe'; if ($LASTEXITCODE) { throw 'Live test failed' }
