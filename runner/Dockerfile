# CodeBac sandboxed code runner.
# Runs as root ONLY so it can create the network namespace (unshare --net);
# student code itself drops to `nobody` and loses all network access.

FROM python:3.12-slim

# util-linux provides unshare(1) for the network-namespace drop.
RUN apt-get update \
    && apt-get install -y --no-install-recommends util-linux \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

COPY requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt

COPY main.py sandbox.py ./

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

EXPOSE 8080

# Production must set RUNNER_INTERNAL_KEY (the API sends it as X-Internal-Key).
CMD ["uvicorn", "main:app", "--host", "0.0.0.0", "--port", "8080", "--workers", "1"]
