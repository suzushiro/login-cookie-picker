$ErrorActionPreference = 'Stop'

dotnet restore --configfile .\NuGet.Config
if ($LASTEXITCODE -ne 0) { throw 'Package restore failed.' }

dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\publish --no-restore
if ($LASTEXITCODE -ne 0) { throw 'EXE build failed. Review the error above.' }

Write-Host "Created: $PWD\publish\CookieMetadataBrowser.exe"
