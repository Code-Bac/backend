# CodeBac sandboxed code runner.
# Runs as root ONLY so it can create namespaces (unshare) and drop privileges
# via setpriv --no-new-privs to `nobody` before running student code.

FROM python:3.12-slim

# util-linux provides unshare(1), prlimit(1), and setpriv(1).
# Strip SUID/SGID bits from container binaries to shrink privilege-escalation surface.
RUN apt-get update \
    && apt-get install -y --no-install-recommends util-linux \
    && rm -rf /var/lib/apt/lists/* \
    && find / -xdev -perm /6000 -exec chmod a-s {} + 2>/dev/null || true

WORKDIR /app

COPY requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt

COPY main.py sandbox.py ./
RUN chmod 700 /app && chmod 600 /app/main.py /app/sandbox.py

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    SANDBOX_STRICT=1

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8080/health', timeout=3)" || exit 1

# Production must set RUNNER_INTERNAL_KEY (>= 32 chars; API sends X-Internal-Key).
CMD ["uvicorn", "main:app", "--host", "0.0.0.0", "--port", "8080", "--workers", "1", "--limit-concurrency", "16", "--timeout-keep-alive", "5", "--no-server-header"]
