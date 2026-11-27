#!/usr/bin/env bash
# THROWAWAY Phase 0 spike 2. Run inside MSYS2: the packages FFmpeg's configure/make need.
# pacman verifies each package against the MSYS2 keyring (SigLevel in /etc/pacman.conf).
set -euo pipefail
pacman -S --noconfirm --needed make nasm diffutils pkgconf
pacman -Q make nasm diffutils pkgconf
grep -E '^SigLevel' /etc/pacman.conf
