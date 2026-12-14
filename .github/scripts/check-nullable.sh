#!/usr/bin/env bash
# Guard for the incremental nullable-reference-types rollout.
#
# A source file opts in with a line that is exactly "#nullable enable". For every such
# file under src/:
#   1. (with --base) a file that was annotated in <ref> must still be annotated;
#   2. every null-forgiving '!' must carry a trailing // comment stating the invariant.
#
# Known limits: the '!' scan is line-based, so '//' inside a string literal or a '!' inside a
# multi-line /* */ comment can give a false result; '!' inside an interpolated-string hole is
# not seen (string literals are blanked); a file renamed while dropping the directive is not
# caught; "#nullable enable // note" on one line is reported as unannotated. Fix the code or reword rather than
# loosening the check.
#
# Without --base only rule 2 runs; rule 1 (the ratchet) needs a ref to compare against, so a
# local run should pass one (CI passes origin/<target branch>).
#
#     .github/scripts/check-nullable.sh [--base origin/main]

set -uo pipefail
export LC_ALL=C

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
cd "$root" || exit 2

base=""
while [[ $# -gt 0 ]]; do
    case $1 in
        --base) base=${2:-}; [[ -n $base ]] || { echo "error: --base needs a ref"; exit 2; }; shift 2 ;;
        *) echo "usage: $0 [--base <git-ref>]"; exit 2 ;;
    esac
done

directive='^#nullable enable[[:space:]]*$'
findings=$(mktemp) || exit 2
trap 'rm -f "$findings"' EXIT

# Rule 1: the ratchet.
if [[ -n $base ]]; then
    git rev-parse --verify --quiet "$base^{commit}" >/dev/null ||
        { echo "error: unknown --base ref '$base'"; exit 2; }
    while IFS= read -r entry; do
        file=${entry#"$base":}
        [[ -f $file ]] || continue   # deleted or renamed away
        grep -qE "$directive" "$file" ||
            echo "$file:1: lost '#nullable enable' (annotated in $base)" >> "$findings"
    done < <(git grep -lE "$directive" "$base" -- src 2>/dev/null)
fi

# Rule 2: justified null-forgiving operators.
annotated=$(grep -rlE --include='*.cs' "$directive" src 2>/dev/null | grep -vE '/(obj|bin)/' || true)
count=0
if [[ -n $annotated ]]; then
    count=$(printf '%s\n' "$annotated" | wc -l | tr -d ' ')
    printf '%s\n' "$annotated" | tr '\n' '\0' | xargs -0 awk '
        {
            code = $0; comment = ""
            i = index($0, "//")
            if (i > 0) { code = substr($0, 1, i - 1); comment = substr($0, i + 2) }
            gsub(/"[^"]*"/, "\"\"", code)
            gsub("/\\*[^*]*\\*/", "", code)
            if (code ~ /[]A-Za-z0-9_)]!([^=]|$)/) {
                if (comment ~ "^[[:space:]/]*$")
                    printf "%s:%d: null-forgiving \"!\" needs a // comment stating the invariant\n", FILENAME, FNR
            }
        }' >> "$findings" || { echo "error: awk scan failed"; exit 2; }
fi

if [[ -s $findings ]]; then
    sort -u "$findings"
    echo "error: nullable guard found $(sort -u "$findings" | wc -l | tr -d ' ') problem(s)"
    exit 1
fi
echo "nullable guard: $count annotated file(s), no problems"
