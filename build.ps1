param(
    [string]$Rclone = 'C:\rclone\rclone.exe',
    [string]$OutputRoot = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path $OutputRoot 'EasyMount'
if (-not (Test-Path -LiteralPath $Rclone -PathType Leaf)) {
    throw "Не найден rclone.exe ($Rclone). Укажите путь через -Rclone."
}
New-Item -ItemType Directory -Force -Path $output | Out-Null
$sharedArgs = @(
    '/nologo', '/platform:x64', '/optimize+', '/codepage:65001',
    '/reference:System.Security.dll', '/reference:System.Web.Extensions.dll',
    "/win32icon:$(Join-Path $PSScriptRoot 'assets\EasyMount.ico')"
)
$sharedSources = @(
    (Join-Path $PSScriptRoot 'WebDavDrives.cs'), (Join-Path $PSScriptRoot 'WindowsMount.cs'),
    (Join-Path $PSScriptRoot 'AppInfo.cs')
)
$mountHost = Join-Path $output 'EasyMount.MountHost.exe'
& $compiler @sharedArgs /target:exe "/out:$mountHost" (Join-Path $PSScriptRoot 'MountHost.cs') (Join-Path $PSScriptRoot 'AppInfo.cs')
if ($LASTEXITCODE -ne 0) { throw 'Сборка EasyMount.MountHost.exe завершилась ошибкой.' }
$exe = Join-Path $output 'EasyMount.exe'
$resources = @('EasyMount.ico', 'GitHub.png', 'Telegram.png') | ForEach-Object {
    "/resource:$(Join-Path $PSScriptRoot "assets\$_"),$_"
}
& $compiler @sharedArgs /target:winexe "/out:$exe" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll @resources `
    @sharedSources (Join-Path $PSScriptRoot 'MainWindow.cs') (Join-Path $PSScriptRoot 'ProfileWindow.cs') (Join-Path $PSScriptRoot 'SettingsWindow.cs') (Join-Path $PSScriptRoot 'WindowLayout.cs')
if ($LASTEXITCODE -ne 0) { throw 'Сборка EasyMount.exe завершилась ошибкой.' }
Copy-Item -LiteralPath $Rclone -Destination (Join-Path $output 'rclone.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md'), (Join-Path $PSScriptRoot 'rclone-LICENSE.txt') -Destination $output -Force
$archive = Join-Path $OutputRoot 'EasyMount-win-x64.zip'
$packageFiles = @($exe, $mountHost) + @('rclone.exe', 'README.md', 'rclone-LICENSE.txt' | ForEach-Object {
    Join-Path $output $_
})
Compress-Archive -LiteralPath $packageFiles -DestinationPath $archive -Force
Write-Output $archive
