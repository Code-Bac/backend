"""Environment-driven configuration for the CodeBac AI Gateway adapter."""

from __future__ import annotations

import math
import os
from dataclasses import dataclass
from pathlib import Path

DEFAULT_GATEWAY_ENV_PATH = Path(__file__).resolve().parent / ".env"


def _parse_float(raw: str | None, default: float, minimum: float = 1.0, maximum: float = 300.0) -> float:
    cleaned = (raw or "").strip()
    if not cleaned:
        return default
    try:
        value = float(cleaned)
    except ValueError:
        return default
    if not math.isfinite(value):
        return default
    return max(minimum, min(maximum, value))


def _read_env_file(path: Path | None) -> dict[str, str]:
    """Read KEY=value lines from an optional .env file without mutating os.environ or logging values."""
    if path is None or not path.is_file():
        return {}
    values: dict[str, str] = {}
    with path.open(encoding="utf-8-sig") as handle:
        for line in handle:
            stripped = line.strip()
            if not stripped or stripped.startswith("#") or "=" not in stripped:
                continue
            key, val = stripped.split("=", 1)
            clean_key = key.strip().removeprefix("$env:")
            if clean_key:
                clean_val = val.strip()
                if len(clean_val) >= 2 and clean_val[0] == clean_val[-1] and clean_val[0] in ('"', "'"):
                    clean_val = clean_val[1:-1]
                values[clean_key] = clean_val
    return values


def _resolve_llm_field(
    primary_key: str,
    fallback_key: str,
    layers: list[tuple[str, dict[str, str]]],
) -> tuple[str, str | None]:
    """Resolve one LLM config field across precedence layers: (value, source_label)."""
    for label, mapping in layers:
        val = (mapping.get(primary_key) or "").strip()
        if val:
            return val, label
    for label, mapping in layers:
        val = (mapping.get(fallback_key) or "").strip()
        if val:
            return val, label
    return "", None


@dataclass(frozen=True)
class GatewaySettings:
    """Immutable configuration snapshot for all upstream AI services."""

    internal_key: str = ""
    tutor_service_url: str = "http://127.0.0.1:8000"
    review_service_url: str = "http://127.0.0.1:8001"
    summary_service_url: str = "http://127.0.0.1:8002"
    qgen_service_url: str = ""
    qgen_llm_base_url: str = ""
    qgen_llm_api_key: str = ""
    qgen_llm_model: str = ""
    qgen_llm_temperature: float = 0.3
    qgen_llm_config_source: str = "none"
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
        object.__setattr__(self, "qgen_llm_base_url", self.qgen_llm_base_url.strip().rstrip("/"))
        object.__setattr__(self, "qgen_llm_api_key", self.qgen_llm_api_key.strip())
        object.__setattr__(self, "qgen_llm_model", self.qgen_llm_model.strip())
        object.__setattr__(self, "internal_key", self.internal_key.strip())

    @property
    def qgen_llm_configured(self) -> bool:
        return bool(self.qgen_llm_base_url and self.qgen_llm_api_key and self.qgen_llm_model)


def load_settings(
    *,
    gateway_env_path: Path | None = DEFAULT_GATEWAY_ENV_PATH,
    environ: dict[str, str] | None = None,
) -> GatewaySettings:
    """Load gateway settings with strict precedence: process env > ai-gateway/.env > QGEN_LLM_ENV_FILE."""
    env_map = dict(os.environ) if environ is None else dict(environ)
    gw_file_map = _read_env_file(gateway_env_path)

    ext_env_raw = (env_map.get("QGEN_LLM_ENV_FILE") or gw_file_map.get("QGEN_LLM_ENV_FILE") or "").strip()
    ext_file_map = _read_env_file(Path(ext_env_raw)) if ext_env_raw else {}

    def _get(name: str, default: str = "") -> str:
        if name in env_map and env_map[name].strip():
            return env_map[name]
        if name in gw_file_map and gw_file_map[name].strip():
            return gw_file_map[name]
        return default

    layers: list[tuple[str, dict[str, str]]] = [
        ("env", env_map),
        ("ai-gateway/.env", gw_file_map),
    ]
    if ext_file_map:
        layers.append(("QGEN_LLM_ENV_FILE", ext_file_map))

    base_url, src_url = _resolve_llm_field("QGEN_LLM_BASE_URL", "LLM_BASE_URL", layers)
    api_key, src_key = _resolve_llm_field("QGEN_LLM_API_KEY", "LLM_API_KEY", layers)
    model, src_model = _resolve_llm_field("QGEN_LLM_MODEL", "LLM_MODEL", layers)

    used_sources = [s for s in (src_url, src_key, src_model) if s is not None]
    if not (base_url and api_key and model):
        config_source = "none"
    else:
        # Preserve deterministic precedence order if fields span layers.
        unique_sources = list(dict.fromkeys(used_sources))
        config_source = "+".join(unique_sources)

    return GatewaySettings(
        internal_key=_get("AI_GATEWAY_INTERNAL_KEY", ""),
        tutor_service_url=_get("TUTOR_SERVICE_URL", "http://127.0.0.1:8000"),
        review_service_url=_get("REVIEW_SERVICE_URL", "http://127.0.0.1:8001"),
        summary_service_url=_get("SUMMARY_SERVICE_URL", "http://127.0.0.1:8002"),
        qgen_service_url=_get("QGEN_SERVICE_URL", ""),
        qgen_llm_base_url=base_url,
        qgen_llm_api_key=api_key,
        qgen_llm_model=model,
        qgen_llm_temperature=_parse_float(_get("QGEN_LLM_TEMPERATURE", "0.3"), 0.3, minimum=0.0, maximum=2.0),
        qgen_llm_config_source=config_source,
        tutor_timeout=_parse_float(_get("TUTOR_TIMEOUT", "65"), 65.0),
        review_timeout=_parse_float(_get("REVIEW_TIMEOUT", "65"), 65.0),
        summary_timeout=_parse_float(_get("SUMMARY_TIMEOUT", "65"), 65.0),
        qgen_timeout=_parse_float(_get("QGEN_TIMEOUT", "120"), 120.0),
        health_timeout=_parse_float(_get("HEALTH_TIMEOUT", "3"), 3.0, minimum=0.5, maximum=30.0),
    )
