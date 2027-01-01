"""Runs unittest discovery and writes TestForge's result file."""
import io
import json
import os
import sys
import time
import traceback
import unittest


class Result(unittest.TextTestResult):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.records = {}
        self.errors_outside = []
        self._started = 0.0

    def startTest(self, test):
        self._started = time.perf_counter()
        self.records[test.id()] = {"key": test.id(), "status": "Passed"}
        super().startTest(test)

    def stopTest(self, test):
        record = self.records[test.id()]
        record["durationMs"] = (time.perf_counter() - self._started) * 1000
        # With buffer=True the streams hold this test's output until super().stopTest resets them.
        record["stdOut"] = sys.stdout.getvalue() if hasattr(sys.stdout, "getvalue") else ""
        record["stdErr"] = sys.stderr.getvalue() if hasattr(sys.stderr, "getvalue") else ""
        super().stopTest(test)

    def _fail(self, test, status, err):
        record = self.records.get(test.id())
        text = "".join(traceback.format_exception(*err))
        if record is None:
            # setUpClass / module import errors are not tied to a running test.
            self.errors_outside.append("%s: %s" % (test.id(), text))
            return
        record.update(status=status, errorMessage=str(err[1]), exceptionType=err[0].__name__, stackTrace=text)

    def addFailure(self, test, err):
        self._fail(test, "Failed", err)
        super().addFailure(test, err)

    def addError(self, test, err):
        self._fail(test, "Failed", err)
        super().addError(test, err)

    def addSubTest(self, test, subtest, err):
        if err is not None:
            self._fail(test, "Failed", err)
        super().addSubTest(test, subtest, err)

    def addUnexpectedSuccess(self, test):
        self.records[test.id()].update(status="Failed", errorMessage="Unexpected success")
        super().addUnexpectedSuccess(test)

    def addSkip(self, test, reason):
        if test.id() in self.records:
            self.records[test.id()].update(status="Skipped", errorMessage=reason)
        super().addSkip(test, reason)


def flatten(suite):
    for item in suite:
        if isinstance(item, unittest.TestSuite):
            yield from flatten(item)
        else:
            yield item


def main():
    sys.path.insert(0, os.getcwd())
    selection = None
    if os.environ.get("TESTFORGE_SELECTION"):
        with open(os.environ["TESTFORGE_SELECTION"], encoding="utf-8") as handle:
            selection = set(json.load(handle))
    tests = list(flatten(unittest.defaultTestLoader.discover(".", pattern="test*.py", top_level_dir=".")))
    errors = []
    load_failures = [t for t in tests if t.__class__.__name__ == "_FailedTest"]
    for failed in load_failures:
        errors.append("%s: %s" % (failed.id(), getattr(failed, "_exception", "import failed")))
    tests = [t for t in tests if t not in load_failures and (selection is None or t.id() in selection)]
    result = unittest.TextTestRunner(stream=io.TextIOWrapper(sys.stderr.buffer, encoding="utf-8"), resultclass=Result, buffer=True, verbosity=2).run(unittest.TestSuite(tests))
    with open(os.environ["TESTFORGE_RESULTS"], "w", encoding="utf-8") as handle:
        json.dump({"results": list(result.records.values()), "errors": errors + result.errors_outside}, handle)


if __name__ == "__main__":
    main()
