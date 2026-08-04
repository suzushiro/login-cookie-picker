$ErrorActionPreference = 'Stop'

# 旧名(CookieMetadataBrowser.exe)の成果物が残らないよう publish を掃除
if (Test-Path .\publish) { Remove-Item .\publish -Recurse -Force }

dotnet restore --configfile .\NuGet.Config
if ($LASTEXITCODE -ne 0) { throw 'Package restore failed.' }

dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish --no-restore
if ($LASTEXITCODE -ne 0) { throw 'EXE build failed. Review the error above.' }

Write-Host "Created: $PWD\publish\CookiePicker.exe"
