#!/usr/bin/env bash
#
# Times MOD0015 (ProgramConversionAnalyzer) in a solution's builds, as the compiler reports it.
#
#   bash eng/performance/mod0015.sh <solution or project> [runs] [extra build arguments...]
#
# The solution's services must reference the FusionModules package whose analyzer is timed. To
# compare two versions, pack each under its own version into a local feed outside the shared NuGet
# cache, point the services at one, run this, point them at the other, run it again — on the same
# source: the comparison is of the analyzer, not of a converted program. Every build is
# --no-incremental and -m:1, so that the compiler's reports per compilation do not interleave; a
# first build warms the compiler server. Prints MOD0015's time per run and per compilation
# (eng/performance/mod0015-times.py), and where the logs are.

set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
target="$1"; shift
runs="${1:-3}"; [ $# -gt 0 ] && shift
work="$(mktemp -d)"

dotnet build "$target" --no-incremental -m:1 -v:m "$@" > "$work/warm.log" 2>&1 || true
logs=()
for i in $(seq "$runs"); do
    log="$work/run-$i.log"
    dotnet build "$target" --no-incremental -m:1 -v:d -p:ReportAnalyzer=true "$@" > "$log" 2>&1 || true
    logs+=("$log")
done

python "$here/mod0015-times.py" "${logs[@]}"
echo "logs in $work"
