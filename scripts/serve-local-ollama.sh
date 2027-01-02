#!/bin/sh
# Manual, loopback-only server. No pull, inference, permanent settings or service installation.
set -eu
export OLLAMA_HOST=127.0.0.1:11434 OLLAMA_NO_CLOUD=1
export OLLAMA_NUM_PARALLEL=1 OLLAMA_MAX_LOADED_MODELS=1 OLLAMA_CONTEXT_LENGTH=32768
exec ollama serve
