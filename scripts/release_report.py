"""Builds the release acceptance report from the result files of real test runs.

Every count comes from a file under artifacts/test-results; a missing file is reported as NOT VERIFIED.
"""
import hashlib
import html
import json
import pathlib
import subprocess
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
RESULTS = ROOT / "artifacts" / "test-results"
OUT = ROOT / "artifacts" / "reports"


def trx(path):
    if not path.exists():
        return None
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    return [(r.get("testName"), r.get("outcome")) for r in ET.parse(path).getroot().findall(".//t:UnitTestResult", ns)]


def junit(path):
    if not path.exists():
        return None
    cases = []
    for case in ET.parse(path).getroot().iter("testcase"):
        failed = case.find("failure") is not None or case.find("error") is not None
        outcome = "Failed" if failed else "Skipped" if case.find("skipped") is not None else "Passed"
        cases.append((f"{case.get('classname')}: {case.get('name')}", outcome))
    return cases


def listed(path):
    if not path.exists():
        return None
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    return [(c["name"], c["status"]) for c in (data["cases"] if isinstance(data, dict) else data)]


def suite(platform, category, cases, source):
    entry = {"platform": platform, "category": category, "source": source.relative_to(ROOT).as_posix()}
    if cases is None:
        return {**entry, "status": "NOT VERIFIED", "total": 0, "passed": 0, "failed": 0, "skipped": 0, "cases": []}
    count = lambda outcome: sum(1 for _, o in cases if o == outcome)
    passed, skipped = count("Passed"), count("Skipped") + count("NotExecuted")
    failed = len(cases) - passed - skipped
    return {**entry, "status": "Passed" if cases and failed == 0 and skipped == 0 else "FAILED", "total": len(cases),
            "passed": passed, "failed": failed, "skipped": skipped,
            "cases": [{"name": n, "outcome": o} for n, o in cases]}


def collect():
    suites = []
    for platform, folder in (("Windows", RESULTS / "windows"), ("Linux (WSL2)", RESULTS / "linux")):
        for category, name, reader in (
                ("Backend unit", "UnitTests.trx", trx), ("Integration (includes persistence, resources, security)", "IntegrationTests.trx", trx),
                ("Adapter contract", "ContractTests.trx", trx), ("Frontend unit", "frontend.xml", junit), ("Playwright E2E", "e2e.xml", junit)):
            suites.append(suite(platform, category, reader(folder / name), folder / name))
    for platform, category, path in (
            ("Windows", "Code signing modes", RESULTS / "signing.json"),
            ("Windows", "Installer, upgrade, uninstall, portable", RESULTS / "windows-acceptance.json"),
            ("Linux (WSL2)", "Linux package runtime (normal user)", RESULTS / "linux" / "linux-smoke.json"),
            ("Linux (WSL2)", "Linux package runtime (root: full disk, second user)", RESULTS / "linux" / "linux-smoke-root.json"),
            ("Linux (WSL2)", ".deb, AppImage, upgrade from 1.0.1, systemd deployment", RESULTS / "linux" / "packages.json")):
        suites.append(suite(platform, category, listed(path), path))
    return suites


NARRATIVE = {
    "Implemented and verified": [
        "Local CI/CD pipelines: YAML validation, graph and cycle detection, runner with retry, timeout, cancellation, interruption recovery, conditions, artifacts with SHA-256, analytics and graphical designer.",
        "Triggers: commit, branch, file, schedule and webhook; optional git hooks that preserve existing hooks.",
        "Deployment to a directory with pre-check, health check and rollback (Windows); a real Docker build, run, rollback and refusal of a foreign container (Windows); a systemd user unit (WSL2).",
        "API token authentication; class coverage for .NET and Python; RabbitMQ, Redis Streams and Kafka against real brokers; disposable PostgreSQL and SQL Server (Windows with Docker).",
        "Dashboard in English and Traditional Chinese.",
        "Windows installer and portable zip, including upgrade from the preserved 1.0.1 installer. Linux tar.gz, .deb and AppImage, including upgrade of real 1.0.1 data, in WSL2."
    ],
    "Implemented but not fully verified": [
        "IIS and Windows Service deployment: validation and pre-checks only; no administrator environment was available.",
        "AppImage was run with APPIMAGE_EXTRACT_AND_RUN because FUSE was not available; a FUSE mount was not exercised.",
        "The push trigger follows remote-tracking branches; it was not exercised against a real remote server.",
        "Linux diagnostics timeout is NOT fully fixed. Cause: a cold file cache (not CPU load). Tool checks and browser checks are now requested separately, so tool results appear after about 12 s, but after dropping the page cache the browser checks still took 59-64 s in three of three runs (44 s for the whole request before the change, in an earlier three runs). Warm, five consecutive E2E runs passed 24/24 with diagnostics answered in 8-10 s."
    ],
    "Not implemented": [
        "Remote build agents or distributed execution.",
        "Translation of server messages, logs, reports and documentation other than the README."
    ],
    "Blocked by environment limitations": [
        "Linux contract tests for Docker deployment, PostgreSQL and SQL Server fail in the WSL2 distribution because it has no Docker CLI; those three are verified on Windows only.",
        "Physical Linux hardware or a clean virtual machine: only WSL2 was available. Linux ARM64 is not verified.",
        "A clean Windows virtual machine; Windows results come from the development machine.",
        "Trusted code signing: no production certificate; the installer is an unsigned development build."
    ]
}


def main():
    suites = collect()
    deliverables = []
    for relative in ("artifacts/installer/TestForge-Setup-1.1.0.exe", "artifacts/installer/TestForge-1.1.0-win-x64-portable.zip",
                     "artifacts/linux/TestForge-1.1.0-linux-x64.tar.gz", "artifacts/linux/TestForge-1.1.0-linux-x64.deb",
                     "artifacts/linux/TestForge-1.1.0-linux-x64.AppImage"):
        file = ROOT / relative
        deliverables.append({"path": relative, "signing": "Unsigned / Development Build" if "installer" in relative else "not signed",
                             "bytes": file.stat().st_size if file.exists() else None,
                             "sha256": hashlib.sha256(file.read_bytes()).hexdigest() if file.exists() else None})
    commit = subprocess.run(["git", "rev-parse", "--short", "HEAD"], cwd=ROOT, capture_output=True, text=True).stdout.strip()
    environment = (RESULTS / "linux" / "environment.txt")
    report = {"product": "TestForge", "version": "1.1.0", "date": "2027-01-01", "commit": commit,
              "environments": {"Windows": "Windows 11 Pro 10.0.26300 (development machine)",
                               "Linux (WSL2)": environment.read_text(encoding="utf-8").strip() if environment.exists() else "NOT VERIFIED"},
              "suites": suites, "deliverables": deliverables, **{k: v for k, v in NARRATIVE.items()}}
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "RELEASE_1.1.0_ACCEPTANCE_REPORT.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")

    e = html.escape
    rows = "".join(f"<tr class='{'ok' if s['status'] == 'Passed' else 'bad'}'><td>{e(s['platform'])}</td><td>{e(s['category'])}</td>"
                   f"<td>{s['status']}</td><td>{s['passed']}</td><td>{s['failed']}</td><td>{s['skipped']}</td></tr>" for s in suites)
    details = "".join(f"<details><summary>{e(s['platform'])} - {e(s['category'])} ({s['total']})</summary><ul>"
                      + "".join(f"<li>{e(c['outcome'])}: {e(c['name'])}</li>" for c in s["cases"]) + "</ul></details>" for s in suites)
    sections = "".join(f"<h2>{e(k)}</h2><ul>" + "".join(f"<li>{e(i)}</li>" for i in v) + "</ul>" for k, v in NARRATIVE.items())
    files = "".join(f"<tr><td>{e(d['path'])}</td><td>{e(d['signing'])}</td><td>{d['bytes'] or 'MISSING'}</td><td><code>{d['sha256'] or ''}</code></td></tr>" for d in deliverables)
    env = "".join(f"<li><b>{e(k)}:</b> {e(v)}</li>" for k, v in report["environments"].items())
    (OUT / "RELEASE_1.1.0_ACCEPTANCE_REPORT.html").write_text(f"""<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"><title>TestForge 1.1.0 acceptance</title>
<style>body{{font:14px system-ui,sans-serif;margin:24px;max-width:1100px}}table{{border-collapse:collapse;width:100%}}td,th{{border:1px solid #ccc;padding:4px 8px;text-align:left}}
.ok td:nth-child(3){{color:#137333}}.bad td:nth-child(3){{color:#b00020;font-weight:bold}}code{{font-size:11px;word-break:break-all}}</style></head><body>
<h1>TestForge 1.1.0 - release acceptance</h1><p>{report['date']}, commit {commit}</p><ul>{env}</ul>
<p>WSL2 results are not results from a physical Linux machine or a clean virtual machine.</p>
<h2>Test results</h2><table><tr><th>Platform</th><th>Category</th><th>Status</th><th>Passed</th><th>Failed</th><th>Skipped</th></tr>{rows}</table>
<h2>Deliverables</h2><table><tr><th>File</th><th>Signing</th><th>Bytes</th><th>SHA-256</th></tr>{files}</table>
{sections}<h2>Every test case</h2>{details}</body></html>""", encoding="utf-8")
    md = ["# TestForge 1.1.0 acceptance report", "", f"Date {report['date']}. Generated by `scripts/release_report.py` from test result files.",
          "WSL2 results are not results from a physical Linux machine or a clean virtual machine.", ""]
    md += [f"- **{k}:** {v}" for k, v in report["environments"].items()]
    md += ["", "## Test results", "", "| Platform | Category | Status | Passed | Failed | Skipped |", "| --- | --- | --- | --- | --- | --- |"]
    md += [f"| {s['platform']} | {s['category']} | {s['status']} | {s['passed']} | {s['failed']} | {s['skipped']} |" for s in suites]
    md += ["", "## Deliverables", "", "| File | Bytes | SHA-256 |", "| --- | --- | --- |"]
    md += [f"| `{d['path']}` | {d['bytes'] or 'MISSING'} | `{d['sha256'] or ''}` |" for d in deliverables]
    for title, items in NARRATIVE.items():
        md += ["", f"## {title}", ""] + [f"- {i}" for i in items]
    (ROOT / "docs" / "releases" / "RELEASE_1.1.0_ACCEPTANCE_REPORT.md").write_text("\n".join(md) + "\n", encoding="utf-8", newline="\n")
    for s in suites:
        print(f"{s['platform']:13} {s['category']:55} {s['status']:12} {s['passed']}/{s['total']}")


if __name__ == "__main__":
    main()
