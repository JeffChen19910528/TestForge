"""pytest plugin that writes TestForge's result file. Loaded with -p, never copied into the project."""
import json
import os

import pytest

_results = {}
_errors = []


def _entry(nodeid):
    return _results.setdefault(nodeid, {"key": nodeid, "status": "Passed", "durationMs": 0.0, "stdOut": "", "stdErr": ""})


@pytest.hookimpl(hookwrapper=True)
def pytest_runtest_makereport(item, call):
    outcome = yield
    report = outcome.get_result()
    report.tf_exception = call.excinfo.typename if call.excinfo else None
    report.tf_message = str(call.excinfo.value) if call.excinfo else None


def pytest_runtest_logreport(report):
    entry = _entry(report.nodeid)
    entry["durationMs"] += report.duration * 1000
    if report.when == "teardown":
        # The teardown report carries the output captured over all phases.
        entry["stdOut"] = report.capstdout
        entry["stdErr"] = report.capstderr
    if report.skipped:
        entry["status"] = "Skipped"
        if isinstance(report.longrepr, tuple):
            entry["errorMessage"] = report.longrepr[2]
    elif report.failed:
        # A broken fixture is not the same thing as a failing assertion.
        entry["status"] = "Failed" if report.when == "call" else "InfrastructureError"
        entry["errorMessage"] = getattr(report, "tf_message", None)
        entry["exceptionType"] = getattr(report, "tf_exception", None)
        entry["stackTrace"] = report.longreprtext
        crash = getattr(report.longrepr, "reprcrash", None)
        if crash is not None:
            entry["sourceLine"] = crash.lineno


def pytest_collectreport(report):
    if report.failed:
        _errors.append("%s: %s" % (report.nodeid, report.longreprtext))


def pytest_sessionfinish(session, exitstatus):
    with open(os.environ["TESTFORGE_RESULTS"], "w", encoding="utf-8") as handle:
        json.dump({"results": list(_results.values()), "errors": _errors}, handle)
