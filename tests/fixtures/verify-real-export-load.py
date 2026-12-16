#!/usr/bin/env python3
"""Paired CI only: authenticated real SQL/worker/export acceptance, not a production benchmark."""
import collections
import csv
import io
import json
import os
import pathlib
import re
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import xml.etree.ElementTree as ET
import zipfile


def require(condition, message):
    if not condition:
        raise AssertionError(message)


with open(os.environ["REPORT_BINDING_BROWSER_READY_FILE"], encoding="utf-8") as file:
    fixture = json.load(file)
export = fixture["exports"]
load = fixture["exportLoad"]
base = fixture["baseUrl"]
require(re.fullmatch(r"http://127\.0\.0\.1:\d+", base), "Expected disposable loopback fixture")
require(load["spreadsheetRowsPerDataset"] == 11104 and load["pdfRowsPerDataset"] == 1104, "Unexpected load profile")
root = "/Report/IndependentExportJobs"
process_id = int(load["processId"])
require(process_id > 1 and pathlib.Path(f"/proc/{process_id}/stat").is_file(), "Missing fixture process")


def call(path, body=None, token=None, expected=200):
    headers = {"Authorization": "Bearer " + (token or export["token"])}
    if body is not None:
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(base + path,
        data=json.dumps(body).encode() if body is not None else None, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=100) as response:
            require(response.status == expected, f"Unexpected response status for {path}")
            return response.read(), response.headers
    except urllib.error.HTTPError as error:
        require(error.code == expected, f"Unexpected HTTP status {error.code} for {path}")
        return b"", error.headers


def read(path, body=None, token=None):
    return json.loads(call(path, body, token)[0])


class ProcessSampler:
    """Linux process-tree observations; summed RSS double-counts shared pages.
    CPU ticks are a lower bound: short-lived children may escape sampling."""
    def __init__(self, pid):
        self.pid = pid
        self.stop = threading.Event()
        self.page_size = os.sysconf("SC_PAGE_SIZE")
        self.ticks = os.sysconf("SC_CLK_TCK")
        self.baseline = None
        self.peak = 0
        self.cpu_initial = {}
        self.cpu_last = {}
        self.samples = 0
        self.error = None
        self.thread = threading.Thread(target=self.run, daemon=True)

    def sample(self):
        processes = {}
        for path in pathlib.Path("/proc").iterdir():
            if not path.name.isdigit():
                continue
            try:
                raw = (path / "stat").read_text()
                # comm can contain spaces/parentheses; fields begin after last ')'.
                fields = raw[raw.rfind(")") + 2:].split()
                pid = int(path.name)
                processes[pid] = (int(fields[1]), int(fields[19]),
                    int(fields[11]) + int(fields[12]), max(0, int(fields[21])))
            except (OSError, ValueError, IndexError):
                continue
        require(self.pid in processes, "Fixture process disappeared")
        descendants = {self.pid}
        while True:
            children = {pid for pid, row in processes.items() if row[0] in descendants}
            if children <= descendants:
                break
            descendants |= children
        rss = 0
        for pid in descendants:
            _, start, ticks, pages = processes[pid]
            key = (pid, start)
            rss += pages * self.page_size
            if key not in self.cpu_initial:
                self.cpu_initial[key] = ticks if self.samples == 0 else 0
            self.cpu_last[key] = ticks
        if self.baseline is None:
            self.baseline = rss
        self.peak = max(self.peak, rss)
        self.samples += 1

    def run(self):
        try:
            while not self.stop.wait(0.25):
                self.sample()
        except Exception as error:
            self.error = error

    def __enter__(self):
        self.sample()
        self.thread.start()
        return self

    def __exit__(self, kind, value, trace):
        self.stop.set()
        self.thread.join()
        if kind is None:
            if self.error:
                raise self.error
            self.sample()

    def report(self):
        cpu_seconds = sum(max(0, end - self.cpu_initial[key])
                          for key, end in self.cpu_last.items()) / self.ticks
        return dict(samples=self.samples, rssBaselineBytes=self.baseline,
                    rssPeakSampleBytes=self.peak, cpuSecondsObserved=round(cpu_seconds, 3))


def validate_rows(rows, dataset):
    expected = (collections.Counter({("1", "1.23"): 10000, ("1", "12.34"): 1104})
                if dataset == 1 else
                collections.Counter({("1.23", ""): 10000, ("12.34", ""): 1104}))
    actual = collections.Counter()
    for row in rows:
        require(len(row) == 2, f"Unexpected dataset {dataset} column count")
        actual[tuple(row)] += 1
    require(actual == expected, f"Dataset {dataset} complete value/count mismatch: {sum(actual.values())} rows")


def validate_csv(data):
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        require(archive.testzip() is None, "CSV archive CRC mismatch")
        with archive.open("report-index.csv") as raw:
            index = list(csv.reader(io.TextIOWrapper(raw, encoding="utf-8-sig", newline="")))
        require(len(index) == 3 and all(row[4:6] == ["11104", "100"] for row in index[1:]),
                "CSV index must distinguish full export from preview")
        for dataset in (1, 2):
            with archive.open(f"dataset-{dataset:03}.csv") as raw:
                rows = csv.reader(io.TextIOWrapper(raw, encoding="utf-8-sig", newline=""))
                require(len(next(rows)) == 2, "CSV header width")
                validate_rows(rows, dataset)


NS = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"


def validate_xlsx(data):
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        require(archive.testzip() is None, "XLSX CRC mismatch")
        workbook = ET.fromstring(archive.read("xl/workbook.xml"))
        sheets = {sheet.attrib["name"]: sheet.attrib["sheetId"] for sheet in workbook.iter(NS + "sheet")}
        for dataset in (1, 2):
            sheet_id = sheets[f"داده {dataset:02}-1"]
            def rows():
                with archive.open(f"xl/worksheets/sheet{sheet_id}.xml") as raw:
                    for _, node in ET.iterparse(raw, events=("end",)):
                        if node.tag != NS + "row":
                            continue
                        cells = ["", ""]
                        for cell in node.findall(NS + "c"):
                            address = cell.attrib["r"]
                            col = address[0]
                            require(col in ("A", "B"), "Unexpected XLSX data column")
                            cells[ord(col)-ord("A")] = (cell.findtext(NS + "v")
                                or "".join(t.text or "" for t in cell.iter(NS + "t")))
                        if node.attrib["r"] != "1":
                            yield cells
                        node.clear()
            validate_rows(rows(), dataset)


def validate_pdf(data, score_count=2208):
    require(data.startswith(b"%PDF-"), "Missing PDF signature")
    with tempfile.TemporaryDirectory(prefix="rpt-load-verify-") as work:
        path = pathlib.Path(work) / "report.pdf"
        path.write_bytes(data)
        info = subprocess.check_output([os.environ["REPORT_TEST_PDFINFO"], str(path)], text=True, timeout=30)
        pages = int(re.search(r"^Pages:\s+(\d+)", info, re.M).group(1))
        require(pages >= 12, "PDF did not assemble all data chunks")
        text = subprocess.check_output(["pdftotext", "-layout", str(path), "-"], text=True, timeout=60)
        # One visible Score column per dataset, no footer on this fixture.
        count = len(re.findall(r"(?<![\d.])12\.34(?![\d.])", text))
        require(count == score_count, f"Expected {score_count} PDF score cells, got {count}")
        require(not re.search(r"(?<![\d.])(?:1\.23|999\.99)(?![\d.])", text),
                "Filtered or unauthorized value leaked into PDF")
    return pages


history_path = root + "/History?" + urllib.parse.urlencode(dict(reportGuid=export["reportGuid"], page=1))
history = read(history_path)
require(any(x["id"] == export["cancelledId"] and x["status"] == "Cancelled" for x in history["items"]),
        "Missing pre-seeded cancelled job")
require(read(history_path, token=export["otherToken"])["items"] == [], "Cross-owner history leak")
call("/Report/IndependentExportJobsFixture/StartWorker", {}, token=export["otherToken"], expected=404)
def parameter(parameter_id, value):
    return dict(parameterId=parameter_id, value=dict(mode="value", values=[value]))


def concurrent_batch():
    # Admit two distinct PDF jobs before enabling either worker. The second
    # changes a bound parameter and must contain a different number of values.
    snapshot_path = "/Report/IndependentExportJobsFixture/Snapshot"
    call(snapshot_path, token=export["otherToken"], expected=404)
    pdf_input = [parameter(load["minimumParameterId"], "12.34")]
    specifications = [
        ("pdf-a", "pdf", pdf_input, 2208),
        ("pdf-b", "pdf", pdf_input + [parameter(load["rightParameterId"], "12.34")], 3312),
        ("csv", "csv", [], None),
        ("xlsx", "xlsx", [], None),
    ]
    jobs = {}
    for label, format, inputs, score_count in specifications:
        body = dict(reportGuid=export["reportGuid"], expectedRevision=export["revisionGuid"],
                    format=format, idempotencyKey=str(uuid.uuid4()), inputs=inputs)
        job = read(root + "/", body)
        require(job["status"] == "Queued", "Concurrent batch must be queued before startup")
        jobs[job["id"]] = (label, format, score_count)
    require(len(jobs) == 4, "Expected four distinct durable jobs")

    def snapshot():
        return {row["guid"]: row for row in read(snapshot_path) if row["guid"] in jobs}

    queued = snapshot()
    require(len(queued) == 4 and all(j["status"] == "Queued" and j["attempts"] == 0
                                   for j in queued.values()), "Invalid initial batch state")
    peak_running = 0
    peak_pdf_running = 0
    with ProcessSampler(process_id) as sampler:
        started = time.monotonic()
        call("/Report/IndependentExportJobsFixture/StartWorker", {})
        deadline = time.monotonic() + 240
        while True:
            states = snapshot()
            require(len(states) == 4, "Missing durable batch job")
            require(all(j["status"] in ("Queued", "Running", "Succeeded")
                        for j in states.values()), "Unexpected concurrent batch terminal state")
            running = [j for j in states.values() if j["status"] == "Running"]
            peak_running = max(peak_running, len(running))
            peak_pdf_running = max(peak_pdf_running, sum(j["format"] == "pdf" for j in running))
            require(len(running) <= 2, "Concurrent queue policy exceeded")
            if all(j["status"] == "Succeeded" for j in states.values()):
                require(all(j["attempts"] == 1 for j in states.values()), "Unexpected job retry")
                break
            require(time.monotonic() < deadline, "Concurrent batch timed out")
            time.sleep(0.25)
        ready = time.monotonic()
    require(peak_running == 2 and peak_pdf_running == 2,
            "Did not observe two simultaneously running PDF jobs in one SQL snapshot")
    for job_id, (label, format, score_count) in jobs.items():
        status = read(root + "/" + job_id)
        require(status["status"] == "Succeeded" and status["canDownload"], "Batch output unavailable")
        data, headers = call(root + "/" + job_id + "/Download")
        require(len(data) > 100 and "no-store" in headers["Cache-Control"], "Invalid batch download")
        if format == "pdf":
            pages = validate_pdf(data, score_count)
            require(headers.get_content_type() == "application/pdf", "PDF MIME mismatch")
        elif format == "csv":
            validate_csv(data)
            pages = None
        else:
            validate_xlsx(data)
            pages = None
        call(root + "/" + job_id + "/Download", token=export["otherToken"], expected=404)
        print("Concurrent export output:", json.dumps(dict(label=label, format=format,
            bytes=len(data), pages=pages, scoreCells=score_count)), flush=True)
    print("Concurrent export batch:", json.dumps(dict(jobs=4, peakRunning=peak_running,
        peakPdfRunning=peak_pdf_running, drainSeconds=round(ready-started, 3),
        **sampler.report())), flush=True)


if load.get("concurrent"):
    concurrent_batch()

# Retain the single-job measurements. In concurrent mode the renderer is warm
# after the batch, so these numbers are diagnostic and not a cold-start comparison.
for format in ("csv", "xlsx", "pdf"):
    inputs = ([dict(parameterId=load["minimumParameterId"], value=dict(mode="value", values=["12.34"]))]
              if format == "pdf" else [])
    body = dict(reportGuid=export["reportGuid"], expectedRevision=export["revisionGuid"],
                format=format, idempotencyKey=str(uuid.uuid4()), inputs=inputs)
    with ProcessSampler(process_id) as sampler:
        started = time.monotonic()
        job = read(root + "/", body)
        require(job["status"] == "Queued", "Admission must return durable queued state")
        job_id = job["id"]
        if format == "csv" and not load.get("concurrent"):
            call("/Report/IndependentExportJobsFixture/StartWorker", {})
        deadline = time.monotonic() + (240 if format == "pdf" else 90)
        while True:
            status = read(root + "/" + job_id)
            if status["status"] == "Succeeded":
                require(status["canDownload"], "Succeeded job must be downloadable")
                break
            require(status["status"] in ("Queued", "Running"), f"{format}: {status['status']}")
            require(time.monotonic() < deadline, f"{format} worker timed out")
            time.sleep(1)
        ready = time.monotonic()
        data, headers = call(root + "/" + job_id + "/Download")
        downloaded = time.monotonic()
        require(len(data) > 100 and "no-store" in headers["Cache-Control"], "Invalid private download")
    pages = None
    if format == "csv":
        require(headers.get_content_type() == "application/zip", "CSV archive MIME mismatch")
        validate_csv(data)
    elif format == "xlsx":
        require(headers.get_content_type() == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "XLSX MIME mismatch")
        validate_xlsx(data)
    else:
        require(headers.get_content_type() == "application/pdf", "PDF MIME mismatch")
        pages = validate_pdf(data)
    call(root + "/" + job_id + "/Download", token=export["otherToken"], expected=404)
    print("Real export load:", json.dumps(dict(format=format,
        rows=2208 if format == "pdf" else 22208, bytes=len(data), pages=pages,
        admissionToReadySeconds=round(ready-started, 3), downloadSeconds=round(downloaded-ready, 3),
        **sampler.report())), flush=True)
print("All three large real exports verified with restricted SQL, native renderers and private downloads", flush=True)
