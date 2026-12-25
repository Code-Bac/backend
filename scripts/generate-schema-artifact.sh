#!/usr/bin/env bash
set -euo pipefail

# Regenerates (or verifies with --check) artifacts/codebac_final_schema.sql from
# the EF Core migration history with deterministic LF line endings and UTF-8 (no BOM).
#
# Usage:
#   ./scripts/generate-schema-artifact.sh           # regenerate artifacts/codebac_final_schema.sql
#   ./scripts/generate-schema-artifact.sh --check   # fail non-zero if committed artifact has drifted
#   ./scripts/generate-schema-artifact.sh --no-build

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
TARGET_PATH="${REPO_ROOT}/artifacts/codebac_final_schema.sql"

CHECK_MODE=0
EF_ARGS=(
  ef migrations script --idempotent
  --project src/CodeBac.Infrastructure
  --startup-project src/CodeBac.WebApi
)
for arg in "$@"; do
  case "$arg" in
    --check) CHECK_MODE=1 ;;
    --no-build) EF_ARGS+=(--no-build --configuration Release) ;;
    *)
      echo "Unknown argument: $arg" >&2
      echo "Usage: $0 [--check] [--no-build]" >&2
      exit 2
      ;;
  esac
done

TMP_FILE="$(mktemp)"
trap 'rm -f "$TMP_FILE"' EXIT
EF_ARGS+=(--output "$TMP_FILE")

# Provide fallback config for CI / clean clones where appsettings.Local.json and user-secrets are absent.
export DatabaseProvider="${DatabaseProvider:-DefaultConnection}"
export ConnectionStrings__DefaultConnection="${ConnectionStrings__DefaultConnection:-Host=127.0.0.1;Port=5432;Database=codebac_schema_gen;Username=postgres;Password=postgres}"
export Jwt__Key="${Jwt__Key:-Schema_Artifact_Generation_Placeholder_Key_Min_32_Bytes!}"

cd "$REPO_ROOT"
dotnet "${EF_ARGS[@]}"

# Normalize CRLF -> LF and strip any UTF-8 BOM for cross-platform determinism.
python3 - "$TMP_FILE" <<'PY'
import pathlib, sys
p = pathlib.Path(sys.argv[1])
text = p.read_bytes().decode("utf-8-sig").replace("\r\n", "\n")
if not text.endswith("\n"):
    text += "\n"
p.write_bytes(text.encode("utf-8"))
PY

if [ "$CHECK_MODE" -eq 1 ]; then
  if [ ! -f "$TARGET_PATH" ]; then
    echo "Missing schema artifact: $TARGET_PATH" >&2
    exit 1
  fi
  diff -u "$TARGET_PATH" "$TMP_FILE"
  echo "Schema artifact is up to date: artifacts/codebac_final_schema.sql"
else
  mkdir -p "$(dirname "$TARGET_PATH")"
  cp "$TMP_FILE" "$TARGET_PATH"
  echo "Regenerated artifacts/codebac_final_schema.sql ($(wc -l < "$TARGET_PATH") lines)"
fi

