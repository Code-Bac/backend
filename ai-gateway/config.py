"""Environment-driven configuration for the CodeBac AI Gateway adapter."""

from __future__ import annotations

import math
import os
from dataclasses import dataclass


def _parse_float(name: str, default: float, minimum: float = 1.0, maximum: float = 300.0) -> float:
    raw = os.environ.get(name, "").strip()
    if not raw:
        return default
    try:
        value = float(raw)
    except ValueError:
        return default
    if not math.isfinite(value):
        return default
    return max(minimum, min(maximum, value))


@dataclass(frozen=True)
class GatewaySettings:
    """Immutable configuration snapshot for all upstream AI services."""

    internal_key: str = ""
    tutor_service_url: str = "http://127.0.0.1:8000"
    review_service_url: str = "http://127.0.0.1:8001"
    summary_service_url: str = "http://127.0.0.1:8002"
    qgen_service_url: str = ""
    tutor_timeout: float = 65.0
    review_timeout: float = 65.0
    summary_timeout: float = 65.0
    qgen_timeout: float = 120.0
    health_timeout: float = 3.0

    def __post_init__(self) -> None:
        object.__setattr__(self, "tutor_service_url", self.tutor_service_url.strip().rstrip("/"))
        object.__setattr__(self, "review_service_url", self.review_service_url.strip().rstrip("/"))
        object.__setattr__(self, "summary_service_url", self.summary_service_url.strip().rstrip("/"))
        object.__setattr__(self, "qgen_service_url", self.qgen_service_url.strip().rstrip("/"))
        object.__setattr__(self, "internal_key", self.internal_key.strip())


def load_settings() -> GatewaySettings:
    """Load gateway configuration from process environment variables."""
    return GatewaySettings(
        internal_key=os.environ.get("AI_GATEWAY_INTERNAL_KEY", ""),
        tutor_service_url=os.environ.get("TUTOR_SERVICE_URL", "http://127.0.0.1:8000"),
        review_service_url=os.environ.get("REVIEW_SERVICE_URL", "http://127.0.0.1:8001"),
        summary_service_url=os.environ.get("SUMMARY_SERVICE_URL", "http://127.0.0.1:8002"),
        qgen_service_url=os.environ.get("QGEN_SERVICE_URL", ""),
        tutor_timeout=_parse_float("TUTOR_TIMEOUT", 65.0),
        review_timeout=_parse_float("REVIEW_TIMEOUT", 65.0),
        summary_timeout=_parse_float("SUMMARY_TIMEOUT", 65.0),
        qgen_timeout=_parse_float("QGEN_TIMEOUT", 120.0),
        health_timeout=_parse_float("HEALTH_TIMEOUT", 3.0, minimum=0.5, maximum=30.0),
    )

