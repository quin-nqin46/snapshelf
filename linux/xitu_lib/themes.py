"""Theme identifiers, defaults and schema normalization."""

import re

THEME_ID = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")
# 缺字段时补这套。和 shared/themes/polaroid-blue.json 一致；那个文件读不了才用到这里。
THEME_FALLBACK = {
    "name": "主题蓝绳 + 拍立得",
    "accent": "#3D6FE0",
    "rope": {
        "color": "accent-strong", "width": 3, "shadowColor": "rgba(20,30,60,0.20)",
        "shadowWidth": 4, "shadowOffset": 2, "texture": "none",
    },
    "ends": {
        "style": "pin", "inset": 40, "pinColor": "#FFFFFF",
        "pinRing": "rgba(30,40,70,0.20)", "dotColor": "accent-strong",
        "radius": 8, "dotRadius": 3.5,
    },
    "clip": {
        "color": "accent-strong", "width": 12, "height": 22, "radius": 3,
        "highlight": "rgba(255,255,255,0.55)", "highlightWidth": 2, "highlightHeight": 16,
        "highlightRadius": 1, "highlightShift": -2.5, "above": 10, "below": 12,
        "border": "", "shadow": True,
    },
    "frame": {
        "paper": "#FFFFFF", "padLeft": 7, "padTop": 7, "padRight": 7, "padBottom": 22,
        "radius": 4, "photoRadius": 2,
    },
    "hint": {"bg": "#FFFFFF", "fg": "#2E3440", "border": "rgba(30,40,70,0.20)"},
    "gallery": {"bg": "#F6F1E7"},
}
_COLOR_TOKEN = ("accent", "accent-strong")
# gallery 的可选角色色，缺省时由 ThemeEngine.qml / ThemeSpec.cs 按底色派生。
GALLERY_ROLES = ("fg", "muted", "primary", "hover", "selected", "outline", "card", "cardMuted", "danger")
_COLOR = re.compile(
    r"^(#[0-9A-Fa-f]{6}|#[0-9A-Fa-f]{8}|rgba?\(\s*\d+\s*,\s*\d+\s*,\s*\d+\s*(?:,\s*[0-9.]+\s*)?\))$"
)


def _color(value, default, allow_empty=False):
    if isinstance(value, str) and value.strip() in _COLOR_TOKEN:
        return value.strip()
    if isinstance(value, str) and value.strip() == "" and allow_empty:
        return ""
    if isinstance(value, str) and _COLOR.match(value.strip()):
        return value.strip()
    return default


def _num(value, default):
    try:
        n = float(value)
    except (TypeError, ValueError):
        return float(default)
    if n != n:
        return float(default)
    return n


def _gallery(gallery, base):
    out = {"bg": _color(gallery.get("bg"), base.get("bg") or "#F6F1E7")}
    for key in GALLERY_ROLES:
        value = _color(gallery.get(key), "")
        if not value:
            value = _color(base.get(key), "")
        if value:
            out[key] = value
    return out


def normalize_theme(data, template=None):
    base = template if template is not None else THEME_FALLBACK
    src = data if isinstance(data, dict) else {}
    rope = src.get("rope") if isinstance(src.get("rope"), dict) else {}
    ends = src.get("ends") if isinstance(src.get("ends"), dict) else {}
    clip = src.get("clip") if isinstance(src.get("clip"), dict) else {}
    frame = src.get("frame") if isinstance(src.get("frame"), dict) else {}
    hint = src.get("hint") if isinstance(src.get("hint"), dict) else {}
    gallery = src.get("gallery") if isinstance(src.get("gallery"), dict) else {}
    br, be, bc, bf, bh = (base[k] for k in ("rope", "ends", "clip", "frame", "hint"))
    bg = base.get("gallery") if isinstance(base.get("gallery"), dict) else {}
    name = src.get("name")
    if not isinstance(name, str) or not name.strip():
        name = base.get("name") or "主题蓝绳 + 拍立得"
    accent = _color(src.get("accent"), base.get("accent") or "#3D6FE0")
    style = ends.get("style") if ends.get("style") in ("pin", "knot", "none") else be["style"]
    texture = rope.get("texture") if rope.get("texture") in ("none", "twist") else br["texture"]
    shadow = clip.get("shadow") if isinstance(clip.get("shadow"), bool) else bool(bc["shadow"])
    return {
        "name": name.strip(),
        "accent": accent,
        "rope": {
            "color": _color(rope.get("color"), br["color"]),
            "width": _num(rope.get("width"), br["width"]),
            "shadowColor": _color(rope.get("shadowColor"), br["shadowColor"]),
            "shadowWidth": _num(rope.get("shadowWidth"), br["shadowWidth"]),
            "shadowOffset": _num(rope.get("shadowOffset"), br["shadowOffset"]),
            "texture": texture,
        },
        "ends": {
            "style": style,
            "inset": _num(ends.get("inset"), be["inset"]),
            "pinColor": _color(ends.get("pinColor"), be["pinColor"]),
            "pinRing": _color(ends.get("pinRing"), be["pinRing"]),
            "dotColor": _color(ends.get("dotColor"), be["dotColor"]),
            "radius": _num(ends.get("radius"), be["radius"]),
            "dotRadius": _num(ends.get("dotRadius"), be["dotRadius"]),
        },
        "clip": {
            "color": _color(clip.get("color"), bc["color"]),
            "width": _num(clip.get("width"), bc["width"]),
            "height": _num(clip.get("height"), bc["height"]),
            "radius": _num(clip.get("radius"), bc["radius"]),
            "highlight": _color(clip.get("highlight"), bc["highlight"], allow_empty=True),
            "highlightWidth": _num(clip.get("highlightWidth"), bc["highlightWidth"]),
            "highlightHeight": _num(clip.get("highlightHeight"), bc["highlightHeight"]),
            "highlightRadius": _num(clip.get("highlightRadius"), bc["highlightRadius"]),
            "highlightShift": _num(clip.get("highlightShift"), bc["highlightShift"]),
            "above": _num(clip.get("above"), bc["above"]),
            "below": _num(clip.get("below"), bc["below"]),
            "border": _color(clip.get("border"), bc["border"], allow_empty=True),
            "shadow": shadow,
        },
        "frame": {
            "paper": _color(frame.get("paper"), bf["paper"]),
            "padLeft": _num(frame.get("padLeft"), bf["padLeft"]),
            "padTop": _num(frame.get("padTop"), bf["padTop"]),
            "padRight": _num(frame.get("padRight"), bf["padRight"]),
            "padBottom": _num(frame.get("padBottom"), bf["padBottom"]),
            "radius": _num(frame.get("radius"), bf["radius"]),
            "photoRadius": _num(frame.get("photoRadius"), bf["photoRadius"]),
        },
        "hint": {
            "bg": _color(hint.get("bg"), bh["bg"]),
            "fg": _color(hint.get("fg"), bh["fg"]),
            "border": _color(hint.get("border"), bh["border"], allow_empty=True),
        },
        "gallery": _gallery(gallery, bg),
    }
