#!/bin/sh
# Installs folio, or upgrades it to the latest release:
#   curl -fsSL https://raw.githubusercontent.com/Antik88/folio/main/install.sh | sh
set -eu

main() {
    command -v dotnet > /dev/null || { echo 'folio needs the .NET 10 SDK: https://dot.net/download' >&2; exit 1; }

    # releases/latest redirects to releases/tag/vX.Y.Z
    url=$(curl -fsSL -o /dev/null -w '%{url_effective}' https://github.com/Antik88/folio/releases/latest)
    version=${url##*/v}
    case $version in [0-9]*) ;; *) echo 'folio has no release yet' >&2; exit 1 ;; esac

    dir=$(mktemp -d)
    trap 'rm -rf "$dir"' EXIT
    echo "Downloading folio $version..."
    curl -fsSL -o "$dir/Folio.Reader.$version.nupkg" \
        "https://github.com/Antik88/folio/releases/download/v$version/Folio.Reader.$version.nupkg"
    # --source, not --add-source: a package with the same name on nuget.org must not win
    dotnet tool update -g Folio.Reader --version "$version" --source "$dir"
    # the add-ons of the old version do not fit the new one
    "${DOTNET_CLI_HOME:-$HOME}/.dotnet/tools/folio" --get installed
}

main
