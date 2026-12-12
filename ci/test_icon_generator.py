"""Source-only regression checks for the deliberately supported SVG subset."""
import importlib.util
from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET

spec = importlib.util.spec_from_file_location("icons", Path(__file__).resolve().parents[1] / "tools/generate-icons.py")
icons = importlib.util.module_from_spec(spec)
spec.loader.exec_module(icons)


class SvgSemantics(unittest.TestCase):
    def generate(self, attributes, path):
        original = icons.SOURCE
        with tempfile.TemporaryDirectory(prefix="yoake-svg-") as folder:
            icons.SOURCE = Path(folder)
            (icons.SOURCE / "example.svg").write_text(
                '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" ' + attributes + '>' + path + '</svg>', encoding="utf-8")
            try:
                return icons.generate()
            finally:
                icons.SOURCE = original

    def test_inherited_stroke_and_fill_are_not_lost(self):
        generated = self.generate('fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="bevel"', '<path d="M0 0L10 10"/>')
        self.assertIn('("F1 M0 0L10 10", false, 2, PenLineCap.Round, PenLineJoin.Bevel)', generated)

    def test_path_override_and_evenodd_survive(self):
        generated = self.generate('fill="none" stroke="currentColor"', '<path d="M0 0L10 10Z" fill="currentColor" stroke="none" fill-rule="evenodd"/>')
        self.assertIn('("F0 M0 0L10 10Z", true, 0,', generated)

    def test_unsupported_semantics_are_rejected(self):
        for attributes in ('transform="rotate(30)"', 'style="fill:none"', 'fill="#ff0000"', 'opacity=".5"', 'stroke-dasharray="1 2"'):
            with self.subTest(attributes=attributes), self.assertRaises(SystemExit):
                self.generate(attributes, '<path d="M0 0L10 10"/>')


class EditorIconWiring(unittest.TestCase):
    def test_toolbar_actions_keep_distinct_reference_icons_and_tooltips(self):
        root = ET.parse(icons.ROOT / "src/Yoake.UI/MainWindow.axaml").getroot()
        controls = list(root.iter())
        # These pairs are easy to accidentally swap while preserving valid XAML.
        expected = {
            "time/prev": "TimingPrevious",
            "time/next": "TimingNext",
            "audio/play/selection/before": "AudioPlayBefore",
            "audio/play/selection/after": "AudioPlayAfter",
            "audio/play/selection/begin": "AudioPlayBegin",
            "audio/play/selection/end": "AudioPlayEnd",
            "audio/karaoke": "KaraokeTiming",
        }
        for command, geometry in expected.items():
            with self.subTest(command=command):
                buttons = [
                    node for node in controls
                    if node.tag.rsplit("}", 1)[-1] in ("Button", "ToggleButton")
                    and node.get("Command") == "{Binding Actions[" + command + "]}"
                ]
                self.assertTrue(buttons, command)
                self.assertTrue(any(node.get("ToolTip.Tip") for node in buttons))
                self.assertTrue(any(
                    any(child.get("Data") == "{x:Static icons:IconGeometries." + geometry + "}" or
                        (child.tag.rsplit("}", 1)[-1] == "LayeredPathIcon" and child.get("IconName") == geometry)
                        for child in node.iter())
                    for node in buttons
                ), geometry)

    def test_colored_catalog_only_replaces_plain_icons(self):
        root = ET.parse(icons.ROOT / "src/Yoake.UI/MainWindow.axaml").getroot()
        recipes = icons.read_color_recipes()
        colored = [node for node in root.iter() if node.tag.rsplit("}", 1)[-1] == "LayeredPathIcon"]
        self.assertGreaterEqual(len(colored), 100)
        self.assertTrue(all(node.get("IconName") in recipes and not node.get("Foreground") for node in colored))
        self.assertEqual(len(recipes), 87)
        for name in ("AudioPlayLine", "AudioPlaySelection", "StartToVideo", "EndToVideo", "FoldOpen", "FoldClosed", "Close"):
            self.assertNotIn(name, recipes)
        for name, brush in (("AudioPlayLine", "IconAudioLineBrush"), ("AudioPlaySelection", "IconAudioSelectionBrush")):
            self.assertTrue(any(node.get("Data") == "{x:Static icons:IconGeometries." + name + "}"
                and node.get("Foreground") == "{DynamicResource " + brush + "}" for node in root.iter()))
        generated = icons.generate(color=True)
        self.assertEqual(generated, icons.COLOR_TARGET.read_text(encoding="utf-8"))
        self.assertIn("IconPaint.BlueBody", generated)
        self.assertIn("IconPaint.BlueOutline", generated)

    def test_video_boundary_toolbar_icons_and_order(self):
        root = ET.parse(icons.ROOT / "src/Yoake.UI/MainWindow.axaml").getroot()
        controls = list(root.iter())
        # These commands deliberately use layered, two-color timeline glyphs
        # instead of the older single-color reference catalog icons.
        toolbar = next(node for node in controls if node.get("Name") == "VideoBoundaryButtons")
        expected = [
            ("VideoGoStart", "timing/jump-start", "VisualToolPrimaryBrush", False),
            ("VideoSetStart", "time/snap/start_video", "VisualToolPrimaryBrush", True),
            ("VideoSetEnd", "time/snap/end_video", "VisualToolDetailBrush", True),
            ("VideoGoEnd", "timing/jump-end", "VisualToolDetailBrush", False),
        ]
        buttons = [node for node in toolbar if node.tag.rsplit("}", 1)[-1] == "Button"]
        self.assertEqual([node.get("Name") for node in buttons], [item[0] for item in expected])
        arrow_shapes = set()
        for button, (name, command, brush, is_set) in zip(buttons, expected):
            with self.subTest(command=command):
                binding = "{Binding Actions[" + command + "]}"
                self.assertEqual(button.get("Command"), binding)
                self.assertTrue(button.get("ToolTip.Tip"))
                self.assertTrue(button.get("AutomationProperties.Name"))
                self.assertEqual(sum(node.tag.rsplit("}", 1)[-1] in ("Button", "ToggleButton")
                    and node.get("Command") == binding for node in controls), 1)
                paths = [node for node in button.iter() if node.tag.rsplit("}", 1)[-1] == "Path"]
                self.assertEqual(len(paths), 4 if is_set else 3)
                self.assertEqual(paths[1].get("Fill"), "{DynamicResource " + brush + "}")
                self.assertEqual(paths[1].get("Data"), (
                    "M3,5 H5 V21 H3 Z M3,5 H9 V7 H3 Z" if brush == "VisualToolPrimaryBrush"
                    else "M19,5 H21 V21 H19 Z M15,5 H21 V7 H15 Z"))
                if is_set:
                    self.assertEqual(paths[2].get("Data"), "M11,3 H13 V19 H11 Z M8,3 H16 L12,8 Z")
                    self.assertEqual(paths[2].get("Fill"), "{DynamicResource IconForegroundBrush}")
                self.assertEqual(paths[-1].get("Stroke"), "{DynamicResource " +
                    (brush if is_set else "IconForegroundBrush") + "}")
                self.assertTrue(paths[-1].get("Data"))
                arrow_shapes.add(paths[-1].get("Data"))
        self.assertEqual(len(arrow_shapes), 4, "All four navigation/assignment arrows must be distinct")

    def test_start_and_end_timing_colors_follow_theme_resources(self):
        app = ET.parse(icons.ROOT / "src/Yoake.App/App.axaml").getroot()
        keys = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
        for name in ("IconTimingStartBrush", "IconTimingEndBrush"):
            self.assertGreaterEqual(sum(node.get(keys) == name for node in app.iter()), 2)


if __name__ == "__main__":
    unittest.main()
