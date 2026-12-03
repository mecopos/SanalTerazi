# SanalTerazi'ı Release olarak derler ve tek exe halinde yayınlar.
# Çıktı: publish\SanalTerazi.exe  +  publish\SanalTerazi.zip  +  publishersion.json
param(
    [string]$Output = (Join-Path $PSScriptRoot 'publish'),
    [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\SanalTerazi.csproj'

# Çalışan kopya exe'yi kilitler
Get-Process SanalTerazi, MecoposSanalTerazi -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }

Write-Host "==> dotnet publish (Release, win-x64, tek dosya)" -ForegroundColor Cyan
dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -o $Output
if ($LASTEXITCODE -ne 0) { Write-Host "Yayınlama başarısız." -ForegroundColor Red; exit $LASTEXITCODE }

# Gerekmeyen hata ayıklama dosyalarını temizle
Get-ChildItem $Output -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force

# Assembly adı MecoposSanalTerazi; dağıtım için exe adını sadeleştir
$built = Join-Path $Output 'MecoposSanalTerazi.exe'
$exe   = Join-Path $Output 'SanalTerazi.exe'
if (Test-Path $built) { Move-Item $built $exe -Force }

$version = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "==> $exe  ($sizeMb MB, sürüm $version)" -ForegroundColor Green

if (-not $NoZip) {
    $zip = Join-Path $Output "SanalTerazi.zip"
    Compress-Archive -Path $exe -DestinationPath $zip -Force
    Write-Host "==> $zip" -ForegroundColor Green
}

# Güncelleme kontrolü için sürüm bilgisi (sunucuya exe/zip ile birlikte konur)
$info = [ordered]@{
    version     = $version
    releaseDate = (Get-Date -Format 'yyyy-MM-dd')
    exe         = 'SanalTerazi.exe'
    exeSha256   = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
    exeSize     = (Get-Item $exe).Length
}
if (-not $NoZip) {
    $info.zip       = 'SanalTerazi.zip'
    $info.zipSha256 = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
}
$json = Join-Path $Output 'version.json'
[IO.File]::WriteAllText($json, ($info | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
Write-Host "==> $json" -ForegroundColor Green
