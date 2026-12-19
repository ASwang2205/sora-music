$ErrorActionPreference = "Stop"
Push-Location "$PSScriptRoot/.."
try {
    $fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $env:TMP = $env:TEMP = (New-Item -Force -ItemType Directory .cache/build).FullName
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /out:bin/DesktopTest.exe /r:System.Xaml.dll /r:"$fx\WPF\PresentationFramework.dll" /r:"$fx\WPF\PresentationCore.dll" /r:"$fx\WPF\WindowsBase.dll" tests\DesktopTest.cs
    if ($LASTEXITCODE) { throw "test compilation failed" }
    & .\bin\DesktopTest.exe
    if ($LASTEXITCODE) { throw "desktop test failed" }
} finally { Pop-Location }
