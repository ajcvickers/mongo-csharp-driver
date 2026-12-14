#!/usr/bin/env bash
# Tests for check-nullable.sh. Builds a throwaway git repo per case.
#
#     .github/scripts/test-check-nullable.sh

set -uo pipefail
export LC_ALL=C

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
guard=$here/check-nullable.sh
failures=0

new_repo() {
    repo=$(mktemp -d)
    mkdir -p "$repo/.github/scripts" "$repo/src/P"
    cp "$guard" "$repo/.github/scripts/check-nullable.sh"
    git -C "$repo" init -q
    git -C "$repo" config user.email t@example.com
    git -C "$repo" config user.name t
}

# expect <name> <expected-exit> [guard args...]   (runs in $repo)
expect() {
    local name=$1 want=$2; shift 2
    local out got
    out=$("$repo/.github/scripts/check-nullable.sh" "$@" 2>&1); got=$?
    if [[ $got -ne $want ]]; then
        echo "FAIL: $name (exit $got, wanted $want)"; echo "$out" | sed 's/^/    /'
        failures=$((failures + 1))
    else
        echo "ok:   $name"
    fi
}

write() { printf '%s\n' "$2" > "$repo/src/P/$1"; }

# 1. annotated file without '!' passes
new_repo
write A.cs $'#nullable enable\nclass A { string? S; }'
expect "clean annotated file" 0

# 2. unjustified '!' fails
new_repo
write A.cs $'#nullable enable\nclass A { void M(string? s) { s!.ToString(); } }'
expect "unjustified null-forgiving" 1

# 3. justified '!' passes
new_repo
write A.cs $'#nullable enable\nclass A { void M(string? s) { s!.ToString(); // invariant: set in ctor\n} }'
expect "justified null-forgiving" 0

# 4. != , logical not, '!' in strings and comments are not null-forgiving
new_repo
write A.cs $'#nullable enable\nclass A { bool M(object a, object b, bool f) { var s = "Hello!"; // wow!\nreturn a != b || !f || a!=b; } }'
expect "no false positives" 0

# 5. '!' in a file that is not annotated is ignored (opt-in only)
new_repo
write A.cs $'class A { void M(string s) { s!.ToString(); } }'
expect "unannotated file ignored" 0

# 6. ratchet: losing the directive fails
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
write A.cs $'class A { }'
expect "lost directive" 1 --base HEAD

# 7. ratchet: deleted annotated file passes
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
rm "$repo/src/P/A.cs"
expect "deleted file" 0 --base HEAD

# 8. ratchet: still-annotated file passes
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
write A.cs $'#nullable enable\nclass A { int X; }'
expect "still annotated" 0 --base HEAD

# 9. unknown --base ref is an error, not a silent pass
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
expect "unknown base ref" 2 --base nosuchref

# 10. every postfix '!' form without a comment is flagged
for form in 'var v = arr![0];' 'var v = new Foo { Bar = baz! };' 'var v = f ? x! : y;' 'var v = x! ?? y;' 'var v = s!?.Length;'; do
    new_repo
    write A.cs "#nullable enable"$'\n'"class A { void M() { $form } }"
    expect "unjustified form: $form" 1
done

# 11. '!' inside a same-line block comment is not null-forgiving
new_repo
write A.cs $'#nullable enable\nclass A { int X; /* wow! */ int Y; }'
expect "block comment" 0

if [[ $failures -ne 0 ]]; then echo "$failures case(s) failed"; exit 1; fi
echo "all cases passed"
