#!/usr/bin/env python3
from __future__ import annotations
import argparse
import math
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "assets" / "icons" / "functional"
TARGET = ROOT / "src" / "Yoake.UI" / "Icons" / "IconGeometries.g.cs"
COLOR_TARGET = TARGET.with_name("IconColorCatalog.g.cs")
COLOR_RECIPES = SOURCE / "color-recipes.txt"
PAINTS = set("None Muted Green GreenEdge Blue BlueEdge SteelBody SteelOutline Red RedEdge Paper Gold GoldEdge DeepGreen Purple PurpleEdge GoldBody GoldOutline BlueBody BlueOutline PurpleBody PurpleOutline RedBody RedOutline GreenBody".split())
NS = "{http://www.w3.org/2000/svg}"

def pascal(name: str) -> str:
    return "".join(part[:1].upper() + part[1:] for part in name.replace("_", "-").split("-") if part)

def read_color_recipes():
    recipes = {}
    for line in COLOR_RECIPES.read_text(encoding="utf-8").splitlines():
        if not line.strip() or line.startswith("#"):
            continue
        name, items = line.split()
        if name in recipes:
            raise SystemExit(f"duplicate icon color recipe: {name}")
        layers = []
        for item in items.split(","):
            fill, stroke, width = item.split(":")
            if fill not in PAINTS or stroke not in PAINTS:
                raise SystemExit(f"{name}: invalid icon paint role")
            width = float(width)
            if not math.isfinite(width) or width < 0 or (stroke == "None") != (width == 0):
                raise SystemExit(f"{name}: invalid colored stroke width")
            layers.append((fill, stroke, width))
        recipes[name] = layers
    return recipes

def generate(color=False) -> str:
    entries = []
    recipes = read_color_recipes() if color else {}
    colored_entries = []
    for path in sorted(SOURCE.glob("*.svg")):
        root = ET.fromstring(path.read_text(encoding="utf-8"))
        if root.tag != NS + "svg" or root.attrib.get("viewBox") != "0 0 24 24":
            raise SystemExit(f"{path}: functional icons must be SVG with viewBox='0 0 24 24'")
        allowed_tags = {NS + "svg", NS + "path"}
        for node in root.iter():
            if node.tag not in allowed_tags:
                raise SystemExit(f"{path}: unsupported SVG element {node.tag!r}; functional icons currently support <path> only")
            if "transform" in node.attrib:
                raise SystemExit(f"{path}: transforms are not supported by the functional icon generator")
            if node.attrib.get("stroke") not in (None, "none", "currentColor"):
                raise SystemExit(f"{path}: stroke must be theme-aware currentColor")
            if node.attrib.get("fill") not in (None, "none", "currentColor"):
                raise SystemExit(f"{path}: literal/multi-layer fills are not supported; use semantic currentColor")
            if any(name in node.attrib for name in ("clip-rule", "style", "opacity", "fill-opacity", "stroke-opacity", "stroke-dasharray")):
                raise SystemExit(f"{path}: style/fill/clip/opacity semantics are not supported by the functional icon generator")
            if node.attrib.get('fill-rule', 'nonzero') not in ('nonzero', 'evenodd'):
                raise SystemExit(f"{path}: unsupported fill rule")
            if node.attrib.get('stroke-linecap', 'butt') not in ('butt', 'round', 'square') or node.attrib.get('stroke-linejoin', 'miter') not in ('miter', 'round', 'bevel'):
                raise SystemExit(f"{path}: unsupported stroke cap/join")
        paths = [node.attrib.get("d", "").strip() for node in root.iter(NS + "path")]
        if not paths or any(not item for item in paths):
            raise SystemExit(f"{path}: functional icons require non-empty vector paths")
        layers=[]
        colored_layers=[]
        name=pascal(path.stem)
        recipe=recipes.pop(name, None)
        if recipe is not None and len(recipe) != len(paths):
            raise SystemExit(f"{name}: color recipe must match the SVG path count")
        for index, node in enumerate(root.iter(NS + 'path')):
            def attr(name, default=None):
                return node.attrib.get(name, root.attrib.get(name, default))
            raw=('F1 ' if attr('fill-rule', 'nonzero')=='nonzero' else 'F0 ')+node.attrib['d'].strip()
            raw=raw.replace('\\','\\\\').replace('"','\\"')
            width=float(attr('stroke-width','1')) if attr('stroke')=='currentColor' else 0
            if not math.isfinite(width) or width<0: raise SystemExit(f'{path}: invalid stroke width')
            cap={'butt':'Flat','round':'Round','square':'Square'}[attr('stroke-linecap','butt')]
            join=attr('stroke-linejoin','miter').capitalize()
            fill='false' if attr('fill')=='none' else 'true'
            layers.append(f'("{raw}", {fill}, {width:g}, PenLineCap.{cap}, PenLineJoin.{join})')
            if recipe is not None:
                color_fill, color_stroke, color_width = recipe[index]
                colored_layers.append(f'("{raw}", IconPaint.{color_fill}, IconPaint.{color_stroke}, {color_width:g}, PenLineCap.{cap}, PenLineJoin.{join})')
        entries.append((name, ', '.join(layers)))
        if recipe is not None:
            colored_entries.append((name, ', '.join(colored_layers)))
    if color:
        if recipes:
            raise SystemExit(f"color recipes refer to missing SVGs: {sorted(recipes)}")
        return generate_color_catalog(colored_entries)

    lines = [
        "// <auto-generated />",
        "#nullable enable",
        "using Avalonia.Media;",
        "",
        "namespace Yoake.UI.Icons;",
        "",
        "public static class IconGeometries",
        "{",
        "    // Widen strokes once into recolorable PathIcon geometry. SVG caps,",
        "    // joins and fill rules survive normalization; no bitmap wrappers.",
        "    private static Geometry Build(params (string Path, bool Fill, double Stroke, PenLineCap Cap, PenLineJoin Join)[] layers)",
        "    {",
        "        Geometry? result = null;",
        "        void Add(Geometry part) => result = result is null ? part : new CombinedGeometry(GeometryCombineMode.Union, result, part);",
        "        foreach (var layer in layers)",
        "        {",
        "            var path = Geometry.Parse(layer.Path);",
        "            if (layer.Fill) Add(path);",
        "            if (layer.Stroke > 0) Add(path.GetWidenedGeometry(new Pen(Brushes.White, layer.Stroke, lineCap: layer.Cap, lineJoin: layer.Join)));",
        "        }",
        "        return result ?? new StreamGeometry();",
        "    }",
    ]
    for name, data in entries:
        lines.append(f"    public static Geometry {name} => {name}Holder.Value;")
        lines.append(f"    private static class {name}Holder")
        lines.append("    {")
        lines.append(f'        internal static readonly Geometry Value = Build({data});')
        lines.append("    }")
    lines += ["}", ""]
    return "\n".join(lines)

def generate_color_catalog(entries):
    lines = [
        "// <auto-generated />", "#nullable enable", "using Avalonia.Media;", "",
        "namespace Yoake.UI.Icons;", "", "internal static class IconColorCatalog", "{",
        "    internal static IconLayer[]? Get(string name) => name switch", "    {",
    ]
    for name, _ in entries:
        lines.append(f'        "{name}" => {name}Holder.Value,')
    lines += ["        _ => null", "    };"]
    for name, data in entries:
        lines += [f"    private static class {name}Holder", "    {",
                  f"        internal static readonly IconLayer[] Value = IconColorArtwork.Build({data});", "    }"]
    lines += ["}", ""]
    return "\n".join(lines)

def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    outputs = [(TARGET, generate()), (COLOR_TARGET, generate(color=True))]
    for target, generated in outputs:
        if args.check:
            if not target.exists() or target.read_text(encoding="utf-8") != generated:
                print(f"{target} is stale; run tools/generate-icons.py", file=sys.stderr)
                return 1
        else:
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(generated, encoding="utf-8", newline="\n")
    return 0

if __name__ == "__main__":
    raise SystemExit(main())
