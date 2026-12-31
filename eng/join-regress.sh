#!/usr/bin/env bash
# Runs join on the trial solutions, each from its state after convert and the manual edits made
# before join first wrote, twice — the run and its rerun — and compares what decides the user's next step
# (the exit code, whether join wrote, each marker's kind and file, each problem's stage, code and file)
# with a reference kept outside the trial repositories.
# The trials are local repositories; eShop's public bench, which CI runs from eShop before any
# migration, is eng/eshop-bench.sh.
#
#   eng/join-regress.sh --tool <dotnet-modules.dll> [--out <dir>] [--caches <dir>] [--feed <dir>] [--only <name,...>] [--commit <rev>] [--record]
#
# For each solution: <out>/<name>/work is a copy of the state (git archive of the trial repository's commit,
# which is only read), a git repository of its own; join runs there with --keep-contexts --no-docker and
# --report run1.json, what it wrote is committed in the copy, and the rerun writes run2.json. Every dotnet
# call restores into NUGET_PACKAGES=<caches>/<name> (round 8's caches): nothing is installed or downloaded
# that the round did not have, but for the FusionModules packages: join raises them to its own version, which
# --feed has when it is not published (the packages of the same commit as the tool). <out>/<name>/result.tsv is compared with <out>/<name>/expected.tsv; with
# --record, or without a reference, the result becomes the reference. <out>/summary.tsv: one line per solution.
# Before any comparison, the rule a rerun keeps, whatever a reference says: run 2, with nothing edited, has run 1's
# exit code, run 1's markers (kind and file) and writes nothing. A solution that breaks it is RULE-BROKEN, its
# reasons in <out>/<name>/rule.txt, and --record does not record it: no reference makes such a rerun right.
# Exit code: 0 when every solution keeps the rule and is as its reference, 1 when one does not, 2 on a usage or copy error.
#
# Needs: git, tar, python, dotnet.
set -u

tool= out=D:/Projects/fusion-feeds/join-regress caches=D:/Projects/fusion-feeds/nuget-join feed= only= commit= record=0
while [ $# -gt 0 ]; do
    case $1 in
        --tool) tool=$2; shift 2;;
        --out) out=$2; shift 2;;
        --caches) caches=$2; shift 2;;
        --feed) feed=$2; shift 2;;
        --only) only=$2; shift 2;;
        --commit) commit=$2; shift 2;;
        --record) record=1; shift;;
        *) echo "unknown argument: $1" >&2; exit 2;;
    esac
done
[ -n "$tool" ] && [ -f "$tool" ] || { echo "--tool <dotnet-modules.dll> is required (and must exist)" >&2; exit 2; }
tool=$(cd "$(dirname "$tool")" && pwd)/$(basename "$tool")

# MSBuild reads a property from the environment: every restore of the run asks the feed too, no file of the solution changed.
if [ -n "$feed" ]; then
    export RestoreAdditionalProjectSources=$feed
fi

# Beside the script, join-regress.local (not in git) may hold more lines of the same form: solutions that are not public.
# name | trial repository | state (before join first wrote) | solution | host
solutions='multishop|D:/Projects/MultiShop|f7e9bb7|MultiShop.sln|ModulesHost
run-aspnetcore|D:/Projects/run-aspnetcore-microservices|1e462db|src/eshop-microservices.sln|src/ModulesHost
ms-sample|D:/Projects/.NET-Microservices-Sample|c240c24|MicroservicesSample.sln|ModulesHost
eshop|D:/Projects/eShop|b2c034f|eShop.slnx|src/WebApp
simple-store|D:/Projects/simple-store|3b2c58c|SimpleStore.slnx|src/SimpleStore.Host
progcoder|D:/Projects/progcoder-shop-microservices|ca860234|progcoder-shop-microservices.sln|src/Monolith'
more=$(dirname "$0")/join-regress.local
if [ -f "$more" ]; then
    solutions+=$'\n'$(tr -d '\r' < "$more")
fi

# The lines of one run's report that the comparison keeps.
summarize() {
    python - "$1" "$2" <<'PY'
import json, sys
run, path = sys.argv[1], sys.argv[2]
try:
    report = json.load(open(path, encoding='utf-8-sig'))
except (OSError, ValueError) as error:
    print(f"{run} no-report {type(error).__name__}")
    sys.exit(0)
print(f"{run} exit {report.get('exitCode')} written {str(report.get('written')).lower()}")
lines = {f"{run} marker {m.get('kind')} {m.get('file')}" for m in report.get('markers') or []}
lines |= {f"{run} problem {p.get('stage')}/{p.get('code')} {p.get('file')}" for p in report.get('problems') or []}
for line in sorted(lines):
    print(line)
PY
}

# A run's exit code (n=1) or whether it wrote (n=2), from <dir>/result.tsv.
field() { awk -v run="$1" -v n="$2" '$1 == run && $2 == "exit" { print (n == 1 ? $3 : $5) }' "$dir/result.tsv"; }

mkdir -p "$out" || exit 2
summary=$out/summary.tsv
: > "$summary"
status=0
while IFS='|' read -r name repo state solution host; do
    if [ -n "$only" ] && [[ ",$only," != *",$name,"* ]]; then continue; fi
    dir=$out/$name
    work=$dir/work
    rev=${commit:-$state}
    echo "== $name: $repo at $rev"
    case $work in "$out"/*) rm -rf "$work";; *) echo "refusing to clear $work" >&2; exit 2;; esac
    mkdir -p "$work"
    # A symbolic link Windows tar cannot make — its target is not in the commit — is
    # left out and named; any other error of the copy stops this solution.
    git -C "$repo" archive "$rev" | tar -x -C "$work" 2> "$dir/copy.txt"
    if grep -v -e "Cannot create symlink" -e "Exiting with failure status due to previous errors" "$dir/copy.txt" | grep -q .; then
        cat "$dir/copy.txt" >&2
        echo "$name	copy-failed" >> "$summary"; status=1; continue
    fi
    git -C "$work" init -q && git -C "$work" add -A &&
        git -C "$work" -c user.name=join-regress -c user.email=join-regress@localhost commit -q -m "state $rev" || {
        echo "$name	git-failed" >> "$summary"; status=1; continue; }

    export NUGET_PACKAGES=$caches/$name
    : > "$dir/result.tsv"
    for run in run1 run2; do
        start=$(date +%s)
        (cd "$work" && dotnet "$tool" join "$solution" --host "$host" --keep-contexts --no-docker --report "$dir/$run.json") > "$dir/$run.txt" 2>&1
        code=$?
        echo "   $run: exit $code in $(( $(date +%s) - start )) s"
        summarize "$run" "$dir/$run.json" >> "$dir/result.tsv"
        git -C "$work" add -A && git -C "$work" -c user.name=join-regress -c user.email=join-regress@localhost commit -q -m "join $run (exit $code)" --allow-empty
    done

    # The rule: run 2 as run 1 — its exit code, its markers — and nothing written.
    rule=
    [ "$(field run1 1)" = "$(field run2 1)" ] || rule="$rule run2 exit $(field run2 1), run1 exit $(field run1 1);"
    [ "$(sed -n 's/^run1 marker //p' "$dir/result.tsv")" = "$(sed -n 's/^run2 marker //p' "$dir/result.tsv")" ] || rule="$rule run2's markers are not run1's;"
    [ "$(field run2 2)" = false ] || rule="$rule run2 written $(field run2 2);"
    if [ -n "$rule" ]; then
        echo "$rule" > "$dir/rule.txt"
        echo "   RULE-BROKEN:$rule"
        echo "$name	RULE-BROKEN	$(head -1 "$dir/result.tsv")	$rule" >> "$summary"
        status=1
        continue
    fi
    rm -f "$dir/rule.txt"

    if [ "$record" = 1 ] || [ ! -f "$dir/expected.tsv" ]; then
        cp "$dir/result.tsv" "$dir/expected.tsv"
        echo "$name	recorded	$(head -1 "$dir/result.tsv")" >> "$summary"
    elif diff -u "$dir/expected.tsv" "$dir/result.tsv" > "$dir/diff.txt"; then
        rm -f "$dir/diff.txt"
        echo "$name	same	$(head -1 "$dir/result.tsv")" >> "$summary"
    else
        cat "$dir/diff.txt"
        echo "$name	DIFFERS	$(head -1 "$dir/result.tsv")" >> "$summary"
        status=1
    fi
done <<< "$solutions"

cat "$summary"
exit $status
