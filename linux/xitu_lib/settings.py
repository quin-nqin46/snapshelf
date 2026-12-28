"""Settings storage and values shared by the gallery and settings window."""

import json

RETENTION_OPTIONS = ((7, "7 天"), (30, "30 天"), (90, "90 天"), (365, "1 年"), (0, "永久"))
COLLECT_OPTIONS = (
    ("all", "截图和复制的图片"),
    ("screenshots", "只要截图"),
    ("own", "只要系图自己截的图"),
)


def read_settings_obj(path, log):
    """给会写回的命令用。文件坏了就抛错，免得用空对象把原文件盖掉。"""
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError:
        if path.is_symlink():
            raise
        return {}
    except json.JSONDecodeError as e:
        log(f"settings.json 解析失败：{e}")
        raise
    if not isinstance(data, dict):
        log("settings.json 不是对象，拒绝写入")
        raise ValueError("settings.json 不是对象")
    return data


def save_settings(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    tmp.replace(path)


def collect_image_urls(settings):
    value = settings.get("CollectImageUrls")
    return value if isinstance(value, bool) else True


def retention_days(settings):
    days = settings.get("RetentionDays")
    if days is None:
        return 30
    try:
        return int(days)
    except (TypeError, ValueError):
        return 30


def retention_label(settings):
    days = retention_days(settings)
    return {7: "7 天", 30: "30 天", 90: "90 天", 365: "1 年", 0: "永久"}.get(days, f"{days} 天")


def _key_name(vk):
    if 0x30 <= vk <= 0x39 or 0x41 <= vk <= 0x5A:
        return chr(vk)
    if 0x70 <= vk <= 0x87:
        return "F" + str(vk - 0x6F)
    return {
        0x2C: "PrtSc", 0x0D: "Enter", 0x20: "Space", 0x09: "Tab", 0x1B: "Esc",
        0x2E: "Delete", 0x08: "Backspace", 0x25: "Left", 0x26: "Up", 0x27: "Right", 0x28: "Down",
    }.get(vk, "VK" + format(vk, "X"))


DEFAULT_CAPTURE_LABEL = "Ctrl+Shift+A"


def capture_label(settings):
    """空状态那行字。没设过或设了不能注册的键时显示 Ctrl+Shift+A：同 Windows 默认，也是 install.sh 写进 Hyprland 的绑定。"""
    try:
        mods = int(settings.get("CaptureModifiers") or 0)
        key = int(settings.get("CaptureKey") or 0)
    except (TypeError, ValueError):
        mods, key = 0, 0
    modifiers = (0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5)
    if key == 0 or key in modifiers or (key != 0x2C and mods == 0):
        return DEFAULT_CAPTURE_LABEL
    parts = []
    if mods & 0x0002:
        parts.append("Ctrl")
    if mods & 0x0001:
        parts.append("Alt")
    if mods & 0x0004:
        parts.append("Shift")
    if mods & 0x0008:
        parts.append("Win")
    parts.append(_key_name(key))
    return "+".join(parts)
