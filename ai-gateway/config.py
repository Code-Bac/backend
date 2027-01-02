"""Environment-driven configuration for the CodeBac AI Gateway adapter."""

from __future__ import annotations

import math
import os
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlparse

DEFAULT_GATEWAY_ENV_PATH = Path(__file__).resolve().parent / ".env"
MIN_INTERNAL_KEY_LENGTH = 32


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


def _parse_int(raw: str | None, default: int, minimum: int = 1, maximum: int = 1024) -> int:
    cleaned = (raw or "").strip()
    if not cleaned:
        return default
    try:
        value = int(cleaned)
    except ValueError:
        return default
    return max(minimum, min(maximum, value))


def _is_loopback_host(host: str | None) -> bool:
    if not host:
        return False
    lowered = host.strip().lower()
    return lowered in ("127.0.0.1", "localhost", "::1")


def _validate_upstream_url(name: str, raw_url: str, *, require_https: bool = False) -> str:
    cleaned = raw_url.strip().rstrip("/")
    if not cleaned:
        return ""
    parsed = urlparse(cleaned)
    if parsed.scheme not in ("http", "https") or not parsed.hostname:
        raise ValueError(f"{name} must be a valid http(s) URL.")
    if parsed.username is not None or parsed.password is not None:
        raise ValueError(f"{name} must not contain embedded credentials.")
    if require_https and parsed.scheme != "https" and not _is_loopback_host(parsed.hostname):
        raise ValueError(f"{name} must use https:// in production.")
    return cleaned


def sanitize_url_for_log(url: str) -> str:
    """Strip credentials and query strings before logging upstream URLs."""
    parsed = urlparse(url)
    if not parsed.scheme or not parsed.hostname:
        return "<invalid-url>"
    port = f":{parsed.port}" if parsed.port else ""
    return f"{parsed.scheme}://{parsed.hostname}{port}{parsed.path}"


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
    allow_insecure_no_auth: bool = False
    is_production: bool = False
    enable_docs: bool = False
    tutor_service_url: str = "http://127.0.0.1:8000"
    review_service_url: str = "http://127.0.0.1:8001"
    summary_service_url: str = "http://127.0.0.1:8002"
    qgen_service_url: str = ""
    qgen_llm_base_url: str = ""
    qgen_llm_api_key: str = ""
    qgen_llm_model: str = ""
    qgen_llm_temperature: float = 0.3
    qgen_llm_max_tokens: int = 2048
    qgen_llm_config_source: str = "none"
    tutor_timeout: float = 60.0
    review_timeout: float = 60.0
    summary_timeout: float = 60.0
    qgen_timeout: float = 110.0
    health_timeout: float = 3.0
    max_concurrent_requests: int = 16
    max_request_body_bytes: int = 256 * 1024

    def __post_init__(self) -> None:
        object.__setattr__(self, "tutor_service_url", _validate_upstream_url("TUTOR_SERVICE_URL", self.tutor_service_url))
        object.__setattr__(self, "review_service_url", _validate_upstream_url("REVIEW_SERVICE_URL", self.review_service_url))
        object.__setattr__(self, "summary_service_url", _validate_upstream_url("SUMMARY_SERVICE_URL", self.summary_service_url))
        object.__setattr__(self, "qgen_service_url", _validate_upstream_url("QGEN_SERVICE_URL", self.qgen_service_url))
        object.__setattr__(
            self,
            "qgen_llm_base_url",
            _validate_upstream_url("QGEN_LLM_BASE_URL", self.qgen_llm_base_url, require_https=self.is_production),
        )
        object.__setattr__(self, "qgen_llm_api_key", self.qgen_llm_api_key.strip())
        object.__setattr__(self, "qgen_llm_model", self.qgen_llm_model.strip())
        object.__setattr__(self, "internal_key", self.internal_key.strip())
        if self.is_production:
            object.__setattr__(self, "allow_insecure_no_auth", False)
            object.__setattr__(self, "enable_docs", False)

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
    is_production = (
        env_map.get("RENDER", "").strip().lower() == "true"
        or env_map.get("ENVIRONMENT", "").strip().lower() == "production"
    )
    gw_file_map = {} if is_production else _read_env_file(gateway_env_path)

    ext_env_raw = "" if is_production else (env_map.get("QGEN_LLM_ENV_FILE") or gw_file_map.get("QGEN_LLM_ENV_FILE") or "").strip()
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

    default_tutor = "" if is_production else "http://127.0.0.1:8000"
    default_review = "" if is_production else "http://127.0.0.1:8001"
    default_summary = "" if is_production else "http://127.0.0.1:8002"

    return GatewaySettings(
        internal_key=_get("AI_GATEWAY_INTERNAL_KEY", ""),
        allow_insecure_no_auth=(_get("ALLOW_INSECURE_NO_AUTH", "0").strip() == "1") and not is_production,
        is_production=is_production,
        enable_docs=(_get("ENABLE_DOCS", "0").strip() == "1") and not is_production,
        tutor_service_url=_get("TUTOR_SERVICE_URL", default_tutor),
        review_service_url=_get("REVIEW_SERVICE_URL", default_review),
        summary_service_url=_get("SUMMARY_SERVICE_URL", default_summary),
        qgen_service_url=_get("QGEN_SERVICE_URL", ""),
        qgen_llm_base_url=base_url,
        qgen_llm_api_key=api_key,
        qgen_llm_model=model,
        qgen_llm_temperature=_parse_float(_get("QGEN_LLM_TEMPERATURE", "0.3"), 0.3, minimum=0.0, maximum=2.0),
        qgen_llm_max_tokens=_parse_int(_get("QGEN_LLM_MAX_TOKENS", "2048"), 2048, minimum=256, maximum=8192),
        qgen_llm_config_source=config_source,
        tutor_timeout=_parse_float(_get("TUTOR_TIMEOUT", "60"), 60.0),
        review_timeout=_parse_float(_get("REVIEW_TIMEOUT", "60"), 60.0),
        summary_timeout=_parse_float(_get("SUMMARY_TIMEOUT", "60"), 60.0),
        qgen_timeout=_parse_float(_get("QGEN_TIMEOUT", "110"), 110.0),
        health_timeout=_parse_float(_get("HEALTH_TIMEOUT", "3"), 3.0, minimum=0.5, maximum=30.0),
        max_concurrent_requests=_parse_int(_get("AI_GATEWAY_MAX_CONCURRENT", "16"), 16, minimum=1, maximum=128),
    )
