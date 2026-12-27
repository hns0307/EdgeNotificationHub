param([string]$OutputZip, [string]$OutputRoot, [switch]$Baseline)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
if(!$OutputRoot){$OutputRoot=Join-Path $root 'artifacts'}
$src=(Resolve-Path -LiteralPath (Join-Path $OutputRoot 'win-x64')).Path
$level=if($Baseline){[IO.Compression.CompressionLevel]::Optimal}else{[IO.Compression.CompressionLevel]::SmallestSize}
if (!$OutputZip) {$OutputZip=Join-Path $OutputRoot 'EdgeNotificationHub-0.5.5-win-x64-simple.zip'}
$target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputZip)
if ([IO.Path]::GetExtension($target) -ne '.zip' -or (Test-Path -LiteralPath $target)) {throw 'Choose a new ZIP output path.'}
$files=@(& (Join-Path $PSScriptRoot 'Verify.ps1') -OutputRoot $OutputRoot -PassThru)
$launcher=@"
@echo off
setlocal DisableDelayedExpansion
if not exist "%~dp0App\EdgeNotificationHub.exe" (
    echo Missing App\EdgeNotificationHub.exe. Extract the entire ZIP before running.
    pause
    exit /b 1
)
start "" "%~dp0App\EdgeNotificationHub.exe" %*
"@
$guide=@"
EdgeNotificationHub 0.5.5 · Windows 11 x64 便携版

完整解压后，双击 App\EdgeNotificationHub.exe 即可启动，无需另装 .NET。
请完整保留 App 文件夹。原有的「启动 Hub.cmd」仍可使用。
文档与许可：包含详细说明、验收记录和第三方许可。
默认快捷键 Ctrl+Alt+Space。便携版的 Windows 通知只提供演示。
移动便携目录不会重置默认布局。
"@
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Write-TextEntry($zip,$name,$value,$encoding){
 $w=[IO.StreamWriter]::new($zip.CreateEntry($name).Open(),$encoding)
 try {$w.Write(($value -replace '\r?\n',"`r`n")+"`r`n")} finally {$w.Dispose()}
}
function Add-FileEntry($zip,$file,$name){
 [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file,$name,$level)|Out-Null
}
$zip=[IO.Compression.ZipFile]::Open($target,[IO.Compression.ZipArchiveMode]::Create,[Text.Encoding]::UTF8)
try{
 Write-TextEntry $zip '启动 Hub.cmd' $launcher ([Text.Encoding]::ASCII)
 Write-TextEntry $zip '使用说明.txt' $guide ([Text.UTF8Encoding]::new($true))
 foreach($f in $files){
  $rel=[IO.Path]::GetRelativePath($src,$f.FullName).Replace('\','/')
  if($f.Extension -eq '.pdb'){continue}
  if($rel -eq 'todoist.project.example.json'){
   Add-FileEntry $zip $f.FullName 'todoist.project.example.json'
   if(!$Baseline){continue}
  }
  $path=if($rel -like 'licenses/*' -or $rel -eq 'THIRD-PARTY-NOTICES.md'){'文档与许可/'+$rel}else{'App/'+$rel}
  Add-FileEntry $zip $f.FullName $path
 }
 foreach($name in 'README.md','ACCEPTANCE.md'){Add-FileEntry $zip (Join-Path $root $name) ('文档与许可/'+$name)}
}finally{$zip.Dispose()}
Get-FileHash -LiteralPath $target
