#!/usr/bin/env bash
# Install from the local build in dist/ (run ./build.sh first).
# Same options as install.sh: --appimage, --uninstall, --help.
exec "$(dirname "${BASH_SOURCE[0]}")/install.sh" --local "$@"
