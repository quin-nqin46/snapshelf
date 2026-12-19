"""共享设计 token、主题输出和 QML 消费端契约。"""

import json
from pathlib import Path
import subprocess

import pytest

LINUX = Path(__file__).resolve().parents[1]
FILE = LINUX.parent / "shared" / "design-tokens.json"


def test_shared_tokens_and_fallback_match_design(helper):
    data = json.loads(FILE.read_text(encoding="utf-8"))
    assert helper.design_tokens.load() == data == helper.design_tokens.normalize({})
    assert len(data["typography"]) == 9
    assert data["typography"]["label-sm"]["role"] == "mono"
    assert data["typography"]["headline-lg"]["letterSpacing"] == -0.25
    assert all(style["role"] in data["fonts"] and style["lineHeight"] >= style["fontSize"]
               for style in data["typography"].values())
    assert data["motion"] == {"state-change": 120, "surface-enter": 220, "surface-exit": 160}
    assert (data["rounded"]["lg"], data["rounded"]["md"]) == (16, 12)
    assert sorted(data["spacing"].values()) == [4, 8, 12, 16, 24, 32]


@pytest.mark.parametrize("body", [None, b"{", b"null", b"[]", b"\xff"])
def test_missing_or_invalid_file(helper, tmp_path, body):
    path = tmp_path / "design-tokens.json"
    if body is not None:
        path.write_bytes(body)
    assert helper.design_tokens.load(path) == helper.design_tokens.normalize({})


def test_invalid_fields_do_not_discard_valid_siblings(helper, tmp_path):
    path = tmp_path / "tokens.json"
    path.write_text(json.dumps({
        "fonts": {"display": "  ", "body": " Test Sans ", "mono": "a,b"},
        "typography": {
            "headline-lg": {"role": [], "fontSize": 36, "lineHeight": 8, "letterSpacing": -3},
            "label-md": {"role": "mono", "fontSize": "13", "fontWeight": 501, "letterSpacing": 0.5},
        },
        "rounded": {"lg": 20, "md": -1, "sm": True, "xl": 65},
        "spacing": {"sm": 10, "md": 16, "lg": 0},
        "motion": {"state-change": False, "surface-enter": 300, "surface-exit": 1001},
    }), encoding="utf-8")
    data = helper.design_tokens.load(path)
    assert data["fonts"] == {"body": "Test Sans", "display": "Alatsi", "mono": "Red Hat Mono"}
    assert data["typography"]["headline-lg"] == {
        "role": "display", "fontSize": 36, "fontWeight": 400, "lineHeight": 36, "letterSpacing": -0.25,
    }
    assert data["typography"]["label-md"] == {
        "role": "mono", "fontSize": 12, "fontWeight": 500, "lineHeight": 16, "letterSpacing": 0.5,
    }
    assert data["rounded"] == {"sm": 4, "default": 8, "md": 12, "lg": 20, "xl": 24, "full": 9999}
    assert data["spacing"]["sm"] == 8 and data["spacing"]["md"] == data["spacing"]["lg"] == 16
    assert data["motion"] == {"state-change": 120, "surface-enter": 300, "surface-exit": 160}


def test_theme_current_and_set_use_shared_tokens(helper, capsys):
    user = helper.DATA / "themes" / "custom.json"
    user.parent.mkdir(parents=True)
    user.write_text('{"name":"Custom","designTokens":{"motion":false}}', encoding="utf-8")
    for theme in ("custom", "omarchy", "cobalt", "cobalt-dark", "polaroid-blue"):
        assert helper.cmd_theme_set(theme) == 0
        data = json.loads(capsys.readouterr().out)
        assert data["designTokens"] == helper.design_tokens.load()
        assert data["id"] == theme
        assert helper.cmd_theme_current() == 0
        assert json.loads(capsys.readouterr().out) == data
    assert "designTokens" not in helper.read_settings_obj()


def test_qml_font_roles_and_fallback(helper):
    source = (LINUX / "fonts.js").read_text(encoding="utf-8").split("\n", 1)[1]
    script = """
        const Qt = {fontFamilies: () => ["Alatsi", "Noto Sans SC"]};
    """ + source + """
        console.log(JSON.stringify([family("Alatsi", "display"),
            family("Instrument Sans", "body"), family("Red Hat Mono", "mono")]));
    """
    assert json.loads(subprocess.check_output(["node", "-e", script])) == ["Alatsi", "Noto Sans SC", "monospace"]


def test_qml_gallery_bindings_and_install_manifest():
    engine = (LINUX / "ThemeEngine.qml").read_text(encoding="utf-8")
    gallery = (LINUX / "GalleryWindow.qml").read_text(encoding="utf-8")
    assert "spec.designTokens" in engine
    assert "g.cardMuted" in engine and "contrastRatio(galleryCardMutedOverrideColor, galleryFrame) >= 4.5" in engine
    assert "color: win.galleryTheme.galleryCardMuted" in gallery
    assert 'textFont("label-sm")' in gallery
    for key in ("rounded.lg", "rounded.md", "spacing.sm", "surfaceEnter", "surfaceExit", "galleryMotion"):
        assert "win.galleryTheme." + key in gallery
    for name in ("state-change", "surface-enter", "surface-exit"):
        assert f'tokens.motion["{name}"]' in engine
    manifest = (LINUX / "manifest.txt").read_text(encoding="utf-8").splitlines()
    assert "shared/design-tokens.json" in manifest
    assert "linux/xitu_lib/design_tokens.py" in manifest
