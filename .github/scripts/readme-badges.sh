#!/usr/bin/env bash
# Draws the README's live badges (latest release, its date, downloads, open issues) as SVG files in docs/badges/.
#
# GitHub shows README images through its image proxy, which gives up after about four seconds, and shields.io's GitHub
# badges are often slower than that: they came out as broken images. GitHub serves files of the repository itself, so
# the badges live here, drawn as static shields.io badges at a moment when a slow answer only means trying again.
# A value or a badge that cannot be had keeps the last badge and warns; the run never fails for it.
#
# Usage: readme-badges.sh [folder]   (default docs/badges). Needs gh (signed in, or GH_TOKEN) and curl.
set -uo pipefail

repo="${GITHUB_REPOSITORY:-KanaiCasual/StreamMirror-VR}"
out="${1:-docs/badges}"
mkdir -p "$out"

warn() { echo "::warning::$*"; }

# One part of a shields.io badge path: '-' and '_' doubled (single ones separate the parts), then URL-encoded.
part() { printf '%s' "$1" | sed -e 's/-/--/g' -e 's/_/__/g' | jq -sRr @uri; }

# badge NAME LABEL MESSAGE COLOR: written to $out/NAME.svg only if shields.io gives a whole SVG that shows MESSAGE.
badge() {
    local name=$1 label=$2 message=$3 color=$4 tmp
    if [ -z "$message" ]; then
        warn "badge $name: no value; the last badge stays"
        return
    fi
    tmp=$(mktemp)
    if curl -fsS --retry 4 --retry-all-errors --max-time 30 -o "$tmp" \
        "https://img.shields.io/badge/$(part "$label")-$(part "$message")-$(part "$color")" &&
        head -c 4 "$tmp" | grep -q '^<svg' && grep -q '</svg>' "$tmp" && grep -qF -- "$message" "$tmp"; then
        mv "$tmp" "$out/$name.svg"
        echo "$name: $label $message"
    else
        warn "badge $name: shields.io gave no usable badge; the last badge stays"
        rm -f "$tmp"
    fi
}

# Downloads count the installers (.msi) alone, not their .sha256 files.
# A failed gh prints its error to stdout too, so every value is emptied when its read fails.
latest=$(gh api "repos/$repo/releases/latest" --jq '[.tag_name, .published_at[:10], ([.assets[] | select(.name | endswith(".msi")) | .download_count] | add // 0)] | @tsv') ||
    { warn "the latest release could not be read"; latest=; }
IFS=$'\t' read -r tag date latestDownloads <<<"${latest:-}"
# (pipefail: a failed gh fails the whole substitution, not just awk's part.)
total=$(gh api --paginate "repos/$repo/releases?per_page=100" --jq '[.[] | .assets[] | select(.name | endswith(".msi")) | .download_count] | add // 0' |
    awk '{ s += $1 } END { print s + 0 }') || { warn "the downloads could not be read"; total=; }
issues=$(gh api --paginate "repos/$repo/issues?state=open&per_page=100" --jq '[.[] | select(.pull_request | not)] | length' |
    awk '{ s += $1 } END { print s + 0 }') || { warn "the open issues could not be read"; issues=; }

badge release "latest release" "${tag:-}" 4DB2FF
badge released "released" "${date:-}" blue
badge downloads-total "downloads (all versions)" "$total" brightgreen
badge downloads-latest "downloads (latest)" "${latestDownloads:-}" brightgreen
badge issues "issues" "${issues:+$issues open}" "$([ "${issues:-0}" = 0 ] && echo brightgreen || echo yellow)"
exit 0
