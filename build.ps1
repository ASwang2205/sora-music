param([switch]$CoreOnly,[string]$Install)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
 $fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
 $env:TMP=$env:TEMP=(New-Item -Force -ItemType Directory .cache/build).FullName
 $bin=(New-Item -Force -ItemType Directory bin).FullName
 function Compile { & "$fx\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /r:System.Web.Extensions.dll /r:System.Management.dll /r:System.Net.Http.dll @args; if($LASTEXITCODE){throw 'Compilation failed'} }
 Compile /t:library /out:bin/Sora.Core.dll Core\*.cs
 Compile /t:exe /out:bin/SoraMusic.Mcp.exe /r:bin/Sora.Core.dll Mcp\*.cs
 if(!$CoreOnly){
  Compile /t:winexe /out:bin/SoraMusic.exe /win32icon:assets\sora.ico '/resource:assets\sora.png,sora.png' /r:bin/Sora.Core.dll /r:System.Xaml.dll /r:"$fx\WPF\PresentationFramework.dll" /r:"$fx\WPF\PresentationCore.dll" /r:"$fx\WPF\WindowsBase.dll" '/resource:Desktop\Main.xaml,Main.xaml' Desktop\*.cs
  Copy-Item assets/sora.ico bin/sora.ico -Force
 }
 if($Install){
  if($CoreOnly){throw 'Must install both applications'}
  $dst=(New-Item -Force -ItemType Directory $Install).FullName
  foreach($file in 'SoraMusic.Mcp.exe','SoraMusic.exe','Sora.Core.dll','sora.ico'){Copy-Item "bin/$file" $dst -Force}
  @{mcpServers=@{'sora-music'=@{command=(Join-Path $dst 'SoraMusic.Mcp.exe');args=@()}}}|ConvertTo-Json -Depth 5|Set-Content -Encoding Ascii -Path "$dst/mcp-config.json"
 }
} finally {Pop-Location}
