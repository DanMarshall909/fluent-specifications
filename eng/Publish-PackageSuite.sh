#!/usr/bin/env bash
# Pushes the packed package suite, resuming a release that was only partly published.
# Requires bash 3.2 or later, the .NET SDK, node, curl, and unzip.
set -euo pipefail

usage() {
    cat <<'USAGE'
Usage: Publish-PackageSuite.sh --version VERSION [--packages-path DIRECTORY]
         [--source URI] [--package-base-uri URI]

Reads the NuGet API key from the NUGET_API_KEY environment variable.
FSPEC_NUGET_PUSH_COMMAND names a program to run instead of the .NET push command (for tests).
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

version=''
packages_path='artifacts/packages'
source_uri='https://api.nuget.org/v3/index.json'
package_base_uri='https://api.nuget.org/v3-flatcontainer'

while [[ $# -gt 0 ]]; do
    option="$1"
    case "$option" in
        -h | --help)
            usage
            exit 0
            ;;
        --version | --packages-path | --source | --package-base-uri)
            [[ $# -ge 2 && -n "$2" ]] || usage_error "$option requires a value."
            value="$2"
            shift 2
            ;;
        *) usage_error "Unknown argument '$option'." ;;
    esac

    case "$option" in
        --version) version="$value" ;;
        --packages-path) packages_path="$value" ;;
        --source) source_uri="$value" ;;
        --package-base-uri) package_base_uri="${value%/}" ;;
    esac
done

[[ -n "$version" ]] || usage_error '--version is required.'
[[ -n "${NUGET_API_KEY-}" ]] || usage_error 'The NUGET_API_KEY environment variable is required.'
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] ||
    fail "'$version' is not a stable semantic version in major.minor.patch form."

repository_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version_gate="$repository_root/eng/Assert-NextPackageVersion.sh"

# Git Bash accepts forward slashes everywhere, and Windows callers may pass backslashes.
case "$(uname -s)" in
    MINGW* | MSYS* | CYGWIN*) packages_path="${packages_path//\\//}" ;;
esac
case "$packages_path" in
    /* | [A-Za-z]:/*) ;;
    *) packages_path="$repository_root/$packages_path" ;;
esac

# Dependencies come before the packages that need them.
starter_id='DanMarshall.FluentSpecifications'
package_ids=(
    "$starter_id"
    "$starter_id.Repositories"
    "$starter_id.Expressions"
    "$starter_id.EntityFrameworkCore"
)

for package_id in "${package_ids[@]}"; do
    for extension in nupkg snupkg; do
        [[ -f "$packages_path/$package_id.$version.$extension" ]] ||
            fail "$packages_path/$package_id.$version.$extension is missing. Pack the suite at $version first."
    done
done

if [[ -n "${FSPEC_NUGET_PUSH_COMMAND-}" ]]; then
    push_command=("$FSPEC_NUGET_PUSH_COMMAND")
else
    push_command=(dotnet nuget push)
fi

work_directory="$(mktemp -d "${TMPDIR:-/tmp}/fspec-publish.XXXXXX")"
trap 'rm -rf "$work_directory"' EXIT

lowercase() {
    printf '%s' "$1" | tr '[:upper:]' '[:lower:]'
}

# The last line of a command's output that says what went wrong.
reason_from() {
    local line
    line="$(printf '%s\n' "$1" | grep -i 'error' | tail -n 1)" || line=''
    [[ -n "$line" ]] || line="$(printf '%s\n' "$1" | grep -v '^[[:space:]]*$' | tail -n 1)" || line=''
    line="${line//$'\r'/}"
    printf '%s' "${line#error: }"
}

results=()
for index in "${!package_ids[@]}"; do
    results[$index]='not attempted'
done

finish() {
    printf '\n%s\n' "Publication summary for version $version"
    for index in "${!package_ids[@]}"; do
        printf '  %-55s -> %s\n' "${package_ids[$index]}" "${results[$index]}"
    done
    exit "$1"
}

# Decide what each package needs before anything irreversible happens.
states=()
refused=0
for index in "${!package_ids[@]}"; do
    package_id="${package_ids[$index]}"
    arguments=(
        --package-id "$package_id"
        --candidate-version "$version"
        --package-index-uri "$package_base_uri/$(lowercase "$package_id")/index.json"
        --resume-partial-release
    )
    # The extensions join the suite at whatever version it has reached.
    if [[ "$package_id" != "$starter_id" ]]; then
        arguments+=(--first-stable-version "$version")
    fi

    if verdict="$("$BASH" "$version_gate" "${arguments[@]}" 2>&1)"; then
        case "$verdict" in
            *' is already published'*) states[$index]='published' ;;
            *) states[$index]='missing' ;;
        esac
    else
        states[$index]='refused'
        results[$index]="FAILED ($(reason_from "$verdict"))"
        refused=1
    fi
    printf '%s\n' "$verdict"
done
[[ "$refused" -eq 0 ]] || finish 1

# Prints the parts of a package that a rebuild of the same source reproduces.
# Builds are not compared byte for byte: nuget.org adds a signature, and the
# packaging parts and recorded commit can differ without the package differing.
describe_package() {
    unzip -Z1 "$1" >"$work_directory/entries" || return 1
    grep -v -E '^(\.signature\.p7s$|\[Content_Types\]\.xml$|_rels/|package/)' "$work_directory/entries" |
        sed 's/^/file /' | LC_ALL=C sort || return 1
    unzip -p "$1" '*.nuspec' >"$work_directory/nuspec" || return 1
    node -e '
        const nuspec = require("fs").readFileSync(process.argv[1], "utf8");
        const value = (name) => (nuspec.match(new RegExp(`<${name}>([^<]*)</${name}>`)) || [])[1];
        const lines = [`id ${value("id")}`, `version ${value("version")}`];
        let framework = "any";
        for (const [, element, attributes] of nuspec.matchAll(/<(group|dependency)\b([^>]*)>/g)) {
            const attribute = (name) => (attributes.match(new RegExp(`\\b${name}="([^"]*)"`)) || [])[1];
            if (element === "group") {
                framework = attribute("targetFramework") || "any";
                lines.push(`group ${framework}`);
            } else {
                // Every attribute, so that include and exclude asset filters are compared too.
                const all = [...attributes.matchAll(/([\w:.-]+)="([^"]*)"/g)]
                    .map(([, name, text]) => `${name}=${text}`).sort().join(" ");
                lines.push(`dependency ${framework} ${all}`);
            }
        }
        console.log(lines.sort().join("\n"));
    ' "$work_directory/nuspec"
}

built_from() {
    unzip -p "$1" '*.nuspec' | sed -n 's/.*<repository [^>]*commit="\([^"]*\)".*/\1/p' | head -n 1
}

mismatched=0
for index in "${!package_ids[@]}"; do
    [[ "${states[$index]}" == 'published' ]] || continue
    package_id="${package_ids[$index]}"
    lower_id="$(lowercase "$package_id")"
    local_package="$packages_path/$package_id.$version.nupkg"
    published_package="$work_directory/$lower_id.nupkg"
    package_uri="$package_base_uri/$lower_id/$version/$lower_id.$version.nupkg"

    printf '%s\n' "Comparing the packed $package_id $version with the published package."
    status="$(curl --silent --show-error --location --output "$published_package" \
        --write-out '%{http_code}' "$package_uri")" || status="${status:-000}"
    if [[ "$status" != '200' ]]; then
        results[$index]="FAILED (downloading the published package returned HTTP $status)"
        mismatched=1
        continue
    fi

    if ! describe_package "$published_package" >"$work_directory/published" ||
        ! describe_package "$local_package" >"$work_directory/local"; then
        results[$index]='FAILED (the published and packed packages could not be read)'
        mismatched=1
        continue
    fi

    if ! diff "$work_directory/published" "$work_directory/local"; then
        results[$index]="FAILED (the published $version differs from this build; see the lines above)"
        mismatched=1
        continue
    fi

    results[$index]='already published'
    printf '%s\n' "Skipping $package_id $version: published from commit $(built_from "$published_package"), local build from commit $(built_from "$local_package")."
done

if [[ "$mismatched" -ne 0 ]]; then
    printf '%s\n' 'Nothing was pushed. Publish from the source of the published packages, or release a new version.' >&2
    finish 1
fi

failed=0
forbidden=0
for index in "${!package_ids[@]}"; do
    [[ "${states[$index]}" == 'missing' ]] || continue
    package_id="${package_ids[$index]}"

    printf '%s\n' "Pushing $package_id $version."
    status=0
    output="$("${push_command[@]}" "$packages_path/$package_id.$version.nupkg" \
        --api-key "$NUGET_API_KEY" --source "$source_uri" 2>&1)" || status=$?
    output="${output//"$NUGET_API_KEY"/***}"
    printf '%s\n' "$output"

    if [[ "$status" -eq 0 ]]; then
        results[$index]='published now'
        continue
    fi

    case "$output" in
        *'403 ('*) forbidden=1 ;;
    esac

    # The push command uploads the package and then its symbol package.
    case "$output" in
        *'Your package was pushed.'*)
            results[$index]="FAILED (the package was pushed but its symbol package was not: $(reason_from "$output"))"
            failed=1
            ;;
        # The package index lags behind a successful push by several minutes.
        *'409 ('*)
            results[$index]='already published (refused as a duplicate and not yet listed, so not compared)'
            ;;
        *)
            results[$index]="FAILED ($(reason_from "$output"))"
            failed=1
            ;;
    esac
done

if [[ "$forbidden" -ne 0 ]]; then
    cat >&2 <<'HINT'
Hint: nuget.org refused a push with 403. The package ID is probably not covered by
the trusted-publishing policy for this repository and workflow. The owner must add
it to the policy on nuget.org; for a package ID that has never been published, the
policy must allow creating it. Then run this workflow again for the same version.
HINT
fi

finish "$failed"
