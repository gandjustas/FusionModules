#!/usr/bin/env bash
# The eShop bench: the tools run on eShop as it was before any migration, and what decides the user's
# next step is compared with the reference in eng/bench/eshop.expected.tsv.
#
#   eng/eshop-bench.sh --tool <dotnet-modules.dll> --feed <dir> [--version <v>] [--repo <url or path>]
#                      [--commit <sha>] [--out <dir>] [--record]
#
# The start is gandjustas/eShopModules at ab10e4c: eShop with Aspire 13, before FusionModules — the commit
# the manual migration of the articles started from, and the one the redo with the tools starts from.
# Everything this script runs on it is public, so CI runs it as it runs here.
#
#   A. modularize  the modules the code could have, against the seven the manual migration made
#                  (eng/bench/eshop.boundaries.json): the variant whose names come closest;
#   B. evaluate    the original and the end of the manual migration (--manual, eShopModules' main),
#                  with the same declared boundaries: the findings, and the separations crossed;
#   0. reference   FusionModules from --feed in the seven services the manual migration made modules of
#                  (the one step the tools leave to the user: which services are modules);
#   1. convert     every service a module, proved before written, eShop's unit tests run on the result
#                  (--verify-command): the verification report is part of the result;
#   2. convert     again, on its own result: the rerun has run 1's exit code and markers, and writes nothing;
#   3. join --dry-run --host src/WebApp: what join would find, written nowhere.
#
# Each step is a commit in <out>/work, a git repository of its own, so `git -C <out>/work log -p` shows what
# each wrote. <out>/result.tsv: per step its exit code, whether it wrote, each marker's kind and file, each
# problem's stage, code and file. It is compared with the reference; with --record, or without one, the
# result becomes the reference. Every dotnet call restores into NUGET_PACKAGES=<out>/packages, so the
# packages under test are the ones in --feed, never a cached build of the same version.
# Exit code: 0 as the reference, 1 not (or the rerun rule broken: no reference makes that right), 2 on a
# usage or setup error.
#
# Needs: git, python, dotnet (the SDK eShop's global.json names, and a .NET 10 runtime for the tool).
set -u

here=$(cd "$(dirname "$0")" && pwd)
tool= feed= version= repo=https://github.com/gandjustas/eShopModules.git
commit=ab10e4c68fd26369578ebfb3fd1ccf3b867d0444 out= record=0
manual=0dbb8552bb25885db7cf16b2bc9ead79e157b320
expected=$here/bench/eshop.expected.tsv
boundaries=$here/bench/eshop.boundaries.json
# The unit tests need no Docker: what a Windows runner can run on convert's result.
verify='dotnet test --project tests/Ordering.UnitTests && dotnet test --project tests/Basket.UnitTests'
while [ $# -gt 0 ]; do
    case $1 in
        --tool) tool=$2; shift 2;;
        --feed) feed=$2; shift 2;;
        --version) version=$2; shift 2;;
        --repo) repo=$2; shift 2;;
        --commit) commit=$2; shift 2;;
        --manual) manual=$2; shift 2;;
        --out) out=$2; shift 2;;
        --record) record=1; shift;;
        *) echo "unknown argument: $1" >&2; exit 2;;
    esac
done
[ -n "$tool" ] && [ -f "$tool" ] || { echo "--tool <dotnet-modules.dll> is required (and must exist)" >&2; exit 2; }
[ -n "$feed" ] && [ -d "$feed" ] || { echo "--feed <folder with the FusionModules packages> is required" >&2; exit 2; }
tool=$(cd "$(dirname "$tool")" && pwd)/$(basename "$tool")
feed=$(cd "$feed" && pwd)
if [ -z "$version" ]; then
    version=$(ls "$feed" | sed -n 's/^FusionModules\.\([0-9][^a-zA-Z]*[0-9]\(-[0-9A-Za-z.]*\)\?\)\.nupkg$/\1/p' | head -1)
    [ -n "$version" ] || { echo "no FusionModules.<version>.nupkg in $feed: give --version" >&2; exit 2; }
fi
out=${out:-$(mktemp -d)}
mkdir -p "$out" || exit 2
out=$(cd "$out" && pwd)
work=$out/work
# Native paths for dotnet and nuget.config on Windows; unchanged elsewhere.
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }

# The services the manual migration made modules of (its commit b0c6dad). WebApp is the host join puts
# them in, as the manual migration did; join references FusionModules there itself.
services='Basket.API Catalog.API Identity.API Ordering.API OrderProcessor PaymentProcessor Webhooks.API'

echo "== eShop at $commit, FusionModules $version from $feed"
case $work in "$out"/*) rm -rf "$work";; *) echo "refusing to clear $work" >&2; exit 2;; esac
git init -q "$work" &&
    git -C "$work" fetch -q --depth 1 "$repo" "$commit" &&
    git -C "$work" checkout -q FETCH_HEAD || { echo "could not fetch $commit from $repo" >&2; exit 2; }
commit_step() { git -C "$work" add -A && git -C "$work" -c user.name=eshop-bench -c user.email=eshop-bench@localhost commit -q --allow-empty -m "$1"; }

export NUGET_PACKAGES=$out/packages DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

: > "$out/result.tsv"

# A and B: what the analyses say, before anything is changed. Their lines are the ones the user acts on:
# finding kinds, separations crossed, how close modularize comes to the modules the migration made.
analyses() {
    python - "$@" <<'PY'
import json, sys
kind, step, path = sys.argv[1], sys.argv[2], sys.argv[3]
try:
    report = json.load(open(path, encoding='utf-8-sig'))
except (OSError, ValueError) as error:
    print(f"{step} no-report {type(error).__name__}")
    sys.exit(0)
if kind == 'evaluate':
    for finding in (report.get('summary') or {}).get('findings') or []:
        print(f"{step} finding {finding.get('kind')}")
    for violation in (report.get('boundaries') or {}).get('violations') or []:
        print(f"{step} crosses {violation.get('from')} -> {violation.get('to')}")
else:
    declared = json.load(open(sys.argv[4], encoding='utf-8-sig'))
    names = [m['name'] for m in declared['modules']]
    # A module most of whose types are in a declared one is named after it ("Ordering", or "Ordering.<key>"
    # when several are): the pieces each declared module is in. One piece is the manual module itself.
    best = None
    for variant in report.get('variants') or []:
        if variant.get('id', '').startswith('now'):
            continue
        proposed = [m.get('proposed') or '' for m in variant.get('modules') or [] if m.get('kind') != 'host']
        pieces = {n: sum(1 for p in proposed if p == n or p.startswith(n + '.')) for n in names}
        whole = [n for n in names if pieces[n] == 1]
        key = (len(whole), -sum(pieces.values()))
        if best is None or key > best[0]:
            best = (key, variant.get('id'), pieces, whole)
    if best:
        _, id, pieces, whole = best
        print(f"{step} closest {id}: {len(whole)}/{len(names)} declared modules whole")
        for n in names:
            print(f"{step} pieces {n} {pieces[n]}")
PY
}
analyse() {
    local step=$1 command=$2 dir=$3; shift 3
    local start=$(date +%s)
    (cd "$dir" && dotnet "$tool" "$command" eShop.slnx --no-inventory -q --boundaries "$(native "$boundaries")" --format json -o "$(native "$out/$step.json")" "$@") > "$out/$step.txt" 2>&1
    echo "   $step: exit $? in $(( $(date +%s) - start )) s"
    # The config's comments are JSONC: python reads the copy the tool does not need.
    analyses "$command" "$step" "$out/$step.json" "$out/boundaries.json" | tr -d '\r' >> "$out/result.tsv"
}
sed 's#^ *//.*$##' "$boundaries" > "$out/boundaries.json"
analyse modularize modularize "$work"
analyse evaluate evaluate "$work"
manual_work=$out/manual
case $manual_work in "$out"/*) rm -rf "$manual_work";; esac
if git init -q "$manual_work" && git -C "$manual_work" fetch -q --depth 1 "$repo" "$manual" && git -C "$manual_work" checkout -q FETCH_HEAD; then
    analyse evaluate-manual evaluate "$manual_work"
else
    echo "evaluate-manual no-checkout" >> "$out/result.tsv"
fi

# 0. The feed beside nuget.org, FusionModules mapped to it; then the package in each service.
cat > "$work/nuget.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget" value="https://api.nuget.org/v3/index.json" />
    <add key="fusionmodules-bench" value="$(native "$feed")" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="nuget"><package pattern="*" /></packageSource>
    <packageSource key="fusionmodules-bench"><package pattern="FusionModules" /><package pattern="FusionModules.*" /></packageSource>
  </packageSourceMapping>
</configuration>
EOF
for service in $services; do
    (cd "$work" && dotnet add "src/$service/$service.csproj" package FusionModules --version "$version" --no-restore) > "$out/reference.txt" 2>&1 ||
        { cat "$out/reference.txt" >&2; echo "could not reference FusionModules in $service" >&2; exit 2; }
done
commit_step "bench 0: FusionModules $version referenced in $services"

# The lines of one step's report that the comparison keeps: exit code, written, markers, problems, failures.
summarize() {
    python - "$1" "$2" "$3" <<'PY'
import json, sys
step, code, path = sys.argv[1], sys.argv[2], sys.argv[3]
try:
    report = json.load(open(path, encoding='utf-8-sig'))
except (OSError, ValueError) as error:
    print(f"{step} exit {code} no-report {type(error).__name__}")
    sys.exit(0)
print(f"{step} exit {code} written {str(report.get('written')).lower()}")
lines = {f"{step} marker {m.get('kind')} {m.get('file')}" for m in report.get('markers') or []}
lines |= {f"{step} problem {p.get('stage')}/{p.get('code')} {p.get('file')}" for p in report.get('problems') or []}
lines |= {f"{step} failure {f.split(':')[0]}" for f in report.get('failures') or []}
verification = report.get('verification') or {}
if verification:
    lines.add(f"{step} guarantee {verification.get('guarantee')}")
    lines |= {f"{step} check {i.get('check')} {i.get('status')}" for i in verification.get('items') or [] if i.get('status') != 'not-verified'}
    if verification.get('command'):
        lines.add(f"{step} verify-command exit {verification['command'].get('exitCode')}")
for line in sorted(lines):
    print(line)
PY
}

run() {
    local step=$1; shift
    local start=$(date +%s)
    (cd "$work" && dotnet "$tool" "$@" --report "$(native "$out/$step.json")") > "$out/$step.txt" 2>&1
    local code=$?
    echo "   $step: exit $code in $(( $(date +%s) - start )) s"
    # Python on Windows prints \r\n; the reference is compared line by line on any system.
    summarize "$step" "$code" "$out/$step.json" | tr -d '\r' >> "$out/result.tsv"
    commit_step "bench $step: dotnet modules $* (exit $code)"
}
run convert convert eShop.slnx --no-docker --verify-command "$verify"
run convert-again convert eShop.slnx --no-docker --verify-command "$verify"
run join join eShop.slnx --host src/WebApp --no-docker --dry-run

# The rule a rerun keeps, whatever the reference says.
field() { awk -v step="$1" '$1 == step && $2 == "exit" { print $3, $5 }' "$out/result.tsv"; }
rule=
[ "$(field convert | cut -d' ' -f1)" = "$(field convert-again | cut -d' ' -f1)" ] || rule="$rule the rerun's exit code is not the run's;"
[ "$(sed -n 's/^convert marker //p' "$out/result.tsv")" = "$(sed -n 's/^convert-again marker //p' "$out/result.tsv")" ] || rule="$rule the rerun's markers are not the run's;"
[ "$(field convert-again | cut -d' ' -f2)" != true ] || rule="$rule the rerun wrote;"
if [ -n "$rule" ]; then
    echo "RULE-BROKEN:$rule"
    cat "$out/result.tsv"
    exit 1
fi

if [ "$record" = 1 ] || [ ! -f "$expected" ]; then
    mkdir -p "$(dirname "$expected")"
    cp "$out/result.tsv" "$expected"
    echo "recorded $expected"
    cat "$expected"
elif diff -u "$expected" "$out/result.tsv"; then
    echo "as the reference: $(head -1 "$out/result.tsv")"
else
    echo "DIFFERS from $expected; the steps' output: $out/*.txt, what each wrote: git -C $work log -p"
    exit 1
fi
