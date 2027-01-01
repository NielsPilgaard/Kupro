"""A 60 MB snapshot for the large import check (task 023): 10,500 items, 2,000 attachments, 5,250 comments.

Usage: python scripts/import-check.py <out.zip> <PROJECT KEY>
"""
import json, random, sys, zipfile
from datetime import datetime, timedelta
out, key = sys.argv[1], sys.argv[2]
N, FILES = 10_500, 2_000
rnd = random.Random(23)
at = lambda n: f"{datetime(2025, 9, 1) + timedelta(hours=n):%Y-%m-%dT%H:%M:%SZ}"
items, comments, atts, changes = [], [], [], []
for n in range(1, N + 1):
    t, parent = ("epic", None) if n <= 100 else ("feature", n % 100 + 1) if n <= 1500 else ("task", n % 1400 + 101)
    items.append({"id": str(n), "key": f"SRC-{n}", "project": "p1", "type": t, "status": ["todo", "doing", "done"][n % 3],
        "title": f"Import check {n}", "description": f"Row {n} of the import check.", "descriptionMarkup": "plain",
        "labels": [f"import-check-{n % 5}"], "estimateSeconds": 3600 * (n % 8 + 1), "created": at(n), "updated": at(n + 1),
        **({"parent": str(parent)} if parent else {})})
    changes.append({"id": f"h{n}", "item": str(n), "at": at(n + 1), "field": "status", "from": "todo", "to": "doing"})
    if n % 2 == 0: comments.append({"id": f"c{n}", "item": str(n), "body": f"Comment on row {n}", "created": at(n + 1)})
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("snapshot.json", json.dumps({"format": 1, "source": {"kind": "import-check"}, "createdAt": "2026-12-31T00:00:00Z",
        "projects": [{"id": "p1", "key": key, "name": "Import check"}],
        "itemTypes": [{"id": "epic", "name": "Epic", "level": 2}, {"id": "feature", "name": "Feature", "level": 1}, {"id": "task", "name": "Task", "level": 0}],
        "statuses": [{"id": "todo", "name": "To Do", "category": "todo"}, {"id": "doing", "name": "Doing", "category": "inProgress"}, {"id": "done", "name": "Done", "category": "done"}]}))
    for n in range(1, FILES + 1):
        z.writestr(f"files/{n:06}", rnd.randbytes(30_000))
        atts.append({"id": f"a{n}", "item": str(n * 5), "fileName": f"file-{n}.bin", "created": at(n), "file": f"files/{n:06}"})
    for name, rows in (("items", items), ("comments", comments), ("attachments", atts), ("changes", changes)):
        for p in range(0, len(rows), 2500):
            z.writestr(f"{name}/{p // 2500 + 1:06}.ndjson", "\n".join(map(json.dumps, rows[p:p + 2500])) + "\n")
