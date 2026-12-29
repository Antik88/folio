# Installs folio, or upgrades it to the latest release:
#   irm https://raw.githubusercontent.com/Antik88/folio/main/install.ps1 | iex
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'  # the progress bar makes the download slow in PowerShell 5
    if (-not (Get-Command dotnet -ErrorAction Ignore)) {
        throw 'folio needs the .NET 10 SDK: winget install Microsoft.DotNet.SDK.10'
    }

    $tag = (Invoke-RestMethod 'https://api.github.com/repos/Antik88/folio/releases/latest').tag_name
    $version = $tag.TrimStart('v')
    $package = "Folio.Reader.$version.nupkg"
    $dir = Join-Path ([IO.Path]::GetTempPath()) "folio-$([guid]::NewGuid())"
    New-Item -ItemType Directory $dir | Out-Null
    try {
        Write-Host "Downloading folio $version..."
        Invoke-WebRequest "https://github.com/Antik88/folio/releases/download/$tag/$package" -OutFile (Join-Path $dir $package) -UseBasicParsing
        # --source, not --add-source: a package with the same name on nuget.org must not win
        dotnet tool update -g Folio.Reader --version $version --source $dir
        if ($LASTEXITCODE -ne 0) { throw 'folio was not installed. Close all folio windows and try again.' }
        # the add-ons of the old version do not fit the new one
        $root = if ($env:DOTNET_CLI_HOME) { $env:DOTNET_CLI_HOME } else { $env:USERPROFILE }
        & (Join-Path $root '.dotnet\tools\folio.exe') --get installed
    }
    finally { Remove-Item -Recurse -Force $dir }
}
