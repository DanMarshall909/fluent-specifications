#!/usr/bin/env bash
# Fails unless a candidate version is the next release of a published NuGet package.
# With --resume-partial-release, the newest published version also passes.
# Requires bash 3.2 or later, node, and curl when reading the live package index.
set -euo pipefail

usage() {
    cat <<'USAGE'
Usage: Assert-NextPackageVersion.sh --package-id ID --candidate-version VERSION
         [--first-stable-version VERSION]
         [--published-versions-json JSON | --published-versions-json-env NAME]
         [--package-index-uri URI] [--resume-partial-release]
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

package_id=''
candidate_version=''
first_stable_version='1.0.0'
published_versions_json=''
has_published_versions_json=0
package_index_uri=''
resume_partial_release=0

while [[ $# -gt 0 ]]; do
    option="$1"
    case "$option" in
        -h | --help)
            usage
            exit 0
            ;;
        --resume-partial-release)
            resume_partial_release=1
            shift
            continue
            ;;
        --package-id | --candidate-version | --first-stable-version | \
            --published-versions-json | --published-versions-json-env | --package-index-uri)
            [[ $# -ge 2 ]] || usage_error "$option requires a value."
            value="$2"
            shift 2
            ;;
        *) usage_error "Unknown argument '$option'." ;;
    esac

    case "$option" in
        --package-id) package_id="$value" ;;
        --candidate-version) candidate_version="$value" ;;
        --first-stable-version) first_stable_version="$value" ;;
        --published-versions-json)
            published_versions_json="$value"
            has_published_versions_json=1
            ;;
        --published-versions-json-env)
            [[ "$value" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] ||
                usage_error "'$value' is not an environment variable name."
            published_versions_json="${!value-}"
            has_published_versions_json=1
            ;;
        --package-index-uri) package_index_uri="$value" ;;
    esac
done

[[ -n "$package_id" ]] || usage_error '--package-id is required.'
[[ -n "$candidate_version" ]] || usage_error '--candidate-version is required.'

stable_version='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'

require_stable_version() {
    [[ "$1" =~ $stable_version ]] ||
        fail "'$1' is not a stable semantic version in major.minor.patch form."
}

require_stable_version "$candidate_version"
candidate_major="${BASH_REMATCH[1]}"
candidate_minor="${BASH_REMATCH[2]}"
candidate_patch="${BASH_REMATCH[3]}"
require_stable_version "$first_stable_version"

# Reads JSON on standard input and prints one version per line.
# The argument names the property that holds the array, or is empty for a bare array.
versions_from_json() {
    node -e '
        const document = JSON.parse(require("fs").readFileSync(0, "utf8"));
        const property = process.argv[1];
        const versions = property ? document[property] : document;
        if (versions === undefined || versions === null) {
            throw new Error("The version list is missing.");
        }
        for (const version of [].concat(versions)) console.log(version);
    ' "$1"
}

if [[ "$has_published_versions_json" -eq 1 ]]; then
    published_versions="$(printf '%s' "$published_versions_json" | versions_from_json '')" ||
        fail 'The published versions are not valid JSON.'
else
    if [[ -z "$package_index_uri" ]]; then
        normalized_package_id="$(printf '%s' "$package_id" | tr '[:upper:]' '[:lower:]')"
        package_index_uri="https://api.nuget.org/v3-flatcontainer/$normalized_package_id/index.json"
    fi

    response_file="$(mktemp "${TMPDIR:-/tmp}/fspec-package-index.XXXXXX")"
    trap 'rm -f "$response_file"' EXIT
    status="$(curl --silent --show-error --location --output "$response_file" \
        --write-out '%{http_code}' "$package_index_uri")" ||
        fail "The request to $package_index_uri failed."

    case "$status" in
        200)
            published_versions="$(versions_from_json versions <"$response_file")" ||
                fail "$package_index_uri did not return a package index."
            ;;
        404) published_versions='' ;;
        *) fail "The request to $package_index_uri returned HTTP $status." ;;
    esac
fi

published_versions="${published_versions//$'\r'/}"
latest=''
latest_major=0
latest_minor=0
latest_patch=0
already_published=0

while IFS= read -r published; do
    [[ "$published" != "$candidate_version" ]] || already_published=1

    [[ "$published" =~ $stable_version ]] || continue
    major="${BASH_REMATCH[1]}"
    minor="${BASH_REMATCH[2]}"
    patch="${BASH_REMATCH[3]}"

    if [[ -z "$latest" ]] ||
        ((major > latest_major)) ||
        ((major == latest_major && minor > latest_minor)) ||
        ((major == latest_major && minor == latest_minor && patch > latest_patch)); then
        latest="$published"
        latest_major="$major"
        latest_minor="$minor"
        latest_patch="$patch"
    fi
done <<<"$published_versions"

if [[ "$already_published" -eq 1 ]]; then
    [[ "$resume_partial_release" -eq 1 ]] ||
        fail "$package_id $candidate_version has already been published."
    [[ "$latest" == "$candidate_version" ]] ||
        fail "$package_id $candidate_version has already been published and $latest is newer, so there is no partial release to resume."
    printf '%s\n' "$package_id $candidate_version is already published as the newest release."
    exit 0
fi

if [[ -z "$latest" ]]; then
    [[ "$candidate_version" == "$first_stable_version" ]] ||
        fail "The first stable version of $package_id must be $first_stable_version, not $candidate_version."
    printf '%s\n' "Verified $package_id $candidate_version as the first stable release."
    exit 0
fi

next_patch="$latest_major.$latest_minor.$((latest_patch + 1))"
next_minor="$latest_major.$((latest_minor + 1)).0"
next_major="$((latest_major + 1)).0.0"

case "$candidate_major.$candidate_minor.$candidate_patch" in
    "$next_patch" | "$next_minor" | "$next_major") ;;
    *) fail "$candidate_version is not the next patch, minor, or major release after $latest." ;;
esac

printf '%s\n' "Verified $package_id $candidate_version as the next release after $latest."
