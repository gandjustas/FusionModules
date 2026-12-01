"""MOD0015's time in a solution's builds: what the compiler charges ProgramConversionAnalyzer.

Reads logs of `dotnet build --no-incremental -m:1 -v:d -p:ReportAnalyzer=true` (eng/performance/
mod0015.sh makes them), one per run, and prints, per run, MOD0015's seconds summed over the
compilations, then per compilation the median over the runs. The compiler's output may be English
or Russian.

Usage: python eng/performance/mod0015-times.py <build.log>...
"""
import re
import statistics
import sys

NUM = r'(<?\d+[.,]\d+)'
OUT = re.compile(r'/out:\S*?([^\\/]+)\.dll')
ROW = re.compile(r'^\s+' + NUM + r'\s+<?\d+\s+(\S.*)$')
ANALYZER = 'FusionModules.Analyzers.ProgramConversionAnalyzer'


def number(text):
    return 0.0005 if text.startswith('<') else float(text.replace(',', '.'))


def times(path):
    """MOD0015's seconds per compilation of one build."""
    result = {}
    project = None
    for line in open(path, encoding='utf-8', errors='replace'):
        m = OUT.search(line)
        if m and ('csc.dll' in line or 'csc.exe' in line or '/noconfig' in line):
            project = m.group(1)
            continue
        m = ROW.match(line)
        if m and project and m.group(2).startswith(ANALYZER):
            result[project] = result.get(project, 0.0) + number(m.group(1))
    return result


def main():
    runs = [times(path) for path in sys.argv[1:]]
    for index, run in enumerate(runs, 1):
        print(f'run {index}: MOD0015 {sum(run.values()) * 1000:.1f} ms over {len(run)} compilations')
    totals = [sum(run.values()) for run in runs]
    if totals:
        print(f'median of the runs: {statistics.median(totals) * 1000:.1f} ms')
    projects = sorted({project for run in runs for project in run})
    medians = {project: statistics.median([run.get(project, 0.0) for run in runs]) for project in projects}
    print(f'sum of per-compilation medians: {sum(medians.values()) * 1000:.1f} ms')
    for project, seconds in sorted(medians.items(), key=lambda item: -item[1])[:10]:
        print(f'  {seconds * 1000:8.1f} ms  {project}')


main()
