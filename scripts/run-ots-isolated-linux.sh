#!/bin/sh
# Trusted Linux x64 launcher for the private OTS bundle. No direct-execution fallback.
# Requires administrator-provisioned bubblewrap, util-linux and compatible system libraries.
set -eu
[ "$#" -eq 3 ] || exit 64
[ -x /usr/bin/bwrap ] && [ -x /usr/bin/prlimit ] || exit 69
work=$(pwd -P)
[ "$2" = "$work/input.font" ] && [ "$3" = "$work/output.sfnt" ] || exit 64
[ -f "$2" ] && [ ! -L "$2" ] && [ ! -e "$3" ] && [ ! -L "$3" ] || exit 64
[ -x "$1" ] && [ ! -L "$1" ] || exit 64
case "$1" in
    /*/ots-sanitize) bundle=${1%/ots-sanitize} ;;
    *) exit 64 ;;
esac
[ -f "$bundle/ots-bundle.json" ] && [ ! -L "$bundle/ots-bundle.json" ] || exit 64
[ "$(/usr/bin/realpath -e -- "$bundle")" = "$bundle" ] || exit 64
[ "$work" != "$bundle" ] || exit 64
# Mount only the trusted bundle, system library trees and the single private job.
# No host home, application files, credentials, network namespace or host /proc.
# The parent adapter enforces its wall-clock timeout independently.
exec /usr/bin/prlimit --as=1073741824 --cpu=20 --fsize=64000000 --nofile=64 --core=0 -- \
    /usr/bin/bwrap --unshare-all --unshare-user --die-with-parent --new-session --cap-drop ALL \
    --ro-bind /usr/lib /usr/lib --ro-bind /lib /lib --ro-bind /lib64 /lib64 \
    --dev /dev --dir /etc --dir /tmp --ro-bind "$bundle" /opt/ots \
    --bind "$work" /work --ro-bind "$2" /work/input.font \
    --remount-ro / --chdir /work --clearenv \
    --setenv LANG C --setenv LC_ALL C --setenv HOME /work \
    --setenv TMPDIR /work --setenv TMP /work --setenv TEMP /work \
    -- /opt/ots/ots-sanitize /work/input.font /work/output.sfnt
