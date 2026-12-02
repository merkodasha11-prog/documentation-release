"""Independently check the painted PDF frame/text colors in diagnostic fixtures."""
import json
import sys
from pathlib import Path
from pypdf import PdfReader

root = Path(sys.argv[1])
red, black, green, blue = (1, 0, 0), (0, 0, 0), (22 / 255, 139 / 255, 72 / 255), (40 / 255, 107 / 255, 223 / 255)
samples = {"default": (red, red), "custom": (red, red), "green-blue": (green, blue),
           "black-red": (black, red), "blue-black": (blue, black)}

def same(actual, expected):
    return all(abs(float(a) - b) < .001 for a, b in zip(actual, expected))

for name, (frame, text) in samples.items():
    reader = PdfReader(root / f"{name}.pdf")
    for index in (0, 3):
        stroke, fill, stack, frames, lines = black, black, [], [], []
        for args, op in reader.pages[index].get_contents().operations:
            if op == b"q": stack.append((stroke, fill))
            elif op == b"Q": stroke, fill = stack.pop()
            elif op == b"RG": stroke = tuple(args)
            elif op == b"G": stroke = (args[0],) * 3
            elif op == b"rg": fill = tuple(args)
            elif op == b"g": fill = (args[0],) * 3
            elif op in (b"S", b"s"): frames.append(stroke)
            elif op in (b"Tj", b"TJ"): lines.append(fill)
        assert frames and all(same(c, frame) for c in frames), (name, index, "frame", frames)
        assert lines and all(same(c, text) for c in lines), (name, index, "text", lines)
    print(f"PASS {name}: frame/text colors on portrait and rotated pages")
(root / "color-verification.json").write_text(json.dumps({"samples": list(samples), "frameAndTextColorsVerified": True}, indent=2))
