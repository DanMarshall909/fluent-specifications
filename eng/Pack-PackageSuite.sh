#!/usr/bin/env bash
# Packs every package in the suite after proving they share one release version.
# Requires bash 3.2 or later and the .NET SDK.
set -euo pipefail

usage() {
    cat <<'USAGE'
Usage: Pack-PackageSuite.sh [--configuration NAME] [--output-path DIRECTORY] [--no-restore]

A relative output path is resolved against the repository root.
USAGE
}

fail() {
    printf '%s\n' "$1" >&2
    exit 1
}

usage_error() {
    printf '%s\n' "$1" >&2
    usage >&2
    exit 2
}

configuration='Release'
output_path='artifacts/packages'
no_restore=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        -h | --help)
            usage
            exit 0
            ;;
        --configuration)
            [[ $# -ge 2 && -n "$2" ]] || usage_error '--configuration requires a value.'
            configuration="$2"
            shift 2
            ;;
        --output-path)
            [[ $# -ge 2 && -n "$2" ]] || usage_error '--output-path requires a value.'
            output_path="$2"
            shift 2
            ;;
        --no-restore)
            no_restore=1
            shift
            ;;
        *) usage_error "Unknown argument '$1'." ;;
    esac
done

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# Git Bash accepts forward slashes everywhere, and Windows callers may pass backslashes.
case "$(uname -s)" in
    MINGW* | MSYS* | CYGWIN*) output_path="${output_path//\\//}" ;;
esac

case "$output_path" in
    /* | [A-Za-z]:/*) resolved_output="$output_path" ;;
    *) resolved_output="$repository_root/$output_path" ;;
esac

package_ids=(
    'DanMarshall.FluentSpecifications'
    'DanMarshall.FluentSpecifications.Repositories'
    'DanMarshall.FluentSpecifications.Expressions'
    'DanMarshall.FluentSpecifications.EntityFrameworkCore'
)
projects=(
    'src/FluentSpecifications.Core/FluentSpecifications.Core.csproj'
    'src/FluentSpecifications.Repositories/FluentSpecifications.Repositories.csproj'
    'src/FluentSpecifications.Expressions/FluentSpecifications.Expressions.csproj'
    'src/FluentSpecifications.EntityFrameworkCore/FluentSpecifications.EntityFrameworkCore.csproj'
)

project_property() {
    local value
    value="$(dotnet msbuild "$repository_root/$1" "-getProperty:$2" -nologo)" ||
        fail "Could not read package properties from $1."
    printf '%s' "${value//$'\r'/}"
}

stable_version='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
selected_version=''

for index in "${!projects[@]}"; do
    project="${projects[$index]}"
    expected_id="${package_ids[$index]}"

    package_id="$(project_property "$project" PackageId)"
    [[ "$package_id" == "$expected_id" ]] ||
        fail "$project must produce $expected_id, not $package_id."

    is_packable="$(project_property "$project" IsPackable)"
    [[ "$is_packable" == 'true' ]] || fail "$project must be packable."

    version="$(project_property "$project" PackageVersion)"
    [[ "$version" =~ $stable_version ]] ||
        fail "$project has non-release package version '$version'."

    if [[ -z "$selected_version" ]]; then
        selected_version="$version"
    elif [[ "$version" != "$selected_version" ]]; then
        fail "$project version $version does not match suite version $selected_version."
    fi
done

mkdir -p "$resolved_output"

for index in "${!projects[@]}"; do
    project="${projects[$index]}"
    package_id="${package_ids[$index]}"
    package_path="$resolved_output/$package_id.$selected_version.nupkg"
    symbol_path="$resolved_output/$package_id.$selected_version.snupkg"
    rm -f "$package_path" "$symbol_path"

    arguments=(
        pack "$repository_root/$project"
        --configuration "$configuration"
        --output "$resolved_output"
        --nologo
        -m:1
        -nr:false
        -p:UseSharedCompilation=false
    )
    if [[ "$no_restore" -eq 1 ]]; then
        arguments+=(--no-restore)
    fi

    dotnet "${arguments[@]}" || fail "Packing $package_id failed."

    [[ -f "$package_path" ]] || fail "Packing $package_id did not produce $package_path."
    [[ -f "$symbol_path" ]] || fail "Packing $package_id did not produce $symbol_path."
done

printf '%s\n' "Packed ${#projects[@]} packages at coordinated version $selected_version into $resolved_output."
