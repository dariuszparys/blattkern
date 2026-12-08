#!/usr/bin/env bash
# Compatibility entry point for the portable package-consumer checks.
set -euo pipefail
exec python3 "$(dirname "$0")/package-consumer.py" "$@"
