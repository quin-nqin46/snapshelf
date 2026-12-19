"""共享图库尺寸用逻辑像素，动效用毫秒。逐字段校验规则与 DesignTokens.cs 一致。"""

import json
import re
from pathlib import Path

TOKEN_FILE = Path(__file__).resolve().parents[2] / "shared" / "design-tokens.json"
FONTS = {"display": "Alatsi", "body": "Instrument Sans", "mono": "Red Hat Mono"}
STYLES = {
    "headline-lg": ("display", 24, 400, 32, -0.25),
    "headline-sm": ("display", 20, 400, 28, 0),
    "title-md": ("body", 16, 600, 24, 0),
    "title-sm": ("body", 14, 600, 20, 0.1),
    "body-md": ("body", 14, 400, 20, 0.1),
    "body-sm": ("body", 12, 400, 16, 0.2),
    "label-lg": ("body", 14, 500, 20, 0.1),
    "label-md": ("body", 12, 500, 16, 0.3),
    "label-sm": ("mono", 12, 500, 16, 0.2),
}


def _obj(value):
    return value if isinstance(value, dict) else {}


def _integer(value, fallback, low, high, step=1):
    if type(value) is int and low <= value <= high and value % step == 0:
        return value
    return fallback


def normalize(data):
    data = _obj(data)
    fonts = FONTS.copy()
    for role in fonts:
        family = _obj(data.get("fonts")).get(role)
        if isinstance(family, str) and re.fullmatch(r"[^\x00-\x1f,#]{1,80}", family) and family.strip():
            fonts[role] = family.strip()

    typography = {}
    for name, (role, size, weight, height, tracking) in STYLES.items():
        style = _obj(_obj(data.get("typography")).get(name))
        if style.get("role") in tuple(FONTS):
            role = style["role"]
        size = _integer(style.get("fontSize"), size, 8, 48)
        spacing = style.get("letterSpacing")
        typography[name] = {
            "role": role,
            "fontSize": size,
            "fontWeight": _integer(style.get("fontWeight"), weight, 100, 900, 100),
            "lineHeight": _integer(style.get("lineHeight"), max(height, size), size, 80),
            "letterSpacing": spacing if type(spacing) in (int, float) and -2 <= spacing <= 4 else tracking,
        }

    def scale(key, defaults, low, high, step=1):
        values = _obj(data.get(key))
        return {k: _integer(values.get(k), v, low, high, step) for k, v in defaults.items()}

    rounded = scale("rounded", {"sm": 4, "default": 8, "md": 12, "lg": 16, "xl": 24}, 0, 64)
    rounded["full"] = 9999  # 胶囊按控件实际高度折算
    return {
        "fonts": fonts,
        "typography": typography,
        "rounded": rounded,
        "spacing": scale("spacing", {"xs": 4, "sm": 8, "md": 12, "lg": 16, "xl": 24, "2xl": 32}, 4, 64, 4),
        "motion": scale("motion", {"state-change": 120, "surface-enter": 220, "surface-exit": 160}, 1, 1000),
    }


def load(path=TOKEN_FILE):
    try:
        return normalize(json.loads(path.read_text(encoding="utf-8")))
    except (OSError, ValueError, RecursionError):
        return normalize({})
