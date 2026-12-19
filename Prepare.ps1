$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
if (!(Test-Path native/libsndfile_x64.dll)) {
    $zip = Join-Path ([IO.Path]::GetTempPath()) ("soundfile-" + [guid]::NewGuid() + ".zip")
    try {
        Invoke-WebRequest -UseBasicParsing 'https://files.pythonhosted.org/packages/14/e9/6b761de83277f2f02ded7e7ea6f07828ec78e4b229b80e4ca55dd205b9dc/soundfile-0.13.1-py2.py3-none-win_amd64.whl' -OutFile $zip
        if ((Get-FileHash $zip).Hash -ne '1e70a05a0626524a69e9f0f4dd2ec174b4e9567f4d8b6c11d38b5c289be36ee9') { throw 'Invalid SoundFile hash' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        New-Item -ItemType Directory -Force native | Out-Null
        foreach ($e in $archive.Entries) {
            if ($e.Name -match 'libsndfile|LICENSE|COPYING') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path "$PSScriptRoot\native" $e.Name), $true)
            }
        }
    } finally {
        if ($archive) { $archive.Dispose() }
        if (Test-Path $zip) { Remove-Item -LiteralPath $zip }
    }
}
if (!(Test-Path native/libsndfile_x64.dll)) { throw 'Missing native library' }
dotnet restore --locked-mode
