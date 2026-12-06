"""Convert Fontconfig fc-lang data to a compact Yoake resource.

Usage: python tools/generate_font_orthographies.py /path/to/fontconfig/fc-lang
Requires fonttools for Unicode Script properties. The generated resource is committed.
"""
import collections
import itertools
import pathlib
import re
import sys

from fontTools.unicodedata import script, script_name

source = pathlib.Path(sys.argv[1])
output = pathlib.Path(__file__).resolve().parents[1] / "src/Yoake.Core/Fonts/Data"
files = sorted(source.glob("*.orth"))


def rules(path):
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.split("#")[0].split("\t")[0].strip()
        if line.startswith("include "):
            yield from rules(source / line.split()[1])
        elif line:
            delete = line.startswith("-")
            ends = re.split(r"-|\.\.", line.lstrip("-").strip())
            yield delete, range(int(ends[0], 16), int(ends[-1], 16) + 1)


def ranges(points):
    for _, group in itertools.groupby(enumerate(sorted(points)), lambda item: item[1] - item[0]):
        values = [point for _, point in group]
        yield f"{values[0]:X}-{values[-1]:X}" if len(values) > 1 else f"{values[0]:X}"


rows = []
scripts = {}
for path in files:
    points = set()
    for delete, glyphs in rules(path):
        (points.difference_update if delete else points.update)(glyphs)
    name = path.stem.replace("_", "-")
    counts = collections.Counter(script(chr(point)) for point in points)
    for ignored in ("Zinh", "Zyyy", "Zzzz"):
        counts.pop(ignored, None)
    tags = [tag for tag, count in counts.items() if count * 20 >= max(counts.values())]
    # The Japanese repertoire is ideograph-heavy. Kana are required even though
    # they account for a small share of the total orthography.
    if name == "ja":
        tags = ["Hani", "Hira", "Kana", "Jpan"]
    if name == "ko":
        tags = ["Hang"]
    if name.startswith("zh-"):
        tags = ["Hani", "Hans" if name in ("zh-cn", "zh-sg") else "Hant"]
    for tag in tags:
        scripts[tag] = {"Jpan": "Japanese", "Hans": "Simplified Chinese", "Hant": "Traditional Chinese"}.get(tag) or script_name(tag)
    rows.append(f"{name}\t{','.join(sorted(tags))}\t{' '.join(ranges(points))}")

header = "# Derived from Fontconfig 2.17.1 fc-lang. See Fontconfig-LICENSE.txt.\n"
(output / "Orthographies.tsv").write_text(
    header + "\n".join(f"@{key}\t{value}" for key, value in sorted(scripts.items()))
    + "\n" + "\n".join(rows) + "\n", encoding="utf-8"
)

# Keep all upstream notice variants. Coptic uses the repository's HPND
# license by SPDX identifier and the copyright recorded in its own header.
notices = {}
copyrights = set()
for path in files:
    source_text = path.read_text(encoding="utf-8")
    copyrights.update(line.strip("# ") for line in source_text.splitlines() if line.startswith("# Copyright"))
    if "# Permission" not in source_text:
        assert "SPDX-License-Identifier: HPND" in source_text, path
        continue
    body = source_text.split("# Permission", 1)[1].split("# PERFORMANCE OF THIS SOFTWARE.", 1)[0]
    body = "# Permission" + body + "# PERFORMANCE OF THIS SOFTWARE."
    body = "\n".join(line.removeprefix("# ").removeprefix("#") for line in body.splitlines())
    notices.setdefault(" ".join(body.split()), body)

(output / "Fontconfig-LICENSE.txt").write_text(
    "Fontconfig 2.17.1 fc-lang orthography data\n"
    "https://github.com/fontconfig/fontconfig/tree/6d0a98982ec351c165c9224c8b7dbdfca3010e47/fc-lang\n\n"
    + "\n".join(sorted(copyrights)) + "\n\n"
    + "\n\n".join(notices.values()) + "\n",
    encoding="utf-8"
)
