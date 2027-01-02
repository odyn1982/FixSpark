"""Sprawdza plan sprzątania bez pobierania danych i bez wywołań DELETE."""
from collections import defaultdict
from pathlib import Path
from textwrap import dedent

source = Path(".github/workflows/weekly-cleanup.yml").read_text(encoding="utf-8")
start = source.index("          def plan(")
end = source.index("          def remove(", start)
scope = {"__builtins__": {"set": set, "list": list, "enumerate": enumerate},
         "current": 99, "defaultdict": defaultdict}
exec(dedent(source[start:end]), scope)
runs = {i: dict(id=i, workflow_id=7, created_at=i, status="completed",
                conclusion="failure" if i == 8 else "success") for i in range(1, 9)}
for count in range(9):
    releases = {i: dict(id=i, published_at=i, draft=False, prerelease=i > 1)
                for i in range(1, count + 2)}
    releases[90] = dict(id=90, published_at=90, draft=True, prerelease=True)
    releases[91] = dict(id=91, published_at=91, draft=False, prerelease=False, assets=[])
    old, failed, planned = scope["plan"](runs, releases)
    assert (old, failed) == ({1}, {8})
    assert planned == set(range(2, count - 1)), (count, planned)
    for item in planned:
        releases[item]["prerelease"] = False
        assert item not in scope["plan"](runs, releases)[2]
print("OK: 0-8 prereleases, stable, draft, promotion, runs")
