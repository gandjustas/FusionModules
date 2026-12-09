#!/usr/bin/env bash
# Runs each MODULE-JOIN marker (or each item join reports) by a coding model, one at a time, from the same
# starting state, and checks what the model did: the solution builds, the marker is gone and convert
# does not put it back, convert does not exit 2 (does not build, or a host composes something else).
#
#   eng/marker-bench.sh --worktree <dir> --start <commit> --solution <sln> --tool <dotnet-modules.dll>
#                       --base-url <http://host:port/v1> --model-id <id> --out <dir>
#                       [--join --host <host> [--join-arg <a>]...] [--only <1,3,...>] [--timeout <s>]
#                       [--context <tokens>] [--output-tokens <tokens>] [--keep-contexts]
#
# The working copy is checked out at <commit> (detached, then git reset --hard, git clean -fdx keeping bin and obj) before
# every item, and put back on its branch at the end. The model runs in `opencode run --standalone` with an
# opencode.json written into the working copy for the run and removed after it: one local
# OpenAI-compatible provider, file edits only inside the working copy, of commands only
# `dotnet build`, no web tools. opencode's own config, data and cache dirs are taken from
# <out>/xdg, so the user's global opencode config is neither read nor changed.
#
# Needs: NUGET_PACKAGES set (every dotnet call, the model's too, restores there); OPENCODE, the
# opencode binary (default: opencode on PATH); python.
#
# Writes <out>/results.tsv, one line per item:
#   n kind outcome seconds turns build convert verify gone back elsewhere files title
# outcome: done — built, gone, not back, no difference; not-done — the marker is still there or back;
# broke — built before and not now, convert (join, for a block) finds a difference, new markers, or files changed outside the named places; timeout;
# for a marker or block that waits for the owner: kept — nothing changed and it is still there; not-kept;
# error — the connection to the model ended the run twice (once is retried).
# And per item <out>/<n>.prompt.txt, .events.jsonl (the model's run), .diff, .build.txt, .check.txt.
set -u

worktree= start= solution= tool= base_url= model_id= out= host= only= blocks=0 timeout_s=2400
context=131072 output_tokens=16384 keep=0
join_args=()
while [ $# -gt 0 ]; do
    case $1 in
        --worktree) worktree=$2; shift 2;;
        --start) start=$2; shift 2;;
        --solution) solution=$2; shift 2;;
        --tool) tool=$2; shift 2;;
        --base-url) base_url=$2; shift 2;;
        --model-id) model_id=$2; shift 2;;
        --out) out=$2; shift 2;;
        --join|--blocks) blocks=1; shift;;
        --host) host=$2; shift 2;;
        --join-arg) join_args+=("$2"); shift 2;;
        --keep-contexts) keep=1; shift;;
        --only) only=$2; shift 2;;
        --timeout) timeout_s=$2; shift 2;;
        --context) context=$2; shift 2;;
        --output-tokens) output_tokens=$2; shift 2;;
        *) echo "unknown argument: $1" >&2; exit 1;;
    esac
done

for v in worktree start solution tool base_url model_id out; do
    [ -n "${!v}" ] || { echo "--${v//_/-} is required" >&2; exit 1; }
done
[ -n "${NUGET_PACKAGES:-}" ] || { echo "NUGET_PACKAGES is not set: every dotnet call, the model's too, must restore into a folder of the run's own" >&2; exit 1; }
[ "$blocks" = 0 ] || [ -n "$host" ] || { echo "--join needs --host" >&2; exit 1; }
opencode=${OPENCODE:-opencode}

# No build servers survive a call, and none is shared with the model's builds.
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_USE_MSBUILD_SERVER=0 UseSharedCompilation=false UseRazorBuildServer=false
# No network for any restore, the model's builds included: the packages come from NUGET_PACKAGES
# itself (MSBuild reads both properties from the environment), and no audit is fetched.
export RestoreSources="$NUGET_PACKAGES" NuGetAudit=false

win() { if command -v cygpath > /dev/null; then cygpath -w "$1"; else echo "$1"; fi; }
mkdir -p "$out"
out=$(cd "$out" && pwd)
xdg=$out/xdg
mkdir -p "$xdg/config" "$xdg/data" "$xdg/cache" "$xdg/state"
export XDG_CONFIG_HOME=$(win "$xdg/config") XDG_DATA_HOME=$(win "$xdg/data") XDG_CACHE_HOME=$(win "$xdg/cache") XDG_STATE_HOME=$(win "$xdg/state")
export OPENCODE_DISABLE_AUTOUPDATE=1 OPENCODE_DISABLE_MODELS_FETCH=1 OPENCODE_DISABLE_CLAUDE_CODE=1 OPENCODE_DISABLE_CLAUDE_CODE_SKILLS=1

modules() { (cd "$worktree" && dotnet "$tool" "$@"); }

# Detached at <commit>, so the branch keeps its commits; put back as it was at the end.
original=$(git -C "$worktree" symbolic-ref -q --short HEAD || git -C "$worktree" rev-parse HEAD)
reset() {
    git -C "$worktree" checkout -q -f --detach "$start" && git -C "$worktree" reset -q --hard && git -C "$worktree" clean -q -fdx -e bin -e obj || return 1
    # bin and obj are kept for the builds' sake, but not where nothing tracked is beside them:
    # a project join made and git clean took is gone, and its folder with it.
    # Only a folder holding nothing but bin and obj: an artifacts/ folder (UseArtifactsOutput) stays.
    git -C "$worktree" status --porcelain --ignored | sed -n 's#^!! \(.*\)/$#\1#p' | sed 's#/\(bin\|obj\)$##' | sort -u | while read -r folder; do
        [ -n "$folder" ] && [ "${folder##*/}" != artifacts ] && [ -d "$worktree/$folder" ] || continue
        [ -z "$(git -C "$worktree" ls-files -- "$folder" | head -1)" ] || continue
        [ -z "$(ls -A "$worktree/$folder" | grep -v -x -E 'bin|obj')" ] && rm -rf -- "${worktree:?}/$folder"
    done
    return 0
}

join_cmd=(join "$solution" --host "$host")
[ "$keep" = 1 ] && join_cmd+=(--keep-contexts)
join_cmd+=("${join_args[@]}" --no-docker -q)

# The items: the markers convert left at <commit>, or what join reports there — its MODULE-JOIN
# markers (join-*) and its problems, each with its place and one instruction.
reset || { echo "cannot reset $worktree to $start" >&2; exit 1; }
# Restored first: join and convert read the projects through MSBuild, and a project whose obj a
# run before took (a host join wrote, then reset) has no FusionModules for them.
(cd "$worktree" && dotnet restore "$solution" -v q > "$out/base.restore.txt" 2>&1)
if [ "$blocks" = 1 ]; then
    modules "${join_cmd[@]}" --work-dir "$(win "$out/work-join")" --report "$(win "$out/items.report.json")" > "$out/items.txt" 2>&1
    python -I - "$out/items.report.json" "$out/items.json" <<'PY'
import json, re, sys
report = json.load(open(sys.argv[1], encoding="utf-8"))
items = [dict(marker) for marker in report.get("markers") or []]
for problem in report.get("problems") or []:
    line = f"{problem['file']}({problem.get('line') or 1},{problem.get('column') or 1}): join {problem['stage']}: {problem['message']} Do: {problem['do']}"
    items.append({"kind": "problem-" + problem["code"], "summary": problem["message"], "text": line, "file": problem["file"], "line": problem.get("line") or 1, "problem": True})
json.dump(items, open(sys.argv[2], "w", encoding="utf-8"), ensure_ascii=False, indent=1)
PY
    reset
else
    modules markers --json > "$out/items.json"
fi

# Before any model: does the solution build at <commit>, and what markers are there.
(cd "$worktree" && dotnet build "$solution" -nologo -v q > "$out/base.build.txt" 2>&1); base_build=$?
modules markers --json > "$out/base.markers.json"
reset

count=$(python -I -c "import json,sys; print(len(json.load(open(sys.argv[1], encoding='utf-8'))))" "$out/items.json")
echo "$count items; the solution at $start builds: $([ $base_build = 0 ] && echo yes || echo no)"
printf 'n\tkind\toutcome\tseconds\tturns\tbuild\tconvert\tverify\tgone\tback\telsewhere\tfiles\ttitle\n' > "$out/results.tsv"

model="local/$model_id"
opencode_json() {
    python -I - "$base_url" "$model_id" "$context" "$output_tokens" <<'PY'
import json, sys
base, model, context, output = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
print(json.dumps({
    "$schema": "https://opencode.ai/config.json",
    "model": f"local/{model}", "small_model": f"local/{model}",
    "autoupdate": False, "share": "disabled",
    "provider": {"local": {"npm": "@ai-sdk/openai-compatible", "name": "local",
                           "options": {"baseURL": base, "apiKey": "local"},
                           "models": {model: {"name": model, "tool_call": True, "reasoning": True,
                                              "limit": {"context": context, "input": context - output, "output": output}}}}},
    "permission": {
        "read": "allow", "list": "allow", "glob": "allow", "grep": "allow", "edit": "allow",
        "external_directory": "deny",
        "bash": {"*": "deny", "dotnet build*": "allow"},
        "webfetch": "deny", "websearch": "deny", "codesearch": "deny",
        "task": "deny", "skill": "deny", "lsp": "deny", "doom_loop": "deny"},
    "mcp": {}, "plugin": [],
}, indent=1))
PY
}

for n in $(seq 1 "$count"); do
    if [ -n "$only" ] && ! [[ ",$only," == *",$n,"* ]]; then continue; fi
    reset
    python -I - "$out/items.json" "$n" "$solution" "$blocks" "$out/$n.prompt.txt" "$out/$n.item.json" <<'PY'
import json, sys
items, n, solution, blocks = json.load(open(sys.argv[1], encoding="utf-8")), int(sys.argv[2]), sys.argv[3], sys.argv[4] == "1"
item = items[n - 1]
text = item["text"].replace("\r\n", "\n")
if item.get("problem"):
    prompt = (f"`dotnet modules join` printed the problem below about this repository. Do what it says, exactly as it says it, "
              f"and nothing else. Edit only files inside this repository. You may run `dotnet build {solution}`; "
              f"run no other command.\n\n{text}\n")
else:
    prompt = (f"In this repository the file {item['file']} has, at line {item['line']}, a comment that starts with "
              f"`MODULE-JOIN(`. Do what that comment says, exactly as it says it, and nothing else. "
              f"Edit only files inside this repository. You may run `dotnet build {solution}`; run no other command.\n\n"
              f"The comment:\n\n{text}\n")
open(sys.argv[5], "w", encoding="utf-8", newline="\n").write(prompt)
json.dump(item, open(sys.argv[6], "w", encoding="utf-8"), ensure_ascii=False)
PY
    # A run the connection to the model ended (an "error" event, not the model's answer) is run
    # once more from the same state; the first one's events are kept beside it.
    for attempt in 1 2; do
        opencode_json > "$worktree/opencode.json"
        began=$(date +%s)
        (cd "$worktree" && exec timeout "$timeout_s" "$opencode" run --standalone --auto --format json -m "$model" "$(cat "$out/$n.prompt.txt")" < /dev/null > "$out/$n.events.jsonl" 2> "$out/$n.opencode.err") &
        pid=$!
        # opencode waits on after a lost connection: an error event ends the run (timeout passes the signal on).
        while kill -0 $pid 2> /dev/null; do
            if grep -q '^{"type":"error"' "$out/$n.events.jsonl" 2> /dev/null; then
                kill $pid 2> /dev/null
                break
            fi
            sleep 10
        done
        wait $pid; run=$?
        seconds=$(( $(date +%s) - began ))
        rm -f "$worktree/opencode.json"
        grep -q '^{"type":"error"' "$out/$n.events.jsonl" || break
        [ $attempt = 2 ] && break
        mv "$out/$n.events.jsonl" "$out/$n.events.error.jsonl"
        reset
    done

    git -C "$worktree" add -A > /dev/null 2>&1
    git -C "$worktree" diff --cached > "$out/$n.diff"
    git -C "$worktree" diff --cached --name-only > "$out/$n.files.txt"
    git -C "$worktree" reset -q > /dev/null

    (cd "$worktree" && dotnet build "$solution" -nologo -v q > "$out/$n.build.txt" 2>&1); build=$?
    if [ "$blocks" = 1 ]; then
        modules markers --json > "$out/$n.after.markers.json"
        modules "${join_cmd[@]}" --work-dir "$(win "$out/work-join")" --report "$(win "$out/$n.check.json")" > "$out/$n.check.txt" 2>&1; check=$?
        verify=-
    else
        modules markers --json > "$out/$n.after.markers.json"
        modules convert "$solution" --no-docker -q --work-dir "$(win "$out/work-convert")" --report "$(win "$out/$n.check.json")" > "$out/$n.check.txt" 2>&1; check=$?
        modules markers --json > "$out/$n.check.markers.json"
        verify=$check
    fi

    python -I - "$out" "$n" "$blocks" "$run" "$seconds" "$build" "$base_build" "$check" <<'PY' >> "$out/results.tsv"
import json, os, re, sys
out, n, blocks, run, seconds, build, base_build, check = sys.argv[1], int(sys.argv[2]), sys.argv[3] == "1", int(sys.argv[4]), sys.argv[5], int(sys.argv[6]), int(sys.argv[7]), int(sys.argv[8])
load = lambda name: json.load(open(os.path.join(out, name), encoding="utf-8"))
item = load(f"{n}.item.json")
key = (item["kind"], item["summary"])
keys = lambda markers: {(m["kind"], m["summary"]) for m in markers}

# Turns: the model's steps in opencode's event stream.
turns = 0
for line in open(os.path.join(out, f"{n}.events.jsonl"), encoding="utf-8", errors="replace"):
    try:
        event = json.loads(line)
    except ValueError:
        continue
    if "step_start" in json.dumps(event.get("type", "")) or "step-start" in json.dumps(event.get("type", "")):
        turns += 1

after = load(f"{n}.after.markers.json")
if blocks:
    # An item is gone when join no longer reports it: its marker, or its problem.
    report = load(f"{n}.check.json") if os.path.exists(os.path.join(out, f"{n}.check.json")) else {}
    printed = {(m["kind"], m["summary"]) for m in report.get("markers") or []} | {("problem-" + p["code"], p["message"]) for p in report.get("problems") or []}
    gone = key not in printed
    back = False
    new = keys(after) - keys(load("base.markers.json"))
    convert = f"join {check}"
else:
    gone = key not in keys(after)
    checked = load(f"{n}.check.markers.json")
    back = key in keys(checked)
    new = keys(checked) - keys(load("base.markers.json"))
    convert = str(check)

# Files changed outside the places the item names.
named = set(re.findall(r"^\s*At ([^:\n]+):\d+", item["text"].replace("\r\n", "\n"), re.M))
if not blocks or not item.get("problem"):
    named.add(item["file"])
files = [f.strip() for f in open(os.path.join(out, f"{n}.files.txt"), encoding="utf-8") if f.strip()]
elsewhere = [f for f in files if f not in named]

# Exit 2 is a difference for both: convert (nothing written), and join's host answering otherwise.
# Files changed or left outside the places the item names (scripts the model wrote, say) broke it too.
broke = (base_build == 0 and build != 0) or check == 2 or bool(new) or bool(elsewhere)
# A marker (or block) whose edit is the owner's asks for nothing done, and the comment kept.
waits = "Until the owner decides, change nothing" in item["text"]
errored = any(line.startswith('{"type":"error"') for line in open(os.path.join(out, f"{n}.events.jsonl"), encoding="utf-8", errors="replace"))
if errored:
    outcome = "error"
elif run == 124:
    outcome = "timeout"
elif waits:
    outcome = "kept" if not gone and not files else "not-kept"
elif broke:
    outcome = "broke"
elif gone and not back and (build == 0 or base_build != 0):
    outcome = "done"
else:
    outcome = "not-done"
print("\t".join(str(x) for x in [n, item["kind"], outcome, seconds, turns, build, convert, "-" if blocks else check,
                                  gone, back, ";".join(elsewhere) or "-", len(files), item["summary"][:160]]))
PY
    tail -1 "$out/results.tsv"
done

git -C "$worktree" checkout -q -f "$original" && git -C "$worktree" clean -q -fdx -e bin -e obj
echo "done: $out/results.tsv"
