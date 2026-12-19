pragma ComponentBehavior: Bound
import QtQuick
import Quickshell
import Quickshell.Io
import "fonts.js" as F

// 主题：内置 shared/themes/<id>.json（和 Windows 版共用），用户 ~/.local/share/Xitu/themes/<id>.json（同 id 用户优先）。
// 颜色字面量在这里解析。"accent" 可以跟着一份外部 qml 里的 activeWorkspaceBackground，明暗看另一份
// env 的 theme=（环境变量 XITU_ACCENT_QML / XITU_ACCENT_STATE）。KDE 上没有外部覆盖时跟随系统强调色。
// "accent-strong" 用同一色相，饱和度不低于 0.65，HSL 亮度高于 0.52 时压到 0.52。
Item {
    id: engine

    required property string helper
    property string pythonBin: Quickshell.env("XITU_PYTHON") || "python3"
    required property string home

    property string themeId: "polaroid-blue"
    property string themeName: "主题蓝绳 + 拍立得"
    property var spec: ({})
    property bool specReady: false
    property int rev: 0

    // 主题 JSON 里可选的 gallery 角色色；空串表示缺省，走自动派生。
    property string galleryFgOpt: ""
    property string galleryMutedOpt: ""
    property string galleryPrimaryOpt: ""
    property string galleryHoverOpt: ""
    property string gallerySelectedOpt: ""
    property string galleryOutlineOpt: ""
    property string galleryCardOpt: ""
    property string galleryCardMutedOpt: ""
    property string galleryDangerOpt: ""

    property color accent: "#3D6FE0"
    property color accentStrong: "#2C62DD"
    property color scratch: "#3D6FE0"
    property color galleryBg: "#F6F1E7"
    property bool accentReady: false
    property string accentKey: ""
    property string accentNote: ""

    property color ropeColor: "#3D6FE0"
    property real ropeWidth: 3
    property color ropeShadow: Qt.rgba(20 / 255, 30 / 255, 60 / 255, 0.20)
    property real ropeShadowWidth: 4
    property real ropeShadowOffset: 2
    property string ropeTexture: "none"

    property string endStyle: "pin"
    property real endInset: 40
    property color pinColor: "#FFFFFF"
    property color pinRing: Qt.rgba(30 / 255, 40 / 255, 70 / 255, 0.20)
    property color dotColor: "#3D6FE0"
    property real endRadius: 8
    property real dotRadius: 3.5

    property color clipColor: "#3D6FE0"
    property string clipCss: "#3D6FE0"
    property real clipWidth: 12
    property real clipHeight: 22
    property real clipRadius: 3
    property color clipBorder: "transparent"
    property bool clipBorderOn: false
    property bool highlightOn: true
    property color highlightColor: Qt.rgba(1, 1, 1, 0.55)
    property real highlightWidth: 2
    property real highlightHeight: 16
    property real highlightRadius: 1
    property real highlightShift: -2.5
    property real clipAbove: 10
    property real clipBelow: 12
    property bool clipShadow: true

    property color framePaper: "#FFFFFF"
    property real padLeft: 7
    property real padTop: 7
    property real padRight: 7
    property real padBottom: 22
    property real frameRadius: 4
    property real photoRadius: 2

    property color hintBg: "#FFFFFF"
    property color hintFg: "#2E3440"
    property color hintBorder: Qt.rgba(30 / 255, 40 / 255, 70 / 255, 0.20)
    property bool hintBorderOn: true

    // 抽屉界面（DrawerWindow）的配色。主题 caelestia 时从 ~/.local/state/caelestia/scheme.json
    // 实时读（colours 里不带 # 的 hex），文件读不到就用下面这份内置默认色（m3 深色）。
    readonly property var schemeDefaults: ({
        surface: "#0c0e12",
        surfaceContainer: "#161a1f",
        onSurface: "#e1e5ef",
        onSurfaceVariant: "#a7abb4",
        primary: "#afc9eb",
        outline: "#71767e",
        outlineVariant: "#434850"
    })
    property var caelestiaPalette: null
    property var kdePalette: null
    property var omarchyPalette: null
    property bool followKde: false
    property bool followCaelestia: false

    readonly property var systemPalette: {
        if (themeId === "omarchy") return omarchyPalette;
        if (themeId === "caelestia" || followCaelestia) {
            if (caelestiaPalette) return caelestiaPalette;
            if (themeId === "caelestia") return schemeDefaults;
        }
        return followKde && kdePalette && kdePalette.surface && kdePalette.onSurface ? kdePalette : null;
    }

    readonly property bool liveOmarchyPalette: themeId === "omarchy" && !!omarchyPalette
    readonly property int frameBorderWidth: liveOmarchyPalette ? 1 : 0
    readonly property color frameBorder: liveOmarchyPalette ? schemeColor("outlineVariant") : "transparent"

    readonly property bool drawerUsesPalette: !!systemPalette || (followCaelestia && themeId !== "omarchy")
    readonly property color drawerSurface: drawerUsesPalette ? schemeColor("surface") : framePaper
    readonly property color drawerSurfaceHigh: drawerUsesPalette ? schemeColor("surfaceContainer") : hintBg
    readonly property color drawerFg: drawerUsesPalette ? schemeColor("onSurface") : hintFg
    readonly property color drawerFgDim: drawerUsesPalette ? schemeColor("onSurfaceVariant") : (hintBorderOn ? hintBorder : hintFg)
    readonly property color drawerPrimary: drawerUsesPalette ? schemeColor("primary") : ropeColor
    readonly property color drawerOutline: drawerUsesPalette ? schemeColor("outlineVariant") : (hintBorderOn ? hintBorder : hintFg)

    readonly property color gallerySurface: systemPalette ? schemeColor("surface") : galleryBg
    readonly property bool galleryDark: relativeLuminance(gallerySurface) < 0.179
    readonly property color galleryPaper: "#fffcf7"
    readonly property color galleryLightInk: "#fcfaff"
    readonly property color galleryDarkInk: "#171922"

    readonly property color galleryFgOverrideColor: galleryFgOpt !== "" ? paint(galleryFgOpt) : "transparent"
    readonly property color galleryMutedOverrideColor: galleryMutedOpt !== "" ? paint(galleryMutedOpt) : "transparent"
    readonly property color galleryPrimaryOverrideColor: galleryPrimaryOpt !== "" ? paint(galleryPrimaryOpt) : "transparent"
    readonly property color galleryHoverOverrideColor: galleryHoverOpt !== "" ? paint(galleryHoverOpt) : "transparent"
    readonly property color gallerySelectedOverrideColor: gallerySelectedOpt !== "" ? paint(gallerySelectedOpt) : "transparent"
    readonly property color galleryOutlineOverrideColor: galleryOutlineOpt !== "" ? paint(galleryOutlineOpt) : "transparent"
    readonly property color galleryCardOverrideColor: galleryCardOpt !== "" ? paint(galleryCardOpt) : "transparent"
    readonly property color galleryDangerOverrideColor: galleryDangerOpt !== "" ? paint(galleryDangerOpt) : "transparent"
    readonly property bool galleryPrimaryExplicit: galleryReadable(galleryPrimaryOverrideColor)

    readonly property color galleryFg: galleryReadable(galleryFgOverrideColor) ? galleryFgOverrideColor
        : systemPalette ? schemeColor("onSurface")
        : galleryDark ? galleryLightInk : galleryDarkInk
    readonly property color galleryFgDim: galleryReadable(galleryMutedOverrideColor) ? galleryMutedOverrideColor
        : Qt.tint(gallerySurface, stateLayer(galleryFg, 0.78))
    readonly property color galleryFgDisabled: stateLayer(galleryFg, 0.45)
    readonly property color galleryContainer: systemPalette ? schemeColor("surfaceContainer")
        : Qt.tint(gallerySurface, stateLayer(galleryFg, 0.05))
    readonly property color galleryFrame: galleryCardOverrideColor.a > 0 ? Qt.tint(gallerySurface, galleryCardOverrideColor)
        : systemPalette ? schemeColor("viewSurface")
        : Qt.tint(gallerySurface, stateLayer(galleryDark ? galleryLightInk : galleryPaper, galleryDark ? 0.09 : 0.75))
    readonly property color galleryCardMutedOverrideColor: galleryCardMutedOpt !== "" ? paint(galleryCardMutedOpt) : "transparent"
    readonly property color galleryCardMuted: galleryCardMutedOverrideColor.a >= 0.999
        && contrastRatio(galleryCardMutedOverrideColor, galleryFrame) >= 4.5
        ? galleryCardMutedOverrideColor : withContrast(galleryFgDim, galleryFrame, 4.5)
    readonly property color galleryCountBg: Qt.tint(galleryContainer, stateLayer(galleryFg, 0.08))
    readonly property color galleryPlaceholder: Qt.tint(galleryFrame, stateLayer(galleryFg, 0.06))
    readonly property color galleryOutline: galleryOutlineOverrideColor.a > 0 ? galleryOutlineOverrideColor
        : systemPalette ? schemeColor("outlineVariant")
        : stateLayer(galleryFg, 0.18)
    readonly property color galleryControlOutline: stateLayer(galleryFg, 0.48)
    readonly property color galleryAccent: galleryPrimaryExplicit ? galleryPrimaryOverrideColor
        : systemPalette ? schemeColor("primary") : clipColor
    readonly property color galleryPrimary: galleryPrimaryExplicit
        ? withContrast(galleryPrimaryOverrideColor, galleryContainer, 3.8)
        : withContrast(systemPalette ? galleryAccent : ropeColor, galleryContainer, 3.8)
    readonly property color gallerySelected: gallerySelectedOverrideColor.a > 0 ? gallerySelectedOverrideColor
        : Qt.tint(galleryContainer, stateLayer(galleryPrimary, 0.16))
    readonly property color galleryHover: galleryHoverOverrideColor.a > 0 ? galleryHoverOverrideColor
        : stateLayer(galleryFg, 0.08)
    readonly property color galleryDangerFill: galleryDangerOverrideColor.a > 0 ? galleryDangerOverrideColor
        : systemPalette ? schemeColor("error")
        : galleryDark ? "#ffb4ab" : "#a52620"
    readonly property color galleryOnPrimary: contrastingInk(galleryPrimary)
    readonly property color galleryOnDanger: contrastingInk(galleryDangerFill)
    readonly property color galleryDanger: withContrast(galleryDangerFill, galleryContainer, 4.5)
    readonly property color galleryInputBg: galleryFrame
    readonly property color galleryInputFg: systemPalette ? schemeColor("onView") : galleryFg
    readonly property color gallerySelectionBg: systemPalette ? schemeColor("selection") : galleryPrimary
    readonly property color gallerySelectionFg: systemPalette ? schemeColor("onSelection") : galleryOnPrimary
    readonly property color galleryShadow: Qt.rgba(0, 0, 0, galleryDark ? 0.42 : 0.20)
    readonly property color galleryScrim: Qt.rgba(0, 0, 0, 0.32)
    // 首次 theme-current 异步返回之前也要能创建窗口。
    readonly property var tokens: spec.designTokens || ({})
    readonly property var spacing: tokens.spacing || ({ xs: 4, sm: 8, md: 12, lg: 16, xl: 24 })
    readonly property var rounded: tokens.rounded || ({ "default": 8, md: 12, lg: 16 })
    readonly property int galleryMotion: tokens.motion ? tokens.motion["state-change"] : 120
    readonly property int surfaceEnter: tokens.motion ? tokens.motion["surface-enter"] : 220
    readonly property int surfaceExit: tokens.motion ? tokens.motion["surface-exit"] : 160

    function textFont(name) {
        var style = tokens.typography && tokens.typography[name];
        if (!style) return Qt.font({ family: F.ui, pixelSize: 14 });
        return Qt.font({
            family: F.family(tokens.fonts[style.role], style.role),
            pixelSize: style.fontSize,
            weight: style.fontWeight,
            letterSpacing: style.letterSpacing
        });
    }

    function stateLayer(color, opacity) {
        return Qt.rgba(color.r, color.g, color.b, opacity);
    }

    // 显式指定的角色色必须是实色且在各态底面上达到 4.5，否则退回自动派生。
    function galleryReadable(color) {
        if (color.a < 0.999)
            return false;
        if (contrastRatio(color, gallerySurface) < 4.5)
            return false;
        if (galleryHoverOverrideColor.a > 0
                && contrastRatio(color, Qt.tint(gallerySurface, galleryHoverOverrideColor)) < 4.5)
            return false;
        if (gallerySelectedOverrideColor.a > 0
                && contrastRatio(color, Qt.tint(gallerySurface, gallerySelectedOverrideColor)) < 4.5)
            return false;
        return true;
    }

    function contrastRatio(a, b) {
        var la = relativeLuminance(a) + 0.05;
        var lb = relativeLuminance(b) + 0.05;
        return la > lb ? la / lb : lb / la;
    }

    function relativeLuminance(color) {
        function linear(channel) {
            return channel <= 0.04045 ? channel / 12.92 : Math.pow((channel + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * linear(color.r) + 0.7152 * linear(color.g) + 0.0722 * linear(color.b);
    }

    function contrastingInk(background) {
        var luminance = relativeLuminance(background);
        var lightRatio = (relativeLuminance(galleryLightInk) + 0.05) / (luminance + 0.05);
        var darkRatio = (luminance + 0.05) / (relativeLuminance(galleryDarkInk) + 0.05);
        return lightRatio >= darkRatio ? galleryLightInk : galleryDarkInk;
    }

    function withContrast(foreground, background, minimum) {
        var base = relativeLuminance(background) + 0.05;
        var ink = contrastingInk(background);
        var opaque = Qt.tint(background, foreground);
        for (var mix = 0; mix < 1; mix += 0.1) {
            var candidate = Qt.tint(opaque, stateLayer(ink, mix));
            var level = relativeLuminance(candidate) + 0.05;
            if (Math.max(base / level, level / base) >= minimum)
                return candidate;
        }
        return ink;
    }

    function themePreview(option) {
        if (option.id === "omarchy")
            return omarchyPalette ? omarchyPalette.primary : schemeDefaults.primary;
        if (option.id === "caelestia")
            return caelestiaPalette ? caelestiaPalette.primary || schemeDefaults.primary : schemeDefaults.primary;
        return option.id === themeId ? ropeColor : option.preview ? paint(option.preview) : galleryPrimary;
    }

    property var themeOptions: [
        { id: "polaroid-blue", name: "主题蓝绳 + 拍立得" },
        { id: "red-rope", name: "红绳" },
        { id: "graphite", name: "石墨细线" },
        { id: "linen", name: "柔和麻绳" },
        { id: "omarchy", name: "跟随 Omarchy" }
    ]
    readonly property string themeLines: themeOptions.map(option => option.id + " " + option.name).join("\n")
    property var queue: []
    property bool busy: false

    readonly property string stateDir: {
        var e = Quickshell.env("XDG_STATE_HOME");
        return (e && e !== "") ? e : (home + "/.local/state");
    }

    readonly property string configDir: Quickshell.env("XDG_CONFIG_HOME") || home + "/.config"

    // accent 外部来源：环境变量非空才读对应文件；为空时不拼任何默认路径，按「读不到」处理。
    readonly property string accentQmlPath: {
        var v = Quickshell.env("XITU_ACCENT_QML");
        return (v && v !== "") ? v : "";
    }
    readonly property string accentStatePath: {
        var v = Quickshell.env("XITU_ACCENT_STATE");
        return (v && v !== "") ? v : "";
    }

    function log(msg) { console.log("[xitu] " + msg); }

    function fallbackAccent() {
        var a = spec && spec.accent ? String(spec.accent) : "";
        if (a !== "" && a !== "accent" && a !== "accent-strong")
            return a;
        return "#3D6FE0";
    }

    function sourceAccent() {
        if (liveOmarchyPalette) return schemeColor("primary");
        if (accentReady) return accent;
        return themeId !== "omarchy" && systemPalette && systemPalette.primary
            ? systemPalette.primary : fallbackAccent();
    }

    // 色相不动。饱和度低于 0.65 就提到 0.65；亮度高于 0.52 就压到 0.52，更暗则保持。
    function strengthen(input) {
        scratch = input;
        var hue = scratch.hslHue;
        var sat = scratch.hslSaturation;
        var lit = scratch.hslLightness;
        if (hue < 0)
            hue = 0;
        if (sat < 0.65)
            sat = 0.65;
        if (lit > 0.52)
            lit = 0.52;
        return Qt.hsla(hue, sat, lit, 1);
    }

    function paint(v) {
        if (v === "accent")
            return sourceAccent();
        if (v === "accent-strong")
            return accentStrong;
        if (v === undefined || v === null || String(v) === "")
            return "transparent";
        var m = /^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([0-9.]+)\s*)?\)$/.exec(String(v).trim());
        if (!m)
            return v;
        var a = m[4] === undefined ? 1 : Number(m[4]);
        return Qt.rgba(Number(m[1]) / 255, Number(m[2]) / 255, Number(m[3]) / 255, a);
    }

    function cssOf(c) {
        var col = paint(c);
        if (typeof col === "string")
            return col;
        return String(col);
    }

    function applySpec() {
        var s = spec;
        if (!s || !s.rope)
            return;
        accentStrong = liveOmarchyPalette ? sourceAccent() : strengthen(sourceAccent());
        ropeColor = paint(s.rope.color);
        ropeWidth = s.rope.width;
        ropeShadow = paint(s.rope.shadowColor);
        ropeShadowWidth = s.rope.shadowWidth;
        ropeShadowOffset = s.rope.shadowOffset;
        ropeTexture = s.rope.texture;

        endStyle = s.ends.style;
        endInset = s.ends.inset;
        pinColor = liveOmarchyPalette ? schemeColor("viewSurface") : paint(s.ends.pinColor);
        pinRing = liveOmarchyPalette ? schemeColor("outlineVariant") : paint(s.ends.pinRing);
        dotColor = paint(s.ends.dotColor);
        endRadius = s.ends.radius;
        dotRadius = s.ends.dotRadius;

        clipColor = paint(s.clip.color);
        clipCss = cssOf(s.clip.color);
        clipWidth = s.clip.width;
        clipHeight = s.clip.height;
        clipRadius = s.clip.radius;
        clipBorderOn = String(s.clip.border || "") !== "";
        clipBorder = clipBorderOn ? paint(s.clip.border) : "transparent";
        highlightOn = String(s.clip.highlight || "") !== "";
        highlightColor = highlightOn ? paint(s.clip.highlight) : "transparent";
        highlightWidth = s.clip.highlightWidth;
        highlightHeight = s.clip.highlightHeight;
        highlightRadius = s.clip.highlightRadius;
        highlightShift = s.clip.highlightShift;
        clipAbove = s.clip.above;
        clipBelow = s.clip.below;
        clipShadow = !!s.clip.shadow;

        framePaper = liveOmarchyPalette ? schemeColor("viewSurface") : paint(s.frame.paper);
        padLeft = s.frame.padLeft;
        padTop = s.frame.padTop;
        padRight = s.frame.padRight;
        padBottom = s.frame.padBottom;
        frameRadius = s.frame.radius;
        photoRadius = s.frame.photoRadius;

        hintBg = liveOmarchyPalette ? schemeColor("surface") : paint(s.hint.bg);
        hintFg = liveOmarchyPalette ? schemeColor("onSurface") : paint(s.hint.fg);
        hintBorderOn = liveOmarchyPalette || String(s.hint.border || "") !== "";
        hintBorder = liveOmarchyPalette ? schemeColor("outlineVariant") : hintBorderOn ? paint(s.hint.border) : "transparent";
        var g = s.gallery || {};
        var gbg = g.bg ? g.bg : "#F6F1E7";
        galleryBg = paint(gbg);
        galleryFgOpt = String(g.fg || "");
        galleryMutedOpt = String(g.muted || "");
        galleryPrimaryOpt = String(g.primary || "");
        galleryHoverOpt = String(g.hover || "");
        gallerySelectedOpt = String(g.selected || "");
        galleryOutlineOpt = String(g.outline || "");
        galleryCardOpt = String(g.card || "");
        galleryCardMutedOpt = String(g.cardMuted || "");
        galleryDangerOpt = String(g.danger || "");
        rev++;
    }

    onSystemPaletteChanged: if (specReady) applySpec()

    function schemeColor(key) {
        var fallback = key === "viewSurface" || key === "viewAlternate" || key === "surfaceContainerHigh"
            ? "surfaceContainer" : key;
        if (key === "onView" || key === "onButton") fallback = "onSurface";
        if (key === "selection") fallback = "primary";
        if (key === "onSelection") fallback = "surface";
        var palette = systemPalette;
        if (palette && (palette[key] || palette[fallback]))
            return palette[key] || palette[fallback];
        if (fallback === "error") return paint("#D47676");
        return paint(schemeDefaults[fallback] || "transparent");
    }

    function kdeColor(value) {
        var m = /^(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})$/.exec(value || "");
        if (m && m[1] <= 255 && m[2] <= 255 && m[3] <= 255)
            return Qt.rgba(m[1] / 255, m[2] / 255, m[3] / 255, 1);
        return undefined;
    }

    function applyKdeGlobals(text) {
        var values = {};
        var section = "";
        var lines = text.split(/\r?\n/);
        for (var i = 0; i < lines.length; i++) {
            var line = lines[i].trim();
            if (line.startsWith("[")) {
                var end = line.indexOf("]");
                section = end >= 0 ? line.slice(0, end + 1) : "";
            } else {
                var equal = line.indexOf("=");
                if (section && equal > 0 && !line.startsWith("#") && !line.startsWith(";")) {
                    var key = line.slice(0, equal).trim().replace(/\[\$i\]$/, "");
                    values[section + key] = line.slice(equal + 1).trim();
                }
            }
        }
        var surface = kdeColor(values["[Colors:Window]BackgroundNormal"]);
        var fg = kdeColor(values["[Colors:Window]ForegroundNormal"]);
        var outline = kdeColor(values["[Colors:Button]ForegroundInactive"]) || fg;
        // 背景用 Window / Button 的正常背景；正文与次要文字用 Window 的正常 / 非活动前景。
        // 强调色优先 General 的自选色，其次 Selection 的背景。细边框用 Button 的非活动前景，
        // 弱边框把同一颜色以 40% 混进 Window 背景，使浅色和深色方案里的边线都更柔和。
        var button = kdeColor(values["[Colors:Button]BackgroundNormal"]);
        var view = kdeColor(values["[Colors:View]BackgroundNormal"]);
        var alternate = kdeColor(values["[Colors:View]BackgroundAlternate"]);
        kdePalette = ({
            surface: surface,
            surfaceContainer: button || surface,
            surfaceContainerHigh: alternate || button || surface,
            viewSurface: view || button || surface,
            viewAlternate: alternate || view || button || surface,
            onView: kdeColor(values["[Colors:View]ForegroundNormal"]) || fg,
            onButton: kdeColor(values["[Colors:Button]ForegroundNormal"]) || fg,
            hover: kdeColor(values["[Colors:Window]DecorationHover"])
                || kdeColor(values["[Colors:View]DecorationHover"]),
            error: kdeColor(values["[Colors:Window]ForegroundNegative"]),
            onSurface: fg,
            onSurfaceVariant: kdeColor(values["[Colors:Window]ForegroundInactive"]) || fg,
            primary: kdeColor(values["[General]AccentColor"])
                || kdeColor(values["[Colors:Selection]BackgroundNormal"]),
            selection: kdeColor(values["[Colors:Selection]BackgroundNormal"]),
            onSelection: kdeColor(values["[Colors:Selection]ForegroundNormal"]) || surface,
            outline: outline,
            outlineVariant: surface && outline
                ? Qt.tint(surface, Qt.rgba(outline.r, outline.g, outline.b, 0.4)) : undefined
        });
    }

    function applyScheme(text) {
        var c = {};
        if (text.trim() !== "") {
            try {
                var data = JSON.parse(text);
                for (var key in data.colours) {
                    if (typeof data.colours[key] === "string" && /^[0-9a-f]{6}$/i.test(data.colours[key]))
                        c[key] = "#" + data.colours[key];
                }
            } catch (e) {
                log("scheme.json 解析失败");
            }
        }
        c.viewSurface = c.surfaceContainer;
        c.viewAlternate = c.surfaceContainerHigh;
        c.onSelection = c.onPrimary || c.surface;
        var next = c.surface && c.onSurface ? c : null;
        if (JSON.stringify(next) !== JSON.stringify(caelestiaPalette))
            caelestiaPalette = next;
    }

    function applyJson(text) {
        var data;
        try { data = JSON.parse(text); }
        catch (e) {
            log("主题 JSON 解析失败，保持现状");
            return;
        }
        if (!data || !data.rope) {
            log("主题内容不完整，保持现状");
            return;
        }
        spec = data;
        specReady = true;
        themeId = data.id || themeId;
        themeName = data.name || themeName;
        applySpec();
        log("主题 " + themeId + " " + themeName);
    }

    function take(kind, text) {
        var body = String(text || "").trim();
        if (kind === "theme-list") {
            if (body === "") return;
            try {
                var options = JSON.parse(body);
                if (Array.isArray(options)) themeOptions = options;
            } catch (error) {
                log("主题列表解析失败，保留当前列表");
            }
            return;
        }
        if (body !== "")
            applyJson(body);
    }

    function enqueue(args) {
        var q = queue.slice();
        q.push(args);
        queue = q;
        pump();
    }

    function pump() {
        if (busy || queue.length === 0)
            return;
        busy = true;
        var args = queue[0];
        queue = queue.slice(1);
        themeJob.createObject(engine, { kind: args[0], args: args });
    }

    function jobDone() {
        busy = false;
        pump();
    }

    function setTheme(id) {
        enqueue(["theme-set", id]);
        enqueue(["theme-list", "--json", "--previews"]);
    }

    function nextTheme() {
        enqueue(["theme-next"]);
        enqueue(["theme-list", "--json", "--previews"]);
    }

    function themes() { return themeLines; }

    function updateAccent() {
        var qml = accentQmlPath === "" ? "" : accentQml.text();
        var state = accentStatePath === "" ? "" : accentState.text();
        var note = "";
        var next = "#3D6FE0";
        var ready = false;
        var m = /activeWorkspaceBackground\s*:\s*darkMode\s*\?\s*Qt\.darker\(\s*"([^"]+)"\s*,\s*([0-9.]+)\s*\)\s*:\s*"([^"]+)"/.exec(qml);
        var themeLine = /(?:^|\n)\s*theme=(light|dark)\s*(?:\n|$)/.exec(state);
        if (!m || !themeLine) {
            note = "读不到工作区高亮色，用主题强调色";
        } else {
            var dark = themeLine[1] === "dark";
            if (dark)
                next = Qt.darker(m[1], Number(m[2]));
            else
                next = m[3];
            ready = true;
            note = (dark ? "深色 " : "浅色 ")
                + (typeof next === "string" ? next : String(next))
                + "，来自外部 qml 的 activeWorkspaceBackground"
                + "（" + (dark ? ("Qt.darker(" + m[1] + ", " + m[2] + ")") : m[3]) + "）"
                + "，明暗来自外部 env 的 theme=" + themeLine[1];
        }
        var key = String(next) + "|" + note;
        if (key === accentKey)
            return;
        accentKey = key;
        accent = next;
        accentReady = ready;
        accentNote = note;
        var strong = strengthen(accentReady ? accent : fallbackAccent());
        log("主题色 " + note + "；accent-strong " + strong);
        if (specReady)
            applySpec();
    }

    function reloadAccent() {
        if (accentQmlPath !== "")
            accentQml.reload();
        if (accentStatePath !== "")
            accentState.reload();
    }

    Component.onCompleted: {
        updateAccent();
        enqueue(["theme-current"]);
        enqueue(["theme-list", "--json", "--previews"]);
    }

    Process {
        running: engine.themeId === "omarchy"
        command: [engine.pythonBin, engine.helper, "run",
                  engine.pythonBin, engine.helper, "watch-omarchy"]
        stdout: SplitParser {
            onRead: line => {
                try {
                    var next = JSON.parse(line);
                    if (next.name && next.surface && next.onSurface)
                        engine.omarchyPalette = next;
                } catch (error) {
                    engine.log("Omarchy 色板解析失败，保留当前配色");
                }
            }
        }
    }

    FileView {
        id: accentQml
        path: engine.accentQmlPath
        blockLoading: false
        watchChanges: true
        printErrors: false
        onFileChanged: reload()
        onLoaded: engine.updateAccent()
    }

    FileView {
        id: accentState
        path: engine.accentStatePath
        blockLoading: false
        watchChanges: true
        printErrors: false
        onFileChanged: reload()
        onLoaded: engine.updateAccent()
    }

    FileView {
        id: schemeFile
        path: engine.stateDir + "/caelestia/scheme.json"
        blockLoading: false
        watchChanges: true
        printErrors: false
        onFileChanged: reload()
        onLoaded: engine.applyScheme(text())
        onLoadFailed: if (engine.caelestiaPalette) engine.applyScheme("")
    }

    FileView {
        id: kdeGlobals
        path: engine.followKde ? engine.configDir + "/kdeglobals" : ""
        printErrors: false
        onLoaded: engine.applyKdeGlobals(text())
        onLoadFailed: if (engine.followKde) engine.applyKdeGlobals("")
    }

    // KDE 会原子替换 kdeglobals，监听目录才能收到换入的新文件。
    Process {
        id: kdeWatch
        running: engine.followKde
        command: [engine.pythonBin, engine.helper, "run", "inotifywait", "-m", "-q",
                  "-e", "close_write,moved_to,delete,moved_from", "--format", "%f", engine.configDir]
        stdout: SplitParser {
            onRead: name => { if (name === "kdeglobals") kdeGlobals.reload(); }
        }
        onExited: if (engine.followKde) restartKdeWatch.start()
    }

    onFollowKdeChanged: if (!followKde) restartKdeWatch.stop()

    // 启动时目录尚未创建或父目录的符号链接被替换时，文件监听可能漏报。
    Timer {
        id: themeFallback
        interval: 60000
        running: true
        repeat: true
        onTriggered: {
            engine.reloadAccent();
            schemeFile.reload();
        }
    }

    Timer {
        id: restartKdeWatch
        interval: 5000
        repeat: false
        onTriggered: {
            if (engine.followKde) {
                kdeWatch.running = true;
                kdeGlobals.reload();
            }
        }
    }

    Component {
        id: themeJob
        Process {
            id: proc
            property string kind
            property var args: []
            running: true
            command: [engine.pythonBin, engine.helper].concat(args)
            stdout: StdioCollector {
                onStreamFinished: engine.take(proc.kind, text)
            }
            stderr: StdioCollector {
                onStreamFinished: if (String(text).trim() !== "") engine.log(String(text).trim())
            }
            onExited: {
                engine.jobDone();
                destroy();
            }
        }
    }
}
