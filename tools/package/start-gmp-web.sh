#!/bin/sh
# GMP Web: starts the server and opens the page in your browser. Ctrl+C stops it.
cd "$(dirname "$0")" && exec ./GmpWeb --open "$@"
