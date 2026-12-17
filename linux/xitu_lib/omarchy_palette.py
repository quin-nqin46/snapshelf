"""Read Omarchy 4.6's committed theme and optional user shell roles."""

import ctypes
import ctypes.util
import os
import re
import selectors
import shutil
import signal
import subprocess
import time

try:
    import tomllib
except ImportError:  # Python 3.10 uses the built-in Xitu palette.
    tomllib = None


def color(value):
    if not isinstance(value, str):
        return None
    value = value.strip().lower()
    if re.fullmatch(r"#[0-9a-f]{6}", value):
        return value
    if re.fullmatch(r"#[0-9a-f]{3}", value):
        return "#" + "".join(c * 2 for c in value[1:])
    # Shell roles can use Hyprland gradient stops with a trailing alpha.
    match = re.fullmatch(r"(?:rgb\(([0-9a-f]{6})\)|rgba\(([0-9a-f]{6})[0-9a-f]{2}\))", value)
    return "#" + (match[1] or match[2]) if match else None


def _rgb(value):
    return tuple(int(value[i:i + 2], 16) for i in (1, 3, 5))


def mix(base, overlay, amount):
    channels = (round(a + (b - a) * amount) for a, b in zip(_rgb(base), _rgb(overlay)))
    return "#" + "".join(f"{channel:02x}" for channel in channels)


def luminance(value):
    channels = [channel / 255 for channel in _rgb(value)]
    linear = [c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4 for c in channels]
    return sum(c * weight for c, weight in zip(linear, (0.2126, 0.7152, 0.0722)))


def contrast(text, background):
    light, dark = sorted((luminance(text), luminance(background)), reverse=True)
    return (light + 0.05) / (dark + 0.05)


def readable(text, background, minimum=4.5):
    """Keep the theme color when possible, measuring against the actual background."""
    if contrast(text, background) >= minimum:
        return text
    target = max(("#000000", "#ffffff"), key=lambda pole: contrast(pole, background))
    for step in range(1, 20):
        candidate = mix(text, target, step / 20)
        if contrast(candidate, background) >= minimum:
            return candidate
    return target


def _read_toml(path):
    with path.open("rb") as stream:
        return tomllib.load(stream)


def _shell_roles(path):
    try:
        data = _read_toml(path)
    except FileNotFoundError:
        return {}
    return {f"{section}.{key}": value for section, table in data.items()
            if isinstance(table, dict) for key, value in table.items()}


def _paths(home):
    current = home / ".local/state/omarchy/current"
    theme = current / "theme"
    return (
        current / "theme.generation",
        current / "theme.name",
        theme / "colors.toml",
        theme / "shell.toml",
        home / ".config/omarchy/shell.toml",
    )


def _signature(path):
    try:
        stat = path.stat()
        return stat.st_dev, stat.st_ino, stat.st_size, stat.st_mtime_ns, stat.st_ctime_ns
    except OSError:
        return None


def _snapshot(paths):
    return tuple(_signature(path) for path in paths)


def read_palette(home):
    if tomllib is None:
        return None

    paths = _paths(home)
    generation, theme_name, colors, theme_shell, user_shell = paths
    try:
        before = _snapshot(paths)
        revision = generation.read_text(encoding="utf-8").strip()
        name = theme_name.read_text(encoding="utf-8").strip()
        palette = _read_toml(colors)
        shell = _shell_roles(theme_shell)
        shell.update(_shell_roles(user_shell))
        if not name or not revision or before != _snapshot(paths):
            return None
    except (OSError, ValueError):
        return None

    background = color(palette.get("background"))
    foreground = color(palette.get("foreground"))
    if not background or not foreground:
        return None
    accent = color(palette.get("accent")) or foreground
    mode = palette.get("mode")
    if mode not in ("dark", "light"):
        mode = "dark" if luminance(background) < luminance(foreground) else "light"

    def role(token):
        seen = set()
        while token in shell and token not in seen:
            seen.add(token)
            raw = shell[token]
            parts = raw.split() if isinstance(raw, str) else []
            token = parts[0].lower() if parts else ""
        return foreground if token == "text" else color(token) or color(palette.get(token))

    surface = role("popups.background") or background
    ink = role("popups.text") or foreground
    elevated_key, high_key = ("lighter_background", "dark_background") if mode == "dark" else (
        "dark_background", "darker_background")
    elevated = color(palette.get(elevated_key)) or mix(surface, ink, 0.08)
    high = color(palette.get(high_key)) or mix(surface, ink, 0.14)
    primary = readable(accent, surface)
    muted = color(palette.get("muted")) or mix(ink, surface, 0.25)
    border = role("popups.border") or color(palette.get("border")) or accent
    selection = color(palette.get("selection")) or primary

    return {
        "name": name, "mode": mode,
        "surface": surface, "surfaceContainer": elevated, "surfaceContainerHigh": high,
        "viewSurface": elevated, "viewAlternate": high,
        "onSurface": readable(ink, surface), "onSurfaceVariant": readable(muted, surface),
        "onView": readable(ink, elevated), "onButton": readable(ink, elevated),
        "primary": primary,
        "outline": readable(role("controls.normal-border") or border, elevated, 3),
        "outlineVariant": readable(border, surface, 3),
        "selection": selection, "onSelection": readable(ink, selection),
        "error": readable(color(palette.get("red")) or accent, surface),
    }


def _set_pdeathsig():
    for name in (None, ctypes.util.find_library("c"), "libc.so.6", "libc.so"):
        try:
            lib = ctypes.CDLL(name, use_errno=True)
            lib.prctl(1, signal.SIGTERM)
            return
        except (OSError, AttributeError, TypeError):
            continue


def _nearest_existing_dir(path):
    if path.is_dir():
        return path
    cur = path.parent
    while cur != cur.parent:
        if cur.is_dir():
            return cur
        cur = cur.parent
    return cur if cur.is_dir() else None


def _watch_plan(home):
    current = home / ".local/state/omarchy/current"
    targets = (current, current / "theme", home / ".config/omarchy")
    watch_dirs = []
    seen = set()
    plan_sig = []
    for target in targets:
        if target.is_dir():
            try:
                st = target.stat()
                resolved = target.resolve()
                plan_sig.append(("dir", str(resolved), st.st_dev, st.st_ino))
                if resolved not in seen:
                    seen.add(resolved)
                    watch_dirs.append(str(target))
            except OSError:
                pass
        else:
            anc = _nearest_existing_dir(target.parent)
            if anc is not None:
                try:
                    st = anc.stat()
                    resolved = anc.resolve()
                    plan_sig.append(("anc", str(resolved), st.st_dev, st.st_ino))
                    if resolved not in seen:
                        seen.add(resolved)
                        watch_dirs.append(str(anc))
                except OSError:
                    pass
    return watch_dirs, tuple(plan_sig)


def _read_fd_lines(fd, buf):
    try:
        chunk = os.read(fd, 4096)
    except OSError:
        return [], True
    if not chunk:
        tail = bytes(buf).decode("utf-8", "replace").rstrip("\r\n")
        buf.clear()
        return ([tail] if tail else []), True
    buf.extend(chunk)
    lines = []
    while True:
        idx = buf.find(b"\n")
        if idx < 0:
            break
        lines.append(bytes(buf[:idx]).decode("utf-8", "replace").rstrip("\r"))
        del buf[:idx + 1]
    return lines, False


def _terminate_proc(proc):
    try:
        proc.terminate()
    except OSError:
        pass
    try:
        proc.wait(timeout=1)
    except subprocess.TimeoutExpired:
        try:
            proc.kill()
        except OSError:
            pass
        proc.wait()


def _attempt_emit(home, watched, observed, last_palette, emit, retry_delay=0.05, max_retries=4):
    snapshot = _snapshot(watched)
    if snapshot == observed:
        return observed, last_palette
    observed = snapshot
    for attempt in range(max_retries):
        current_snap = _snapshot(watched)
        palette = read_palette(home)
        if palette is not None and current_snap == _snapshot(watched):
            observed = current_snap
            if palette != last_palette:
                emit(palette)
                last_palette = palette
            break
        if attempt < max_retries - 1:
            time.sleep(retry_delay)
            observed = _snapshot(watched)
    return observed, last_palette


def watch(home, emit, fallback_interval=60.0, retry_delay=0.05, coalesce_delay=0.05):
    """Monitor state and override paths via inotifywait, including atomic replacements and theme swaps."""
    if tomllib is None:
        return 0

    paths = _paths(home)
    watched = (paths[0].parent, paths[2].parent, *paths)
    observed = None
    last_palette = None

    observed, last_palette = _attempt_emit(
        home, watched, observed, last_palette, emit, retry_delay=retry_delay
    )

    if not shutil.which("inotifywait"):
        while True:
            time.sleep(fallback_interval)
            observed, last_palette = _attempt_emit(
                home, watched, observed, last_palette, emit, retry_delay=retry_delay
            )

    while True:
        watch_dirs, plan_sig = _watch_plan(home)
        if not watch_dirs:
            time.sleep(fallback_interval)
            observed, last_palette = _attempt_emit(
                home, watched, observed, last_palette, emit, retry_delay=retry_delay
            )
            continue

        proc = subprocess.Popen(
            [
                "inotifywait", "-m", "-q",
                "-e", "close_write,moved_to,moved_from,create,delete,delete_self,move_self",
                "--format", "%e\t%w%f",
                *watch_dirs,
            ],
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            bufsize=0,
            preexec_fn=_set_pdeathsig,
        )
        need_rearm = False
        buf = bytearray()
        try:
            assert proc.stdout is not None
            fd = proc.stdout.fileno()
            # Re-check after arming inotifywait so changes during re-arm are not missed.
            observed, last_palette = _attempt_emit(
                home, watched, observed, last_palette, emit, retry_delay=retry_delay
            )
            if _watch_plan(home)[1] != plan_sig:
                need_rearm = True

            with selectors.DefaultSelector() as sel:
                sel.register(fd, selectors.EVENT_READ)
                while not need_rearm:
                    sel.select()
                    lines, eof = _read_fd_lines(fd, buf)
                    # Briefly coalesce bursty multi-file theme switch events.
                    burst = list(lines)
                    if not eof and coalesce_delay > 0:
                        for _ in range(5):
                            if not sel.select(timeout=coalesce_delay):
                                break
                            more, eof = _read_fd_lines(fd, buf)
                            burst.extend(more)
                            if eof:
                                break

                    for line in burst:
                        sep = line.find("\t")
                        if sep < 0:
                            continue
                        ev_set = set(line[:sep].split(","))
                        if "DELETE_SELF" in ev_set or "MOVE_SELF" in ev_set or "IGNORED" in ev_set:
                            need_rearm = True

                    if not need_rearm and _watch_plan(home)[1] != plan_sig:
                        need_rearm = True

                    observed, last_palette = _attempt_emit(
                        home, watched, observed, last_palette, emit, retry_delay=retry_delay
                    )
                    if eof:
                        if not need_rearm:
                            return proc.poll() or 0
                        break
        finally:
            if proc.poll() is None:
                _terminate_proc(proc)

        if not need_rearm:
            return proc.returncode or 0
